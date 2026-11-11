using System.Reflection;
using ConveyorSimLib;
using ForgeScriptingLib;
using ForgeSimulationLib.Cli;
using Microsoft.Extensions.Configuration;
using Spectre.Console.Cli;

namespace ForgeSimulationLib.Tests;

public sealed class SimulationContractsTests
{
    [Fact]
    public void AllOriginalFlagsAndAliasesRemainDeclared()
    {
        string[] flags = typeof(SimulationSettings).GetProperties()
            .SelectMany(p => p.CustomAttributes)
            .Where(a => a.AttributeType == typeof(CommandOptionAttribute))
            .Select(a => (string)a.ConstructorArguments[0].Value!).ToArray();
        Assert.Equal(new[]
        {
            "-m|--machine <NAME>", "-p|--protocols <NAMES>", "--step-seconds <SECONDS>",
            "-s|--speed-factor <FACTOR>", "-d|--duration <SECONDS>", "--opcua-endpoint <URL>",
            "--mqtt-port <PORT>", "--mqtt-topic-root <ROOT>", "--console-refresh-ms <MILLISECONDS>",
            "--Commands:Enabled|--commands-enabled <BOOL>"
        }.Order(), flags.Order());
    }

    [Fact]
    public void NormalizationPreservesEveryOtherArgumentAndDocumentedBooleanForm()
    {
        string[] input = ["-m", "ConveyorCs", "--Commands:Enabled=true", "-p", "Console", "--duration", "0.1"];
        Assert.Equal(["-m", "ConveyorCs", "--commands-enabled", "true", "-p", "Console", "--duration", "0.1"],
            ForgeSimCommandLine.Normalize(input));
        Assert.Equal("--commands:enabled=true", ForgeSimCommandLine.Normalize(["--commands:enabled=true"])[0]);
        Assert.Throws<ArgumentNullException>(() => ForgeSimCommandLine.Normalize(null!));
    }

    [Fact]
    public void DefaultsAreEmbeddedAndLowerPriorityThanCallerSettings()
    {
        var config = new ConfigurationManager();
        config.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Logging:LogLevel:Default"] = "Warning", ["Simulation:SpeedFactor"] = "2"
        });
        SimulationConfiguration.AddDefaults(config);
        Assert.Equal("Conveyor", config["Simulation:Machine"]);
        Assert.Equal(["OpcUa", "Mqtt", "Console"], config.GetSection("Simulation:Protocols").Get<string[]>()!);
        Assert.Equal("ops", config["Ops:Root"]);
        Assert.Equal("Warning", config["Logging:LogLevel:Default"]);
        Assert.Equal(2, config.GetValue<double>("Simulation:SpeedFactor"));
        Assert.False(config.GetValue<bool>("Commands:Enabled"));
    }

    [Fact]
    public async Task RuntimeResolvesDefaultOpsBesideExecutableAndRetainsConveyorCsAlias()
    {
        var config = SimulationConfiguration.AddDefaults(new ConfigurationManager());
        await using var host = ForgeSimRuntime.Create(config, []);
        Assert.Equal("Conveyor", host.SelectedMachine);
        Assert.Contains("ConveyorCs", host.AvailableMachines);
        Assert.Empty(host.EnabledProtocols);
        await host.StartAsync();
        Assert.Equal(SimulationHostState.Running, host.State);
        await host.StopAsync();
        await host.SelectAsync("ConveyorCs");
        await host.StartAsync();
        Assert.Equal(SimulationHostState.Running, host.State);
        await host.StopAsync();
    }

    [Fact]
    public void FactoryUsesHostOptionsForBothModels()
    {
        Assert.Equal("ForgeHostLib", typeof(ConveyorOptions).Namespace);
        string root = Path.Combine(AppContext.BaseDirectory, "ops");
        var options = new ConveyorOptions { SegmentCount = 1, TargetFrequencyHz = 20 };
        using var script = (ScriptedMachine)SimulationMachineFactory.Create("conveyor", root, options);
        var model = Assert.IsType<ConveyorMachine>(SimulationMachineFactory.Create("ConveyorCs", root, options));
        for (int tick = 0; tick < 100; tick++) { script.Step(0.01); model.Step(0.01); }
        Assert.Equal(model.SimulationTime, script.SimulationTime, 12);
        Assert.Equal(20.0, script.Tags.Single(t => t.Path.EndsWith(".Vfd.TargetFrequency")).Value);
        Assert.Throws<InvalidOperationException>(() => SimulationMachineFactory.Create("missing", root, options));
    }

    [Fact]
    public void SettingsValidationIsUnchanged()
    {
        Assert.True(new SimulationSettings().Validate().Successful);
        Assert.True(new SimulationSettings { DurationSeconds = 0, CommandsEnabled = "true" }.Validate().Successful);
        Assert.False(new SimulationSettings { StepSeconds = 0 }.Validate().Successful);
        Assert.False(new SimulationSettings { SpeedFactor = -1 }.Validate().Successful);
        Assert.False(new SimulationSettings { DurationSeconds = -1 }.Validate().Successful);
        Assert.False(new SimulationSettings { MqttPort = 65536 }.Validate().Successful);
        Assert.False(new SimulationSettings { ConsoleRefreshMilliseconds = 0 }.Validate().Successful);
        Assert.False(new SimulationSettings { CommandsEnabled = "invalid" }.Validate().Successful);
    }
}
