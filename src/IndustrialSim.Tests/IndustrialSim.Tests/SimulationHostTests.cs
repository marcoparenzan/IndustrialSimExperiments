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
        MachineCommandResult result = await host.DispatchAsync("Set", new Dictionary<string, object?> { ["value"] = 42.0 });
        await WaitUntilAsync(() => host.Snapshot.Values.TryGetValue("Value", out object? value) && Equals(value, 42.0));

        Assert.Equal(CommandStatus.Good, result.Status);
        Assert.Equal(SimulationHostState.Running, host.State);
        await Assert.ThrowsAsync<InvalidOperationException>(() => host.SelectAsync("Conveyor"));
        await host.StopAsync();
        Assert.Equal(SimulationHostState.Stopped, host.State);
        Assert.Equal(current!.CommandThread, current.StepThread);
        Assert.Equal(current.CommandThread, current.StepThreadAfterCommand);
        Assert.False(current.CommandIsThreadPool);
        Assert.False(current.StepIsThreadPool);
        var commandIndex = current.Log.IndexOf("command");
        var stepIndex = current.Log.FindIndex(commandIndex + 1, item => item == "step");
        var publishIndex = current.Log.FindIndex(stepIndex + 1, item => item == "publish");
        Assert.True(commandIndex >= 0 && stepIndex > commandIndex && publishIndex > stepIndex);
    }

    [Fact]
    public async Task ReloadCreatesFreshMachineAndRestartsFromZero()
    {
        int created = 0;
        FakeMachine? fresh = null;
        var registry = new MachineRegistry(
            ConveyorScriptContractTests.OpsRoot(),
            [new MachineRegistration("Fake", () => { created++; return fresh = new FakeMachine(); })],
            _ => new FakeMachine());
        await using var host = new SimulationHost(registry, [], [], "Fake", 0.01, 10);
        await host.StartAsync();
        await WaitUntilAsync(() => host.Snapshot.SimulationTime > 0);
        await host.ReloadAsync();
        await WaitUntilAsync(() => host.Snapshot.SimulationTime > 0);

        Assert.Equal(2, created);
        Assert.Equal(SimulationHostState.Running, host.State);
        Assert.Equal(0.0, fresh!.FirstStepStartTime);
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

    [Fact]
    public async Task ThrowingCommandReturnsAnErrorAndDoesNotFaultTheHost()
    {
        var registry = new MachineRegistry(
            ConveyorScriptContractTests.OpsRoot(),
            [new MachineRegistration("Fake", () => new FakeMachine())],
            _ => new FakeMachine());
        await using var host = new SimulationHost(registry, [], [], "Fake", 0.005, 10);
        await host.StartAsync();

        MachineCommandResult result = await host.DispatchAsync("Throw", new Dictionary<string, object?>())
            .WaitAsync(TimeSpan.FromSeconds(1));

        Assert.Equal(CommandStatus.BadInvalidState, result.Status);
        Assert.Contains("planned command failure", result.Message);
        Assert.Equal(SimulationHostState.Running, host.State);
        await WaitUntilAsync(() => host.Snapshot.SimulationTime > 0);
        await host.StopAsync();
    }

    [Fact]
    public async Task StopThenStartResumesTheSameMachineWhileReloadCreatesANewOne()
    {
        int created = 0;
        FakeMachine? fresh = null;
        var registry = new MachineRegistry(
            ConveyorScriptContractTests.OpsRoot(),
            [new MachineRegistration("Fake", () => { created++; return fresh = new FakeMachine(); })],
            _ => new FakeMachine());
        await using var host = new SimulationHost(registry, [], [], "Fake", 0.005, 10);
        await host.StartAsync();
        await WaitUntilAsync(() => host.Snapshot.SimulationTime > 0.02);
        await host.StopAsync();
        double pausedAt = host.Snapshot.SimulationTime;

        await host.StartAsync();
        await WaitUntilAsync(() => host.Snapshot.SimulationTime > pausedAt);
        Assert.Equal(1, created);
        Assert.True(host.Snapshot.SimulationTime > pausedAt);

        await host.ReloadAsync();
        await WaitUntilAsync(() => host.Snapshot.SimulationTime > 0);
        Assert.Equal(2, created);
        Assert.Equal(0.0, fresh!.FirstStepStartTime);
        await host.StopAsync();
    }

    [Fact]
    public async Task CommandsRacingStopAlwaysComplete()
    {
        var registry = new MachineRegistry(
            ConveyorScriptContractTests.OpsRoot(),
            [new MachineRegistration("Fake", () => new FakeMachine())],
            _ => new FakeMachine());
        await using var host = new SimulationHost(registry, [], [], "Fake", 0.005, 10);
        await host.StartAsync();
        Task<MachineCommandResult>[] commands = Enumerable.Range(0, 500)
            .Select(index => host.DispatchAsync("Set", new Dictionary<string, object?> { ["value"] = (double)index }))
            .ToArray();

        await host.StopAsync();
        MachineCommandResult[] results = await Task.WhenAll(commands).WaitAsync(TimeSpan.FromSeconds(1));

        Assert.All(results, result => Assert.True(
            result.Status is CommandStatus.Good or CommandStatus.BadInvalidState,
            $"Unexpected status {result.Status}."));
        Assert.Equal(SimulationHostState.Stopped, host.State);
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (int attempt = 0; attempt < 500 && !condition(); attempt++) await Task.Delay(10);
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
        public bool CommandIsThreadPool { get; private set; } = true;
        public bool StepIsThreadPool { get; private set; } = true;
        public double? FirstStepStartTime { get; private set; }
        public string Name => "Fake";
        public double SimulationTime { get; private set; }
        public IReadOnlyCollection<SimulationTag> Tags => [SimulationTag.Create("Value", () => value, next => value = next)];
        public IReadOnlyCollection<MachineCommand> Commands =>
        [
            new("Set", [new("value", typeof(double))]),
            new("Throw", []),
        ];
        public void Step(double deltaTimeSeconds)
        {
            if (fail) throw new InvalidOperationException("planned failure");
            StepThread = Environment.CurrentManagedThreadId;
            StepIsThreadPool = Thread.CurrentThread.IsThreadPoolThread;
            FirstStepStartTime ??= SimulationTime;
            if (CommandThread != 0 && StepThreadAfterCommand == 0) StepThreadAfterCommand = StepThread;
            Log.Add("step"); SimulationTime += deltaTimeSeconds;
        }
        public MachineCommandResult ExecuteCommand(string name, IReadOnlyDictionary<string, object?> arguments)
        {
            if (name == "Throw") throw new InvalidOperationException("planned command failure");
            CommandIsThreadPool = Thread.CurrentThread.IsThreadPoolThread;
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
