using System.Reflection;
using ForgeHostLib;
using ForgeScreensLib;
using ForgeScriptingLib;
using IndustrialSimLib;
using MqttServerLib;
using OpcUaServerLib;
using Opc.Ua;

namespace ForgeApp.Services;

public sealed class StudioRuntime : ISignalSource, IAsyncDisposable
{
    public string OpsRoot { get; }
    public SimulationHost Host { get; private set; }
    public bool OpcUa { get; set; } = true;
    public bool Mqtt { get; set; }
    public bool OpcUaAllowCommands { get; set; }
    public bool MqttAllowCommands { get; set; }
    public string Endpoint { get; set; } = "opc.tcp://localhost:4840/ForgeSim";
    public int MqttPort { get; set; } = 1883;
    public string Name => ScreenSources.Local;
    public bool Connected => Host.State == SimulationHostState.Running;
    public string Status => Host.State.ToString();
    public StudioRuntime(IConfiguration configuration)
    {
        OpsRoot = ResolveRoot(configuration["Ops:Root"]);
        OpcUaAllowCommands = configuration.GetValue("Protocols:OpcUa:AllowCommands", false);
        MqttAllowCommands = configuration.GetValue("Protocols:Mqtt:AllowCommands", false);
        Host = Create("Conveyor");
    }
    public static string ResolveRoot(string? configured)
    {
        if (!string.IsNullOrWhiteSpace(configured)) return Path.GetFullPath(configured);
        foreach (var start in new[] { Environment.CurrentDirectory, AppContext.BaseDirectory })
            for (var dir = new DirectoryInfo(start); dir is not null; dir = dir.Parent)
                if (Directory.Exists(Path.Combine(dir.FullName, "ops", "machines", "conveyor", "hmi")))
                    return Path.Combine(dir.FullName, "ops");
        // Development outputs are external to the repository, not descendants of ops/.
        var developmentRoot = typeof(StudioRuntime).Assembly.GetCustomAttributes<System.Reflection.AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == "DevelopmentOpsRoot")?.Value;
        if (developmentRoot is not null && Directory.Exists(Path.Combine(developmentRoot, "machines")))
            return developmentRoot;
        throw new DirectoryNotFoundException("Cannot find ops/. Start near ops/ or specify --Ops:Root=<script directory>.");
    }
    private SimulationHost Create(string machine)
    {
        var registry = new MachineRegistry(OpsRoot, scriptedFactory: folder => folder.Equals("conveyor", StringComparison.OrdinalIgnoreCase)
            ? ForgeSimulationLib.SimulationMachineFactory.Create("Conveyor", OpsRoot, new ForgeHostLib.ConveyorOptions())
            : new ScriptedMachine(OpsRoot, folder));
        return new(registry, [new OpcUaProtocolAdapter(Endpoint), new MqttProtocolAdapter(MqttPort, "ForgeSim")],
            (OpcUa ? new[] { "OpcUa" } : []).Concat(Mqtt ? ["Mqtt"] : []), machine,
            commandProtocols: (OpcUaAllowCommands ? new[] { "OpcUa" } : []).Concat(MqttAllowCommands ? ["Mqtt"] : []));
    }
    public async Task ApplyAsync(string selected)
    {
        if (Host.State != SimulationHostState.Stopped) throw new InvalidOperationException("Stop before changing machine or protocols.");
        await Host.DisposeAsync();
        Host = Create(selected);
    }
    public SignalValue? Get(string node) => Host.Snapshot.Values.TryGetValue(node, out var value) ? new(value, Opc.Ua.StatusCodes.Good, DateTime.UtcNow) : null;
    public async ValueTask DisposeAsync() => await Host.DisposeAsync();
}
