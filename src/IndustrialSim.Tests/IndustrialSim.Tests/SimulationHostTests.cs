using ForgeHostLib;
using IndustrialSimLib;

namespace IndustrialSim.Tests;

public sealed class SimulationHostTests
{
    [Fact]
    public async Task RegistryDiscoversScriptsAndHostOrdersCommandsStepSnapshotAndPublishOnTickThread()
    {
        FakeMachine? current = null;
        var registry = new MachineRegistry(
            ConveyorScriptContractTests.OpsRoot(),
            [new MachineRegistration("Fake", () => current = new FakeMachine())],
            _ => new FakeMachine());
        Assert.Contains("Conveyor", registry.AvailableMachines);

        var adapter = new FakeAdapter();
        await using var host = new SimulationHost(registry, [adapter], ["Test"], "Fake", 0.005, 10);
        await host.StartAsync();
        int callerThread = Environment.CurrentManagedThreadId;
        MachineCommandResult result = await host.DispatchAsync("Set", new Dictionary<string, object?> { ["value"] = 42.0 });
        await WaitUntilAsync(() => host.Snapshot.Values.TryGetValue("Value", out object? value) && Equals(value, 42.0));

        Assert.Equal(CommandStatus.Good, result.Status);
        Assert.NotEqual(callerThread, current!.CommandThread);
        Assert.Equal(current.CommandThread, current.StepThreadAfterCommand);
        Assert.True(current.Log.IndexOf("command") < current.Log.IndexOf("step"));
        Assert.True(current.Log.IndexOf("step") < current.Log.IndexOf("publish"));
        Assert.Equal(SimulationHostState.Running, host.State);
        await Assert.ThrowsAsync<InvalidOperationException>(() => host.SelectAsync("Conveyor"));
        await host.StopAsync();
        Assert.Equal(SimulationHostState.Stopped, host.State);
    }

    [Fact]
    public async Task ReloadCreatesFreshMachineAndRestartsFromZero()
    {
        int created = 0;
        var registry = new MachineRegistry(
            ConveyorScriptContractTests.OpsRoot(),
            [new MachineRegistration("Fake", () => { created++; return new FakeMachine(); })],
            _ => new FakeMachine());
        await using var host = new SimulationHost(registry, [], [], "Fake", 0.01, 10);
        await host.StartAsync();
        await WaitUntilAsync(() => host.Snapshot.SimulationTime > 0);
        await host.ReloadAsync();
        await WaitUntilAsync(() => host.Snapshot.SimulationTime > 0);

        Assert.Equal(2, created);
        Assert.Equal(SimulationHostState.Running, host.State);
        Assert.True(host.Snapshot.SimulationTime < 0.1);
        await host.StopAsync();
    }

    [Fact]
    public async Task TickFailureFaultsHostAndCapturesLastError()
    {
        var registry = new MachineRegistry(
            ConveyorScriptContractTests.OpsRoot(),
            [new MachineRegistration("Broken", () => new FakeMachine(fail: true))],
            _ => new FakeMachine());
        await using var host = new SimulationHost(registry, [], [], "Broken", 0.01, 10);
        await host.StartAsync();
        await WaitUntilAsync(() => host.State == SimulationHostState.Faulted);

        Assert.Contains("planned failure", host.LastError);
        Assert.Equal(CommandStatus.BadInvalidState,
            (await host.DispatchAsync("Set", new Dictionary<string, object?>())).Status);
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (int attempt = 0; attempt < 100 && !condition(); attempt++) await Task.Delay(10);
        Assert.True(condition());
    }

    private sealed class FakeMachine : ICommandableMachine
    {
        private readonly bool fail;
        private double value;
        public FakeMachine(bool fail = false) => this.fail = fail;
        public List<string> Log { get; } = [];
        public int CommandThread { get; private set; }
        public int StepThread { get; private set; }
        public int StepThreadAfterCommand { get; private set; }
        public string Name => "Fake";
        public double SimulationTime { get; private set; }
        public IReadOnlyCollection<SimulationTag> Tags => [SimulationTag.Create("Value", () => value, next => value = next)];
        public IReadOnlyCollection<MachineCommand> Commands => [new("Set", [new("value", typeof(double))])];
        public void Step(double deltaTimeSeconds)
        {
            if (fail) throw new InvalidOperationException("planned failure");
            StepThread = Environment.CurrentManagedThreadId;
            if (CommandThread != 0 && StepThreadAfterCommand == 0) StepThreadAfterCommand = StepThread;
            Log.Add("step"); SimulationTime += deltaTimeSeconds;
        }
        public MachineCommandResult ExecuteCommand(string name, IReadOnlyDictionary<string, object?> arguments)
        {
            CommandThread = Environment.CurrentManagedThreadId; Log.Add("command"); value = (double)arguments["value"]!;
            return new(CommandStatus.Good);
        }
    }

    private sealed class FakeAdapter : IProtocolAdapter
    {
        private FakeMachine? machine;
        public string Name => "Test";
        public Task StartAsync(IMachineModule machine, CancellationToken cancellationToken = default)
        { this.machine = (FakeMachine)machine; return Task.CompletedTask; }
        public Task PublishAsync(CancellationToken cancellationToken = default)
        { machine!.Log.Add("publish"); return Task.CompletedTask; }
        public Task StopAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
