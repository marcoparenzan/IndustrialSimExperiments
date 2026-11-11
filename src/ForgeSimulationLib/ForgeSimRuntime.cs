using ConsoleDashboardLib;
using ConveyorSimLib;
using ForgeHostLib;
using ForgeScriptingLib;
using IndustrialSimLib;
using Microsoft.Extensions.Configuration;
using MqttServerLib;
using OpcUaServerLib;

namespace ForgeSimulationLib;

public static class ForgeSimRuntime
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
            [new MachineRegistration("ConveyorCs", () => new ConveyorMachine(options))],
            folder => folder.Equals("conveyor", StringComparison.OrdinalIgnoreCase)
                ? SimulationMachineFactory.Create("Conveyor", opsRoot, options)
                : new ScriptedMachine(opsRoot, folder));
        IProtocolAdapter[] adapters =
        [
            new OpcUaProtocolAdapter(configuration["Protocols:OpcUa:Endpoint"] ?? "opc.tcp://localhost:4840/ForgeSim"),
            new MqttProtocolAdapter(
                configuration.GetValue("Protocols:Mqtt:Port", 1883),
                configuration["Protocols:Mqtt:TopicRoot"] ?? "ForgeSim"),
            new ConsoleDashboardProtocolAdapter(TimeSpan.FromMilliseconds(
                configuration.GetValue("Protocols:Console:RefreshIntervalMs", 200))),
        ];
        bool commandsEnabled = configuration.GetValue("Commands:Enabled", false);
        return new SimulationHost(
            registry,
            adapters,
            enabledProtocols,
            configuration["Simulation:Machine"] ?? "Conveyor",
            configuration.GetValue("Simulation:StepSeconds", 0.01),
            configuration.GetValue("Simulation:SpeedFactor", 1.0),
            commandsEnabled ? ["OpcUa", "Mqtt"] : []);
    }
}
