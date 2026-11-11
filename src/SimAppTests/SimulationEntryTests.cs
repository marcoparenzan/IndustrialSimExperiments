using System.Diagnostics;
using System.Text;
using SimApp.Services;
using Xunit;

namespace SimAppTests;
public class SimulationEntryTests
{
    [Fact]
    public async Task SimRunAcceptsDocumentedSwitchesAndEnablesCommands()
    {
        Assert.Equal("sim", typeof(StudioRuntime).Assembly.GetName().Name);
        var text = await Execute("REMOTE COMMANDS ENABLED", "run", "--machine", "Conveyor", "--protocols", "Console", "--step-seconds", "0.01", "--speed-factor", "1", "--duration", "0.03", "--opcua-endpoint", "opc.tcp://localhost:14901/Sim", "--mqtt-port", "14902", "--mqtt-topic-root", "Smoke", "--console-refresh-ms", "100", "--Commands:Enabled=true");
        Assert.Contains("REMOTE COMMANDS ENABLED", text);
    }

    [Fact]
    public async Task HelpListsAllFiveSimCommands()
    {
        var text = await Execute("sim studio", "--help");
        foreach (var command in new[] { "studio", "run", "course", "gateway", "scripts" })
            Assert.Contains("sim " + command, text);
        Assert.DoesNotContain("sim sim", text, StringComparison.OrdinalIgnoreCase);
    }

    private static string BuiltExecutable()
    {
        var output = new DirectoryInfo(AppContext.BaseDirectory);
        var name = OperatingSystem.IsWindows() ? "sim.exe" : "sim";
        // Support a copied app host and the SDK's external artifacts layout, including
        // custom ArtifactsPath values. No CLI/project evaluation or rebuild is needed.
        string[] candidates =
        [
            Path.Combine(output.FullName, name),
            Path.Combine(output.Parent?.Parent?.FullName ?? output.FullName, "SimApp", output.Name, name)
        ];
        var executable = candidates.FirstOrDefault(File.Exists);
        Assert.True(executable is not null, "Build SimApp before testing. Checked: " + string.Join(", ", candidates));
        return executable!;
    }

    private static async Task<string> Execute(string expectedLine, params string[] arguments)
    {
        var output = new StringBuilder();
        var outputGate = new object();
        var observed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var start = new ProcessStartInfo(BuiltExecutable())
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = Directory.GetParent(StudioRuntime.ResolveRoot(null))!.FullName
        };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = new Process { StartInfo = start };
        void Capture(object sender, DataReceivedEventArgs e)
        {
            if (e.Data is null) return;
            lock (outputGate) output.AppendLine(e.Data);
            if (e.Data.Contains(expectedLine, StringComparison.Ordinal)) observed.TrySetResult();
        }
        string Transcript() { lock (outputGate) return output.ToString(); }
        process.OutputDataReceived += Capture;
        process.ErrorDataReceived += Capture;
        Assert.True(process.Start(), "Could not start built sim executable.");
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        using var ceiling = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        try
        {
            var exited = process.WaitForExitAsync(ceiling.Token);
            // Fail promptly if the process exits without the line; otherwise wait for
            // observable readiness, then successful exit within the same total ceiling.
            await Task.WhenAny(observed.Task, exited).WaitAsync(ceiling.Token);
            if (!observed.Task.IsCompleted && exited.IsCompleted)
            {
                await exited;
                Assert.Contains(expectedLine, Transcript());
            }
            await observed.Task.WaitAsync(ceiling.Token);
            await exited;
            Assert.True(process.ExitCode == 0, Transcript());
            return Transcript();
        }
        catch (OperationCanceledException) when (ceiling.IsCancellationRequested)
        {
            throw new TimeoutException($"Built sim did not emit '{expectedLine}' and exit successfully within 60 seconds.\n{Transcript()}");
        }
        finally
        {
            // This Process object was started by this test; never select an image name
            // or a foreign PID. Kill its descendants only if it has not already exited.
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync();
            }
        }
    }
}
