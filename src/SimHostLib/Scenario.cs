using System.Text.Json;
using IndustrialSimLib;

namespace SimHostLib;

/// <summary>A command of the machine at a simulation time, in seconds.</summary>
public sealed record ScenarioEvent(double At, string Command, IReadOnlyDictionary<string, double> Arguments)
{
    public override string ToString() =>
        $"{Command}({string.Join(", ", Arguments.Select(a => FormattableString.Invariant($"{a.Key}={a.Value:0.##}")))})";
}

/// <summary>
/// A repeatable lesson: commands and faults at fixed simulation times. The file is JSON with <c>name</c>,
/// <c>description</c>, <c>machine</c> and <c>events</c>, and optionally <c>random</c> to draw faults from a seed.
/// </summary>
public sealed record Scenario(string Name, string Description, string Machine, IReadOnlyList<ScenarioEvent> Events)
{
    private sealed record EventFile(double At, string? Command, Dictionary<string, double>? Arguments);
    private sealed record RandomFile(int Seed, double DurationSeconds, double MeanSecondsBetween, double FaultSeconds,
        List<EventFile>? Faults);
    private sealed record ScenarioFile(string? Name, string? Description, string? Machine, List<EventFile>? Events,
        RandomFile? Random);

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow,
    };

    public static Scenario Load(string path) => Parse(File.ReadAllText(path), Path.GetFileNameWithoutExtension(path));

    public static Scenario Parse(string json, string fallbackName = "scenario")
    {
        ScenarioFile file = JsonSerializer.Deserialize<ScenarioFile>(json, Json)
            ?? throw new InvalidOperationException("The scenario file is empty.");
        var events = (file.Events ?? []).Select(Read).ToList();
        if (file.Random is { } random) events.AddRange(Draw(random));
        if (events.Count == 0) throw new InvalidOperationException("The scenario has no events.");
        // OrderBy is stable: events at the same time keep the order of the file.
        return new(file.Name ?? fallbackName, file.Description ?? "", file.Machine ?? "Conveyor",
            events.OrderBy(e => e.At).ToArray());
    }

    private static ScenarioEvent Read(EventFile e)
    {
        if (string.IsNullOrWhiteSpace(e.Command)) throw new InvalidOperationException("A scenario event has no command.");
        if (!double.IsFinite(e.At) || e.At < 0) throw new InvalidOperationException($"'{e.Command}': 'at' must be 0 or more.");
        return new(e.At, e.Command, e.Arguments ?? []);
    }

    /// <summary>Faults at random moments, always the same for a seed. Each one is removed after
    /// <c>faultSeconds</c> and followed by a reset, as an operator would do.</summary>
    private static IEnumerable<ScenarioEvent> Draw(RandomFile random)
    {
        if (random.Faults is not { Count: > 0 } || random.DurationSeconds is <= 0 or > 86_400
            || random.MeanSecondsBetween < 1 || random.FaultSeconds <= 0)
            throw new InvalidOperationException("'random' needs faults, durationSeconds up to 86400, "
                + "meanSecondsBetween of at least 1 and a positive faultSeconds.");
        var generator = new Random(random.Seed);
        ScenarioEvent[] faults = random.Faults.Select(Read).ToArray();
        double time = 0;
        while (true)
        {
            time += Math.Round(random.MeanSecondsBetween * (0.5 + generator.NextDouble()), 1);
            double end = time + random.FaultSeconds;
            if (end + 1 > random.DurationSeconds) yield break;
            yield return faults[generator.Next(faults.Length)] with { At = time };
            yield return new(end, "ClearFaults", new Dictionary<string, double>());
            yield return new(end + 1, "ResetFault", new Dictionary<string, double>());
            time = end + 1;
        }
    }
}

public sealed record ScenarioStepResult(ScenarioEvent Event, MachineCommandResult Result);

/// <summary>Sends each event to the machine when its time comes. Call it from the thread that steps the machine,
/// before the step.</summary>
public sealed class ScenarioPlayer
{
    private const double Tolerance = 1e-9; // simulation time is a sum of steps
    private readonly IReadOnlyList<ScenarioEvent> events;
    private readonly ICommandableMachine machine;
    private ScenarioStepResult[] log = [];

    public ScenarioPlayer(Scenario scenario, IMachineModule machine)
    {
        ArgumentNullException.ThrowIfNull(scenario);
        if (!scenario.Machine.Equals(machine.Name, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Scenario '{scenario.Name}' is for {scenario.Machine}, not {machine.Name}.");
        this.machine = machine as ICommandableMachine
            ?? throw new InvalidOperationException($"Machine '{machine.Name}' does not support commands.");
        events = scenario.Events;

        // A mistake in the file is reported before the run, not half way through a lesson.
        foreach (ScenarioEvent e in events)
        {
            MachineCommand command = this.machine.Commands.FirstOrDefault(c => c.Name == e.Command)
                ?? throw new InvalidOperationException($"Scenario '{scenario.Name}': unknown command '{e.Command}'.");
            MachineCommandResult check = MachineCommandValidator.Validate(command, Arguments(e));
            if (!check.IsGood)
                throw new InvalidOperationException($"Scenario '{scenario.Name}', {e} at {e.At} s: {check.Message}");
        }
    }

    /// <summary>Replaced, never changed: safe to read from another thread.</summary>
    public IReadOnlyList<ScenarioStepResult> Log => Volatile.Read(ref log);

    public bool Finished => Log.Count == events.Count;

    public void ApplyDue(double simulationTime)
    {
        while (log.Length < events.Count && events[log.Length].At <= simulationTime + Tolerance)
        {
            ScenarioEvent e = events[log.Length];
            var result = new ScenarioStepResult(e, machine.ExecuteCommand(e.Command, Arguments(e)));
            Volatile.Write(ref log, [.. log, result]);
        }
    }

    private static Dictionary<string, object?> Arguments(ScenarioEvent e) =>
        e.Arguments.ToDictionary(a => a.Key, a => (object?)a.Value, StringComparer.Ordinal);
}
