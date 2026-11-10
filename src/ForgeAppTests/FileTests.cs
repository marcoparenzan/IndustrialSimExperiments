using System.Net;
using System.Security;
using System.Text;
using Bunit;
using ForgeApp.Components.Pages;
using ForgeApp.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ForgeAppTests;

public sealed class FileTests : IDisposable
{
    private readonly string sandbox = Path.Combine(Path.GetTempPath(), "forge-files-" + Guid.NewGuid().ToString("N"));
    private string Root => Path.Combine(sandbox, "ops");
    private int reloads;
    public FileTests()
    {
        Directory.CreateDirectory(Path.Combine(Root, "machines", "conveyor"));
        Directory.CreateDirectory(Path.Combine(Root, "components", "vfd"));
        Write("machines/conveyor/README.md", "original");
        Write("machines/conveyor/config.json", "{\"value\":1}");
        Write("machines/conveyor/main.m", "x = 1;\n");
        Write("components/vfd/drive.m", "x = 2;\n");
    }
    private void Write(string path, string text) => File.WriteAllText(Path.Combine(Root, path), text, new UTF8Encoding(false));
    private StudioFileService Service(bool allowed = true, Func<CancellationToken, Task>? reload = null) =>
        new(Root, allowed, reload ?? (_ => { reloads++; return Task.CompletedTask; }));

    [Fact] public async Task ListsMachineAndLoadedComponentsAndOpens()
    {
        var service = Service();
        Assert.Equal(4, service.List("Conveyor").Count);
        Assert.Contains(service.List("Conveyor"), file => file.Path == "components/vfd/drive.m");
        Assert.Equal("original", await service.OpenAsync("machines/conveyor/README.md"));
    }

    [Theory]
    [InlineData("../outside.md")]
    [InlineData("machines/../../outside.md")]
    [InlineData("machines\\..\\..\\outside.md")]
    [InlineData("/outside.md")]
    [InlineData("C:\\outside.md")]
    [InlineData("machines/conveyor/README.md:stream.md")]
    [InlineData("machines/./conveyor/README.md")]
    [InlineData("machines//conveyor/README.md")]
    [InlineData("machines/conveyor./README.md")]
    public async Task RejectsTraversalAndRootedPathsForEveryOperation(string path)
    {
        var service = Service();
        await Assert.ThrowsAsync<SecurityException>(() => service.OpenAsync(path));
        Assert.Throws<SecurityException>(() => service.Validate(path, "new"));
        await Assert.ThrowsAsync<SecurityException>(() => service.SaveAsync(path, "new"));
        Assert.Equal(0, reloads);
    }

    // Mutation sentinel: dropping traversal + the directory-boundary containment check
    // makes this fail. Merely matching the root prefix would allow ops-escape.
    [Fact] public async Task ContainmentMutationSentinelRejectsSiblingWithSamePrefix()
    {
        var sibling = Path.Combine(sandbox, "ops-escape");
        Directory.CreateDirectory(sibling);
        var outside = Path.Combine(sibling, "outside.md");
        File.WriteAllText(outside, "untouched");
        var service = Service();
        await Assert.ThrowsAsync<SecurityException>(() => service.SaveAsync("../ops-escape/outside.md", "corrupted"));
        Assert.Equal("untouched", File.ReadAllText(outside));
        Assert.Equal(0, reloads);
    }

    [Theory]
    [InlineData(".txt")]
    [InlineData(".cs")]
    [InlineData(".m.exe")]
    public async Task RejectsWrongExtension(string extension)
    {
        var path = "machines/conveyor/file" + extension;
        Write(path, "original");
        var service = Service();
        Assert.DoesNotContain(service.List("conveyor"), file => file.Path == path);
        await Assert.ThrowsAsync<SecurityException>(() => service.OpenAsync(path));
        Assert.Throws<SecurityException>(() => service.Validate(path, "new"));
        await Assert.ThrowsAsync<SecurityException>(() => service.SaveAsync(path, "new"));
        Assert.Equal("original", File.ReadAllText(Path.Combine(Root, path)));
    }

    [Fact] public async Task RejectsOversizedExistingFileAndUtf8Save()
    {
        var service = Service();
        var path = "machines/conveyor/README.md";
        var result = await service.SaveAsync(path, new string('€', StudioFileService.MaximumBytes / 3 + 1));
        Assert.False(result.Saved); Assert.Single(result.Errors);
        Assert.Equal("original", await service.OpenAsync(path));
        Write(path, new string('a', StudioFileService.MaximumBytes + 1));
        Assert.Contains(service.List("conveyor"), file => file.Path == path && file.Size > StudioFileService.MaximumBytes);
        await Assert.ThrowsAsync<InvalidDataException>(() => service.OpenAsync(path));
        await Assert.ThrowsAsync<InvalidDataException>(() => service.SaveAsync(path, "new"));
        Assert.Equal(0, reloads);
    }

    [Theory]
    [InlineData("machines/conveyor/main.m", "function =", 1)]
    [InlineData("machines/conveyor/config.json", "{\n\"value\": }", 2)]
    [InlineData("machines/conveyor/hmi.svg", "<svg>\n</broken>", 2)]
    public async Task ValidationErrorsCarryFileAndLineAndNeverWrite(string path, string invalid, int expectedLine)
    {
        if (path.EndsWith(".svg")) Write(path, "<svg/>");
        var service = Service();
        var before = File.ReadAllBytes(Path.Combine(Root, path));
        var result = await service.SaveAsync(path, invalid);
        Assert.False(result.Saved); Assert.False(result.Reloaded);
        var error = Assert.Single(result.Errors);
        Assert.Equal(path, error.Path); Assert.Equal(expectedLine, error.Line);
        Assert.Equal(before, File.ReadAllBytes(Path.Combine(Root, path)));
        Assert.Empty(Directory.GetFiles(Root, ".forge-*.tmp", SearchOption.AllDirectories));
        Assert.Equal(0, reloads);
    }

    [Fact] public void SvgDisallowsExternalEntitiesAndValidationDoesNotExecuteScripts()
    {
        Write("machines/conveyor/hmi.svg", "<svg/>");
        var service = Service();
        Assert.NotEmpty(service.Validate("machines/conveyor/hmi.svg", "<!DOCTYPE svg SYSTEM 'file:///secret'><svg/>"));
        Assert.Empty(service.Validate("machines/conveyor/main.m", "unknown_function_that_must_not_execute();"));
    }

    [Fact] public async Task AtomicSaveIsCompleteBeforeReloadAndLeavesNoTemporaryFiles()
    {
        var path = "machines/conveyor/README.md";
        var content = new string('λ', 100_000);
        var service = Service(reload: _ =>
        {
            Assert.Equal(content, File.ReadAllText(Path.Combine(Root, path)));
            Assert.Empty(Directory.GetFiles(Root, ".forge-*.tmp", SearchOption.AllDirectories));
            reloads++;
            return Task.CompletedTask;
        });
        var result = await service.SaveAsync(path, content);
        Assert.True(result.Saved); Assert.True(result.Reloaded); Assert.Empty(result.Errors);
        Assert.Equal(1, reloads);
        Assert.Equal(content, await service.OpenAsync(path));
    }

    [Fact] public async Task SeparateCircuitServicesSerializeSaveAndReload()
    {
        int active = 0, maximum = 0;
        async Task Reload(CancellationToken token)
        {
            var current = Interlocked.Increment(ref active);
            maximum = Math.Max(maximum, current);
            await Task.Delay(20, token);
            Interlocked.Decrement(ref active);
        }
        var first = Service(reload: Reload); var second = Service(reload: Reload);
        var results = await Task.WhenAll(first.SaveAsync("machines/conveyor/README.md", "first"), second.SaveAsync("machines/conveyor/README.md", "second"));
        Assert.All(results, result => Assert.True(result.Reloaded));
        Assert.Equal(1, maximum);
        Assert.Equal("second", await second.OpenAsync("machines/conveyor/README.md"));
        Assert.Empty(Directory.GetFiles(Root, ".forge-*.tmp", SearchOption.AllDirectories));
    }

    [Fact] public async Task CancelledSaveDoesNotModifyOrReload()
    {
        using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Service().SaveAsync("machines/conveyor/README.md", "new", cancelled.Token));
        Assert.Equal("original", File.ReadAllText(Path.Combine(Root, "machines/conveyor/README.md")));
        Assert.Equal(0, reloads);
    }

    [Fact] public async Task ReloadFailureReportsSavedWithoutClaimingReloaded()
    {
        var result = await Service(reload: _ => throw new InvalidOperationException("fault")).SaveAsync("machines/conveyor/README.md", "new");
        Assert.True(result.Saved); Assert.False(result.Reloaded);
        Assert.Contains("fault", Assert.Single(result.Errors).Message);
        Assert.Equal("new", File.ReadAllText(Path.Combine(Root, "machines/conveyor/README.md")));
    }

    [Fact] public async Task RejectsDirectoryAndFileSymlinksIncludingAfterOpen()
    {
        var outside = Path.Combine(sandbox, "outside"); Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "outside.md"), "untouched");
        var directoryLink = Path.Combine(Root, "machines/conveyor/link");
        Directory.CreateSymbolicLink(directoryLink, outside);
        var service = Service();
        await Assert.ThrowsAsync<SecurityException>(() => service.OpenAsync("machines/conveyor/link/outside.md"));
        await Assert.ThrowsAsync<SecurityException>(() => service.SaveAsync("machines/conveyor/link/outside.md", "bad"));
        Assert.DoesNotContain(service.List("conveyor"), file => file.Path.Contains("/link/"));
        // Replace a legitimately opened file with a symlink before saving; no cached approval.
        var path = "machines/conveyor/README.md";
        Assert.Equal("original", await service.OpenAsync(path));
        File.Delete(Path.Combine(Root, path));
        File.CreateSymbolicLink(Path.Combine(Root, path), Path.Combine(outside, "outside.md"));
        await Assert.ThrowsAsync<SecurityException>(() => service.SaveAsync(path, "bad"));
        Assert.Throws<SecurityException>(() => service.Validate(path, "bad"));
        Assert.Equal("untouched", File.ReadAllText(Path.Combine(outside, "outside.md")));
        Assert.Equal(0, reloads);
    }

    [Fact] public async Task RejectsInRootSymlinkAndRootReplacedAfterConstruction()
    {
        File.CreateSymbolicLink(Path.Combine(Root, "machines/conveyor/alias.md"), Path.Combine(Root, "machines/conveyor/README.md"));
        var service = Service();
        await Assert.ThrowsAsync<SecurityException>(() => service.OpenAsync("machines/conveyor/alias.md"));
        var relocated = Path.Combine(sandbox, "relocated");
        Directory.Move(Root, relocated);
        Directory.CreateSymbolicLink(Root, relocated);
        await Assert.ThrowsAsync<SecurityException>(() => service.SaveAsync("machines/conveyor/README.md", "bad"));
        await Assert.ThrowsAsync<SecurityException>(() => service.ReloadAsync());
        Assert.Equal("original", File.ReadAllText(Path.Combine(relocated, "machines/conveyor/README.md")));
    }

    [Fact] public async Task DisabledServiceRejectsEveryOperation()
    {
        var service = Service(false);
        Assert.Throws<SecurityException>(() => service.List("conveyor"));
        Assert.Throws<SecurityException>(() => service.Validate("machines/conveyor/README.md", "bad"));
        await Assert.ThrowsAsync<SecurityException>(() => service.OpenAsync("machines/conveyor/README.md"));
        await Assert.ThrowsAsync<SecurityException>(() => service.SaveAsync("machines/conveyor/README.md", "bad"));
        await Assert.ThrowsAsync<SecurityException>(() => service.ReloadAsync());
    }

    [Theory]
    [InlineData("127.0.0.1", "127.0.0.1", "http://localhost:5090", false, true)]
    [InlineData("::1", "::1", "http://[::1]:5090", false, true)]
    [InlineData("::ffff:127.0.0.1", "127.0.0.1", null, false, true)]
    [InlineData("192.0.2.10", "127.0.0.1", null, false, false)]
    [InlineData("127.0.0.1", "192.0.2.10", null, false, false)]
    [InlineData("127.0.0.1", "127.0.0.1", "http://0.0.0.0:5090", false, false)]
    [InlineData("127.0.0.1", "127.0.0.1", "http://localhost:5090;http://*:5091", false, false)]
    [InlineData("192.0.2.10", "192.0.2.11", null, true, true)]
    public void EditingPermissionFailsClosed(string remote, string local, string? urls, bool allowRemote, bool expected)
    {
        var request = new DefaultHttpContext();
        request.Connection.RemoteIpAddress = IPAddress.Parse(remote); request.Connection.LocalIpAddress = IPAddress.Parse(local);
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        { ["urls"] = urls, ["Ops:AllowRemoteEditing"] = allowRemote.ToString() }).Build();
        Assert.Equal(expected, StudioFileService.EditingAllowed(request, config));
        if (!allowRemote) Assert.False(StudioFileService.EditingAllowed(null, config));
    }

    [Fact] public async Task DisabledPageRendersWarningWithoutCreatingEditor()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Ops:Root"] = Root }).Build();
        await using var runtime = new StudioRuntime(config);
        using var context = new TestContext();
        context.Services.AddSingleton(runtime); context.Services.AddSingleton(Service(false));
        var page = context.RenderComponent<Files>();
        Assert.Contains("scripts run with the privileges of this process", page.Markup);
        Assert.Contains("disabled for non-loopback requests", page.Markup);
        Assert.Empty(page.FindAll("button"));
        Assert.Empty(context.JSInterop.Invocations);
    }

    public void Dispose()
    {
        // Explicitly unlink reparse points before recursive cleanup, never traverse them.
        Remove(sandbox);
        static void Remove(string directory)
        {
            foreach (var entry in Directory.EnumerateFileSystemEntries(directory))
            {
                var attributes = File.GetAttributes(entry);
                if ((attributes & FileAttributes.Directory) != 0)
                {
                    if ((attributes & FileAttributes.ReparsePoint) != 0) Directory.Delete(entry);
                    else Remove(entry);
                }
                else File.Delete(entry);
            }
            Directory.Delete(directory);
        }
    }
}
