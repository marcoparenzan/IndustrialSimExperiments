using ForgeHostLib;
using ForgeScreensLib;
using IndustrialSimLib;
using Opc.Ua;

namespace IndustrialSim.Tests;

public sealed class ScreenCatalogTests
{
    [Fact]
    public void SharedTailwindAssetContainsTheForgeTheme()
    {
        string repository = Directory.GetParent(ConveyorScriptContractTests.OpsRoot())!.FullName;
        string css = File.ReadAllText(Path.Combine(repository, "src", "ForgeScreensLib", "wwwroot", "forge.css"));

        Assert.Contains("tailwindcss v4.3.3", css);
        Assert.Contains("--color-forge-accent", css);
        Assert.Contains(".app-frame", css);
    }

    [Fact]
    public void MachineCatalogLoadsHmiDefinitionFromOps()
    {
        ScreenCatalog catalog = ScreenCatalog.ForMachine(ConveyorScriptContractTests.OpsRoot(), "conveyor");

        ScreenDefinition screen = Assert.Single(catalog.Screens);
        Assert.Equal("vfd", screen.Id);
        Assert.Equal(ScreenSources.Local, screen.Source);
        Assert.Equal("/hmi-assets/conveyor/vfd.svg", screen.Background);
        Assert.Contains(screen.Labels, label => label.Node == "Segments.Segment0.Vfd.OutputFrequency");
    }

    [Fact]
    public async Task LocalSignalSourceReadsTheHostsImmutableSnapshot()
    {
        var registry = new MachineRegistry(
            ConveyorScriptContractTests.OpsRoot(),
            [new MachineRegistration("Signals", () => new SignalMachine())],
            _ => new SignalMachine());
        await using var host = new SimulationHost(registry, [], [], "Signals", 0.005, 10);
        var source = new LocalSignalSource(host);
        await host.StartAsync();
        for (int attempt = 0; attempt < 500 && source.Get("Line.Value") is null; attempt++) await Task.Delay(10);

        SignalValue signal = Assert.IsType<SignalValue>(source.Get("Line.Value"));
        Assert.True(source.Connected);
        Assert.True(StatusCode.IsGood(signal.Quality));
        Assert.Equal(42.0, signal.Value);
        await host.StopAsync();
    }

    private sealed class SignalMachine : IMachineModule
    {
        public string Name => "Signals";
        public double SimulationTime { get; private set; }
        public IReadOnlyCollection<SimulationTag> Tags => [SimulationTag.Create("Line.Value", () => 42.0)];
        public void Step(double deltaTimeSeconds) => SimulationTime += deltaTimeSeconds;
    }
}
