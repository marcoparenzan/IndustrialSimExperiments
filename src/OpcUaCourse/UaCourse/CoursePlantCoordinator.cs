using System.Collections.Concurrent;
using System.Diagnostics;
using ForgeHostLib;
using ForgeScriptingLib;
using IndustrialSimLib;
using Opc.Ua;
using UaCourse.Models;

namespace UaCourse;

public sealed record CoursePlantSnapshot(double Temperature, double Setpoint, bool Running, bool WaterRunning,
    double[] Profile, RecipeData Recipe, IReadOnlyDictionary<string, double> Water, long Tick);

/// <summary>Only the worker owns the script engines. Preconditions, mutations, zero-time commits,
/// and snapshots share the same queue; UA never calls an engine directly.</summary>
public sealed class CoursePlantCoordinator : IDisposable
{
    private readonly BlockingCollection<Operation> queue = new();
    private readonly Thread worker;
    private readonly ICommandableMachine reactor, water;
    private RecipeData recipe = new() { Name = "Standard", Revision = 1, Target = 60, Steps = [20, 40, 60] };
    private CoursePlantSnapshot snapshot = null!;
    private long tick;
    private volatile bool disposed;
    private Exception? fault;
    public string? LastError => fault?.ToString();
    public event Action? Changed;
    public CoursePlantSnapshot Snapshot
    {
        get
        {
            var s = Volatile.Read(ref snapshot);
            return s with { Profile = (double[])s.Profile.Clone(), Recipe = (RecipeData)s.Recipe.Clone(), Water = new Dictionary<string, double>(s.Water) };
        }
    }
    public CoursePlantCoordinator(string? opsRoot = null, Func<string, ICommandableMachine>? machineFactory = null)
    {
        var registry = new MachineRegistry(opsRoot ?? CourseOpsRoot.Resolve());
        reactor = machineFactory?.Invoke("Reactor") ?? (ICommandableMachine)registry.Create("Reactor");
        water = machineFactory?.Invoke("Water") ?? (ICommandableMachine)registry.Create("Water");
        Capture();
        worker = new Thread(Run) { IsBackground = true, Name = "Course reactor+water simulation" };
        worker.Start();
    }
    public StatusCode Start() => Invoke(() =>
    {
        if (Read<bool>(reactor, "Reactor1.Running")) return StatusCodes.BadInvalidState;
        return SharedLatch("Start");
    });
    public StatusCode Stop() => Invoke(() => SharedLatch("Stop"));
    public StatusCode ApplyRecipe(double target) => Invoke(() =>
        ValidTarget(target) ? Execute(reactor, "ApplyRecipe", new Dictionary<string, object?> { ["Target"] = target }) : StatusCodes.BadOutOfRange);
    public StatusCode WriteSetpoint(double value) => Invoke(() => ValidTarget(value)
        ? Write(reactor, "Reactor1.Setpoint", value) : StatusCodes.BadOutOfRange);
    public StatusCode WriteProfile(double[] values)
    {
        var copy = (double[])values.Clone();
        return Invoke(() => copy is { Length: > 0 and <= 64 } && copy.All(ValidTarget)
            ? Write(reactor, "Reactor1.Profile", copy) : StatusCodes.BadOutOfRange);
    }
    public StatusCode LoadRecipe(RecipeData value)
    {
        // Capture caller-owned arrays before enqueueing.
        if (value.Steps is null) return StatusCodes.BadOutOfRange;
        var copy = (RecipeData)value.Clone();
        return Invoke(() =>
        {
            if (!copy.IsValid()) return StatusCodes.BadOutOfRange;
            var result = Execute(reactor, "LoadRecipe", new Dictionary<string, object?>
            { ["Name"] = copy.Name, ["Revision"] = (double)copy.Revision, ["Target"] = copy.Target, ["Steps"] = copy.Steps });
            if (StatusCode.IsGood(result)) recipe = copy;
            return result;
        });
    }
    public StatusCode WriteRecipe(RecipeData value) => LoadRecipe(value);
    // Deterministic numerical oracle hook; it is queued like every other operation.
    public StatusCode Advance(double seconds) => Invoke(() =>
    {
        if (!double.IsFinite(seconds) || seconds < 0) return StatusCodes.BadOutOfRange;
        Step(seconds); return StatusCodes.Good;
    });
    private StatusCode SharedLatch(string command)
    {
        // Descriptor checks occur before either local idempotent command is queued.
        if (!reactor.Commands.Any(c => c.Name == command) || !water.Commands.Any(c => c.Name == command)) return StatusCodes.BadInvalidState;
        var old = Read<bool>(reactor, "Reactor1.Running");
        var a = Execute(reactor, command, new Dictionary<string, object?>());
        var b = StatusCode.IsGood(a) ? Execute(water, command, new Dictionary<string, object?>()) : a;
        if (StatusCode.IsGood(a) && StatusCode.IsGood(b))
        {
            Step(0);
            if (Read<bool>(reactor, "Reactor1.Running") == (command == "Start") &&
                Read<bool>(water, "Reactor1.Running") == (command == "Start")) return StatusCodes.Good;
        }
        Execute(reactor, old ? "Start" : "Stop", new Dictionary<string, object?>());
        Execute(water, old ? "Start" : "Stop", new Dictionary<string, object?>());
        Step(0);
        return StatusCodes.BadInvalidState;
    }
    private static bool ValidTarget(double value) => double.IsFinite(value) && value >= 20 && value <= 90;
    private static StatusCode Execute(ICommandableMachine machine, string command, IReadOnlyDictionary<string, object?> arguments)
        => Map(machine.ExecuteCommand(command, arguments));
    private static StatusCode Write(ICommandableMachine machine, string path, object value)
        => Map(machine.Tags.Single(t => t.Path == path).TryWrite(value));
    private static StatusCode Map(MachineCommandResult result) => result.Status switch
    {
        CommandStatus.Good => StatusCodes.Good, CommandStatus.BadOutOfRange => StatusCodes.BadOutOfRange,
        CommandStatus.BadTimeout => StatusCodes.BadTimeout, CommandStatus.BadInvalidArgument => StatusCodes.BadInvalidArgument,
        CommandStatus.BadNotSupported => StatusCodes.BadNotSupported, _ => StatusCodes.BadInvalidState
    };
    private StatusCode Invoke(Func<StatusCode> action)
    {
        if (disposed || fault is not null) return StatusCodes.BadInvalidState;
        var operation = new Operation(action);
        try { queue.Add(operation); } catch (InvalidOperationException) { return StatusCodes.BadInvalidState; }
        if (operation.Completion.Task.Wait(TimeSpan.FromSeconds(2))) return operation.Completion.Task.Result;
        // Pending timeouts cannot execute later. An already executing operation has an indeterminate outcome.
        Interlocked.CompareExchange(ref operation.State, 2, 0);
        return StatusCodes.BadTimeout;
    }
    private void Run()
    {
        var clock = Stopwatch.StartNew();
        var next = TimeSpan.FromMilliseconds(500);
        try
        {
            while (!queue.IsCompleted)
            {
                var wait = Math.Max(0, (int)(next - clock.Elapsed).TotalMilliseconds);
                if (queue.TryTake(out var operation, wait))
                {
                    if (Interlocked.CompareExchange(ref operation.State, 1, 0) != 0) continue;
                    try
                    {
                        var result = operation.Action();
                        Step(0); Capture();
                        operation.Completion.TrySetResult(result);
                        Changed?.Invoke();
                    }
                    catch
                    {
                        operation.Completion.TrySetResult(StatusCodes.BadInvalidState);
                        throw;
                    }
                }
                if (clock.Elapsed >= next)
                {
                    Step(0.5); ++tick; Capture(); Changed?.Invoke();
                    next += TimeSpan.FromMilliseconds(500);
                }
            }
        }
        catch (Exception ex) { fault = ex; }
        finally
        {
            while (queue.TryTake(out var abandoned)) abandoned.Completion.TrySetResult(StatusCodes.BadInvalidState);
            (reactor as IDisposable)?.Dispose(); (water as IDisposable)?.Dispose();
        }
    }
    private void Step(double seconds)
    {
        reactor.Step(seconds); water.Step(seconds);
        foreach (var m in new[] { reactor, water })
            if (m is ScriptedMachine { Status: ScriptedMachineStatus.Faulted } script) throw new InvalidOperationException(script.Error);
    }
    private static T Read<T>(ICommandableMachine machine, string path) => (T)machine.Tags.Single(t => t.Path == path).Value!;
    private void Capture() => Volatile.Write(ref snapshot, new CoursePlantSnapshot(
        Read<double>(reactor, "Reactor1.Temperature"), Read<double>(reactor, "Reactor1.Setpoint"),
        Read<bool>(reactor, "Reactor1.Running"), Read<bool>(water, "Reactor1.Running"),
        (double[])Read<double[]>(reactor, "Reactor1.Profile").Clone(), (RecipeData)recipe.Clone(),
        water.Tags.Where(t => t.Path.StartsWith("WaterPlant.")).ToDictionary(t => t.Path, t => (double)t.Value!), tick));
    public void Dispose()
    {
        if (disposed) return;
        disposed = true; queue.CompleteAdding();
        worker.Join(TimeSpan.FromSeconds(2));
    }
    private sealed class Operation(Func<StatusCode> action)
    {
        public Func<StatusCode> Action { get; } = action;
        public int State;
        public TaskCompletionSource<StatusCode> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}

