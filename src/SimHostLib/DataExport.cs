using System.Globalization;
using SimScriptingLib;

namespace SimHostLib;

/// <summary>Runs a machine as fast as it goes and writes what it declares to record as CSV, for data analysis.</summary>
public static class DataExport
{
    /// <param name="machine">A machine that declares a record; it is advanced by this call.</param>
    /// <param name="output">Receives a header line and one line per row.</param>
    /// <param name="plantHours">How long, in the machine's own time.</param>
    /// <param name="everySeconds">A row every this many seconds of the machine's time.</param>
    /// <param name="scenario">Events to apply while running.</param>
    /// <param name="timeScale">Seconds of the machine's time in one simulation second.</param>
    /// <returns>The number of rows.</returns>
    public static int Write(ScriptedMachine machine, TextWriter output, double plantHours, double everySeconds,
        Scenario? scenario = null, double timeScale = 60)
    {
        ArgumentNullException.ThrowIfNull(machine);
        ArgumentNullException.ThrowIfNull(output);
        if (machine.RecordColumns.Count == 0)
            throw new InvalidOperationException($"Machine '{machine.Name}' does not declare what to record.");
        if (!(plantHours > 0) || !(everySeconds > 0) || !(plantHours * 3600 / everySeconds <= 1_000_000))
            throw new InvalidOperationException("Hours and interval must be positive and give at most a million rows.");

        var tags = machine.Tags.ToDictionary(t => t.Path, StringComparer.Ordinal);
        var player = scenario is null ? null : new ScenarioPlayer(scenario, machine);
        int rows = (int)Math.Round(plantHours * 3600 / everySeconds);
        double step = everySeconds / timeScale; // the machine takes simulation seconds
        output.Write(string.Join(',', machine.RecordColumns.Select(c => c.Name)) + "\n");
        for (int row = 0; row < rows; row++)
        {
            output.Write(string.Join(',', machine.RecordColumns.Select(c => Format(tags[c.Tag].Value, c.Decimals))) + "\n");
            player?.ApplyDue(machine.SimulationTime);
            machine.Step(step);
            if (machine.Status == ScriptedMachineStatus.Faulted) throw new InvalidOperationException(machine.Error);
        }
        return rows;
    }

    private static string Format(object? value, int decimals) => value switch
    {
        bool flag => flag ? "1" : "0",
        double number => number.ToString("F" + decimals.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture),
        _ => Convert.ToString(value, CultureInfo.InvariantCulture) ?? "",
    };
}
