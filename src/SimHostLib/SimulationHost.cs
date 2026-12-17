using SimScriptingLib;
using IndustrialSimLib;

namespace SimHostLib;

public enum SimulationHostState { Stopped, Running, Faulted }

public sealed class SimulationHost : ICommandDispatcher, IAsyncDisposable
{
    private readonly MachineRegistry registry;
    private readonly IProtocolAdapter[] adapters;
    private readonly HashSet<string> commandProtocols;
    private readonly double stepSeconds;
    private readonly double speedFactor;
    private readonly Queue<PendingOperation> pending = new();
    private readonly object pendingGate = new();
    private readonly SemaphoreSlim lifecycle = new(1, 1);
    private CancellationTokenSource? runCancellation;
    private Task? loop;
    private IMachineModule? machine;
    private Scenario? scenario;
    private ScenarioPlayer? player;
    private AlarmBook? alarms;
    private TagSnapshot snapshot = TagSnapshot.Empty;
    private volatile SimulationHostState state;

    public SimulationHost(
        MachineRegistry registry,
        IEnumerable<IProtocolAdapter> availableAdapters,
        IEnumerable<string> enabledProtocols,
        string selectedMachine,
        double stepSeconds = 0.01,
        double speedFactor = 1.0,
        IEnumerable<string>? commandProtocols = null)
    {
        this.registry = registry;
        if (stepSeconds <= 0) throw new ArgumentOutOfRangeException(nameof(stepSeconds));
        if (speedFactor <= 0) throw new ArgumentOutOfRangeException(nameof(speedFactor));
        this.stepSeconds = stepSeconds;
        this.speedFactor = speedFactor;
        var enabled = enabledProtocols.ToHashSet(StringComparer.OrdinalIgnoreCase);
        adapters = availableAdapters.Where(adapter => enabled.Contains(adapter.Name)).ToArray();
        EnabledProtocols = adapters.Select(adapter => adapter.Name).ToArray();
        this.commandProtocols = (commandProtocols ?? []).ToHashSet(StringComparer.OrdinalIgnoreCase);
        SelectedMachine = registry.CanonicalName(selectedMachine);
    }

    public IReadOnlyList<MachineCommand> Commands { get; private set; } = [];
    public IReadOnlyList<string> AvailableMachines => registry.AvailableMachines;
    public string SelectedMachine { get; private set; }
    public SimulationHostState State => state;
    public IReadOnlyList<string> EnabledProtocols { get; }
    public TagSnapshot Snapshot => Volatile.Read(ref snapshot);
    public string? LastError { get; private set; }
    public event EventHandler? Changed;

    /// <summary>The scenario played from t=0 of the machine. Set it while the host is stopped; the machine restarts.</summary>
    public Scenario? Scenario
    {
        get => scenario;
        set
        {
            if (State != SimulationHostState.Stopped)
                throw new InvalidOperationException("A scenario can only be chosen while the host is stopped.");
            DisposeMachine();
            scenario = value;
            Volatile.Write(ref snapshot, TagSnapshot.Empty);
            OnChanged();
        }
    }

    /// <summary>The events of the current scenario already applied, with what the machine answered.</summary>
    public IReadOnlyList<ScenarioStepResult> ScenarioLog => player?.Log ?? [];

    /// <summary>The alarms of the current machine; null before the first start or if it has none.</summary>
    public AlarmBook? Alarms => Volatile.Read(ref alarms);

    public async Task SelectAsync(string name)
    {
        await lifecycle.WaitAsync();
        try
        {
            if (State != SimulationHostState.Stopped)
                throw new InvalidOperationException("A machine can only be selected while the host is stopped.");
            DisposeMachine();
            SelectedMachine = registry.CanonicalName(name);
            Volatile.Write(ref snapshot, TagSnapshot.Empty);
            OnChanged();
        }
        finally { lifecycle.Release(); }
    }

    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        await lifecycle.WaitAsync(cancellationToken);
        try
        {
            if (State != SimulationHostState.Stopped) throw new InvalidOperationException("The simulation host is not stopped.");
            if (machine is null)
            {
                machine = registry.Create(SelectedMachine);
                player = scenario is null ? null : new ScenarioPlayer(scenario, machine);
                alarms = machine is IAlarmingMachine { Alarms.Count: > 0 } alarming ? new AlarmBook(alarming.Alarms) : null;
            }
            Commands = machine is ICommandableMachine commandable ? commandable.Commands.ToArray() : [];
            LastError = null;
            foreach (IProtocolAdapter adapter in adapters)
                if (adapter is ICommandAwareAdapter aware)
                    aware.UseDispatcher(this, commandProtocols.Contains(adapter.Name));
            foreach (IProtocolAdapter adapter in adapters)
                if (adapter is IAlarmAwareAdapter shows) shows.UseAlarms(alarms);
            foreach (IProtocolAdapter adapter in adapters) await adapter.StartAsync(machine, cancellationToken);
            Volatile.Write(ref snapshot, TagSnapshot.Capture(machine));
            lock (pendingGate) state = SimulationHostState.Running;
            runCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var token = runCancellation.Token;
            loop = Task.Factory.StartNew(() => Run(token), CancellationToken.None,
                TaskCreationOptions.LongRunning, TaskScheduler.Default);
            OnChanged();
        }
        finally { lifecycle.Release(); }
    }

    public async Task StopAsync()
    {
        Task? completion;
        await lifecycle.WaitAsync();
        try
        {
            if (State == SimulationHostState.Stopped) return;
            runCancellation?.Cancel();
            completion = loop;
        }
        finally { lifecycle.Release(); }
        if (completion is not null) await completion;
        lock (pendingGate) state = SimulationHostState.Stopped;
        OnChanged();
    }

    public async Task ReloadAsync(CancellationToken cancellationToken = default)
    {
        await StopAsync();
        DisposeMachine();
        Volatile.Write(ref snapshot, TagSnapshot.Empty);
        await StartAsync(cancellationToken);
    }

    public Task<MachineCommandResult> DispatchAsync(string commandName, IReadOnlyDictionary<string, object?> arguments,
        CancellationToken cancellationToken = default) => Enqueue(machine => machine is ICommandableMachine commandable
            ? commandable.ExecuteCommand(commandName, arguments)
            : new(CommandStatus.BadNotSupported, $"Machine '{machine.Name}' does not support commands."), cancellationToken);

    public Task<MachineCommandResult> WriteTagAsync(string tagPath, object? value,
        CancellationToken cancellationToken = default) => Enqueue(machine =>
        {
            SimulationTag? tag = machine.Tags.FirstOrDefault(candidate => candidate.Path == tagPath);
            return tag is null
                ? new(CommandStatus.BadNotSupported, $"Tag '{tagPath}' was not found.")
                : tag.TryWrite(value);
        }, cancellationToken);

    private Task<MachineCommandResult> Enqueue(
        Func<IMachineModule, MachineCommandResult> action,
        CancellationToken cancellationToken)
    {
        lock (pendingGate)
        {
            if (State != SimulationHostState.Running)
                return Task.FromResult(new MachineCommandResult(CommandStatus.BadInvalidState, "The simulation host is not running."));
            var operation = new PendingOperation(action);
            operation.Registration = cancellationToken.Register(
                () => operation.Completion.TrySetCanceled(cancellationToken));
            pending.Enqueue(operation);
            return operation.Completion.Task;
        }
    }

    private void Run(CancellationToken cancellationToken)
    {
        double periodMs = Math.Max(1, stepSeconds / speedFactor * 1000);
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(periodMs));
        try
        {
            // Synchronous waits preserve dedicated-thread affinity across timer and adapter I/O.
            Thread.CurrentThread.Name ??= "Sim simulation";
            while (timer.WaitForNextTickAsync(cancellationToken).AsTask().GetAwaiter().GetResult())
            {
                while (Dequeue() is { } operation)
                {
                    try
                    {
                        if (!operation.Completion.Task.IsCompleted)
                            operation.Completion.TrySetResult(operation.Action(machine!));
                    }
                    catch (Exception exception)
                    {
                        operation.Completion.TrySetResult(new(
                            CommandStatus.BadInvalidState,
                            $"Command operation failed: {exception.Message}"));
                    }
                    finally { operation.Dispose(); }
                }
                player?.ApplyDue(machine!.SimulationTime);
                machine!.Step(stepSeconds);
                if (machine is ScriptedMachine { Status: ScriptedMachineStatus.Faulted } scripted)
                    throw new InvalidOperationException(scripted.Error ?? "The scripted machine faulted.");
                if (machine is IAlarmingMachine alarmed) alarms?.Update(alarmed.ActiveAlarms, machine.SimulationTime);
                Volatile.Write(ref snapshot, TagSnapshot.Capture(machine));
                foreach (IProtocolAdapter adapter in adapters) adapter.PublishAsync(cancellationToken).GetAwaiter().GetResult();
                OnChanged();
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception exception)
        {
            LastError = exception.Message;
            lock (pendingGate) state = SimulationHostState.Faulted;
            OnChanged();
        }
        finally
        {
            foreach (IProtocolAdapter adapter in adapters.Reverse())
                adapter.StopAsync(CancellationToken.None).GetAwaiter().GetResult();
            PendingOperation[] abandoned;
            lock (pendingGate)
            {
                abandoned = pending.ToArray();
                pending.Clear();
                if (State != SimulationHostState.Faulted) state = SimulationHostState.Stopped;
            }
            foreach (PendingOperation operation in abandoned)
            {
                operation.Completion.TrySetResult(new(CommandStatus.BadInvalidState, "The simulation host stopped."));
                operation.Dispose();
            }
        }
    }

    private PendingOperation? Dequeue()
    {
        lock (pendingGate)
        {
            return pending.Count == 0 ? null : pending.Dequeue();
        }
    }

    private void DisposeMachine()
    {
        if (machine is IDisposable disposable) disposable.Dispose();
        machine = null;
        player = null;
        alarms = null;
    }

    private void OnChanged() => Changed?.Invoke(this, EventArgs.Empty);

    public async ValueTask DisposeAsync()
    {
        await StopAsync();
        foreach (IProtocolAdapter adapter in adapters) await adapter.DisposeAsync();
        DisposeMachine();
        runCancellation?.Dispose();
        lifecycle.Dispose();
    }

    private sealed class PendingOperation(Func<IMachineModule, MachineCommandResult> action) : IDisposable
    {
        public Func<IMachineModule, MachineCommandResult> Action { get; } = action;
        public TaskCompletionSource<MachineCommandResult> Completion { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        public CancellationTokenRegistration Registration { get; set; }
        public void Dispose() => Registration.Dispose();
    }
}
