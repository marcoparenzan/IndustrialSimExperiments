namespace IndustrialSimLib;

/// <summary>Where an alarm stands. <see cref="Since"/> is the simulation time of the last raise or clear.</summary>
public sealed record AlarmState(MachineAlarm Alarm, bool Active, bool Acknowledged, double Since)
{
    /// <summary>Worth showing: active, or gone before anybody acknowledged it.</summary>
    public bool Open => Active || !Acknowledged;
}

public sealed record AlarmJournalEntry(double Time, string Alarm, string What);

/// <summary>
/// The one place that knows which alarms are active and acknowledged, so that the studio and every protocol agree.
/// The simulation thread updates it; any thread may read it or acknowledge.
/// </summary>
public sealed class AlarmBook
{
    private const int JournalLength = 200;
    private readonly object gate = new();
    private readonly Dictionary<string, AlarmState> states;
    private readonly Queue<AlarmJournalEntry> journal = new();
    private double now;

    public AlarmBook(IEnumerable<MachineAlarm> alarms) =>
        states = alarms.ToDictionary(a => a.Name, a => new AlarmState(a, false, true, 0), StringComparer.Ordinal);

    public void Update(IReadOnlySet<string> active, double time)
    {
        lock (gate)
        {
            now = time;
            foreach (string name in states.Keys.ToArray())
            {
                AlarmState state = states[name];
                bool isActive = active.Contains(name);
                if (isActive == state.Active) continue;
                // A new occurrence has to be acknowledged again; clearing does not acknowledge.
                states[name] = state with { Active = isActive, Acknowledged = !isActive && state.Acknowledged, Since = time };
                Write(name, isActive ? "raised" : "cleared");
            }
        }
    }

    /// <summary>False if there is no such alarm or nothing to acknowledge.</summary>
    public bool Acknowledge(string name, string by)
    {
        lock (gate)
        {
            if (!states.TryGetValue(name, out AlarmState? state) || state.Acknowledged) return false;
            states[name] = state with { Acknowledged = true };
            Write(name, $"acknowledged ({by})");
            return true;
        }
    }

    public AlarmState? Find(string name)
    {
        lock (gate) return states.GetValueOrDefault(name);
    }

    /// <summary>Open alarms, the most severe and then the latest first.</summary>
    public IReadOnlyList<AlarmState> Open()
    {
        lock (gate)
            return states.Values.Where(s => s.Open)
                .OrderByDescending(s => s.Alarm.Severity).ThenByDescending(s => s.Since).ToArray();
    }

    /// <summary>The last entries, newest first.</summary>
    public IReadOnlyList<AlarmJournalEntry> Journal()
    {
        lock (gate) return journal.Reverse().ToArray();
    }

    private void Write(string name, string what)
    {
        journal.Enqueue(new(now, name, what));
        while (journal.Count > JournalLength) journal.Dequeue();
    }
}

/// <summary>A protocol that shows the alarms of the host and forwards acknowledgements to it.</summary>
public interface IAlarmAwareAdapter
{
    void UseAlarms(AlarmBook? alarms);
}
