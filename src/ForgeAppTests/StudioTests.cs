using Bunit;
using ForgeApp.Services;
using ForgeApp.Components.Pages;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
namespace ForgeAppTests;
public class StudioTests
{
    internal static string Root => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "..", "..", "2026", "IoTHub", "IndustrialSimExperiments", "ops"));
    internal static StudioRuntime Runtime() => new(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?> { ["Ops:Root"] = Environment.GetEnvironmentVariable("FORGE_TEST_OPS") ?? "D:/Dev/2026/IoTHub/IndustrialSimExperiments/ops" }).Build());
    [Fact] public async Task DefaultsAreSafeAndSelectionResets()
    {
        await using var runtime = Runtime();
        Assert.False(runtime.OpcUaAllowCommands); Assert.False(runtime.MqttAllowCommands);
        Assert.Contains("Conveyor", runtime.Host.AvailableMachines);
        runtime.OpcUa = false; await runtime.ApplyAsync("Conveyor");
        Assert.Empty(runtime.Host.EnabledProtocols);
        await runtime.Host.StartAsync();
        await TestWait.UntilAsync(() => runtime.Host.Snapshot.SimulationTime > 0, "first simulation tick");
        Assert.True(runtime.Host.Snapshot.SimulationTime > 0);
        await Assert.ThrowsAsync<InvalidOperationException>(() => runtime.ApplyAsync("Conveyor"));
        await runtime.Host.StopAsync();
    }
    [Fact] public async Task MachinesPageShowsControls()
    {
        await using var runtime = Runtime(); using var context = new TestContext();
        context.Services.AddSingleton(runtime);
        var page = context.RenderComponent<Home>();
        Assert.Contains("Machines", page.Markup); Assert.Contains("AllowCommands", page.Markup);
        Assert.Contains("Ops:Root", page.Markup); Assert.Equal(3, page.FindAll("button").Count);
    }
}
