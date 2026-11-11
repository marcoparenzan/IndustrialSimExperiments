using Bunit;
using ForgeApp.Components.Pages;
using ForgeScreensLib;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
namespace ForgeAppTests;
public class HmiTests
{
    [Fact] public async Task HotspotStopsMachineAndPanelValidates()
    {
        await using var runtime=StudioTests.Runtime();runtime.OpcUa=false;await runtime.ApplyAsync("Conveyor");await runtime.Host.StartAsync();
        await TestWait.UntilAsync(() => Convert.ToDouble(runtime.Host.Snapshot.Values.GetValueOrDefault("Segments.Segment0.Vfd.OutputFrequency")) >= 29, "drive reaches operating frequency", TimeSpan.FromSeconds(15));
        using var context=new TestContext();context.Services.AddSingleton(runtime);context.Services.AddSingleton<ISignalSource>(runtime);context.Services.AddSingleton<SignalSources>();
        var page=context.RenderComponent<Hmi>(p=>p.Add(x=>x.Screen,"vfd"));
        Assert.Contains("DC bus",page.Markup);Assert.Contains("Command panel",page.Markup);
        // Find and dispatch atomically on the renderer: the live timer can otherwise replace the event ID.
        await page.InvokeAsync(() => page.FindAll("button.hotspot")[0].ClickAsync(new()));
        page.WaitForAssertion(()=>Assert.Contains("Good",page.Markup));
        await TestWait.UntilAsync(() => Convert.ToDouble(runtime.Host.Snapshot.Values["Segments.Segment0.Vfd.OutputFrequency"]) == 0, "Stop ramp completes", TimeSpan.FromSeconds(15));
        Assert.True(Convert.ToDouble(runtime.Host.Snapshot.Values["Segments.Segment0.Vfd.OutputFrequency"]) < 30);
        Assert.Contains("SetTargetFrequency",page.Markup);
        await runtime.Host.StopAsync();
    }
}
