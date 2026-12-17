using ConsoleDashboardLib;

using SimHostLib;
using SimScriptingLib;
using IndustrialSimLib;
using Microsoft.Extensions.Configuration;
using MqttServerLib;
using OpcUaServerLib;

namespace SimulationLib;

public static class SimRuntime
{
    public static SimulationHost Create(IConfiguration configuration, IReadOnlyList<string> enabledProtocols)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ConveyorOptions options = configuration.GetSection("Machines:Conveyor").Get<ConveyorOptions>() ?? new();
        string configuredRoot = configuration["Ops:Root"] ?? "ops";
        string opsRoot = Path.IsPathRooted(configuredRoot)
            ? configuredRoot
            : Path.Combine(AppContext.BaseDirectory, configuredRoot);

        var registry = new MachineRegistry(
            opsRoot,
            [],
            folder => folder.Equals("conveyor", StringComparison.OrdinalIgnoreCase)
                ? SimulationMachineFactory.Create("Conveyor", opsRoot, options)
                : new ScriptedMachine(opsRoot, folder));
        IProtocolAdapter[] adapters =
        [
            new OpcUaProtocolAdapter(configuration["Protocols:OpcUa:Endpoint"] ?? "opc.tcp://localhost:4840/Sim"),
            new MqttProtocolAdapter(
                configuration.GetValue("Protocols:Mqtt:Port", 1883),
                configuration["Protocols:Mqtt:TopicRoot"] ?? "Sim"),
            new ConsoleDashboardProtocolAdapter(TimeSpan.FromMilliseconds(
                configuration.GetValue("Protocols:Console:RefreshIntervalMs", 200))),
        ];
        bool commandsEnabled = configuration.GetValue("Commands:Enabled", false);
        var host = new SimulationHost(
            registry,
            adapters,
            enabledProtocols,
            configuration["Simulation:Machine"] ?? "Conveyor",
            configuration.GetValue("Simulation:StepSeconds", 0.01),
            configuration.GetValue("Simulation:SpeedFactor", 1.0),
            commandsEnabled ? ["OpcUa", "Mqtt"] : []);
        if (configuration["Simulation:Scenario"] is { Length: > 0 } scenario)
            host.Scenario = Scenario.Load(ScenarioPath(scenario, opsRoot, host.SelectedMachine));
        return host;
    }

    /// <summary>A file that exists, or the scenario of that name shipped for the machine.</summary>
    private static string ScenarioPath(string nameOrFile, string opsRoot, string machine)
    {
        if (File.Exists(nameOrFile)) return Path.GetFullPath(nameOrFile);
        string shipped = Path.Combine(opsRoot, "scenarios", machine.ToLowerInvariant(), nameOrFile + ".json");
        return File.Exists(shipped)
            ? shipped
            : throw new FileNotFoundException($"No scenario '{nameOrFile}': give a file, or a name from ops/scenarios.");
    }
}

