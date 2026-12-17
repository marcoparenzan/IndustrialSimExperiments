using System.Globalization;
using SimScriptingLib;
using IndustrialSimLib;
namespace IndustrialSim.Tests;
public sealed class ScriptedConveyorGoldenTests
{
    private const double Dt=0.01;
    [Theory]
    [InlineData("default.csv")]
    [InlineData("braked-stop.csv")]
    [InlineData("unbraked-stop.csv")]
    public void ScriptedConveyor_MatchesGoldenTraceWithoutUsingTheCSharpMachine(string fileName)
    {
        string path = Path.Combine(ConveyorScriptContractTests.OpsRoot(), "tests", "golden", fileName);
        Assert.True(File.Exists(path), $"Golden trace is missing: {path}");
        GoldenTrace trace = GoldenTrace.Read(path);
        // The traces come from the old physics, which never switched the output off at standstill.
        var options = new Dictionary<string, object?>(
            ConveyorScriptContractTests.Options(trace.SegmentCount, trace.Deceleration, trace.Resistor))
        {
            ["standstillHoldSeconds"] = 1e9,
        };
        using var machine = new ScriptedMachine(ConveyorScriptContractTests.OpsRoot(), "conveyor", options);

        int currentTick = 0;
        foreach (GoldenRow row in trace.Rows)
        {
            if (trace.StopTick is int stopTick && currentTick < stopTick && row.Tick >= stopTick)
                Assert.Equal(CommandStatus.Good, machine.ExecuteCommand("Stop", new Dictionary<string, object?>()).Status);
            while (currentTick < row.Tick)
            {
                machine.Step(Dt);
                currentTick++;
            }
            foreach ((string tag, double expected) in row.Values)
                AssertNumeric(tag, row.Tick, expected, Convert.ToDouble(machine.Tags.Single(item => item.Path == tag).Value, CultureInfo.InvariantCulture));
        }
    }

    private static void AssertNumeric(string path, int tick, double expected, double actual)
    {
        double absolute = Math.Abs(actual - expected);
        double relative = absolute / Math.Max(Math.Abs(expected), 1e-12);
        Assert.True(double.IsFinite(actual) && (absolute <= 1e-12 || relative <= 1e-6),
            $"tick {tick} {path}: expected {expected:R}, actual {actual:R}, abs {absolute:R}, rel {relative:R}");
    }

    private sealed record GoldenRow(int Tick, IReadOnlyDictionary<string, double> Values);

    private sealed record GoldenTrace(
        int SegmentCount,
        double Deceleration,
        double Resistor,
        int? StopTick,
        IReadOnlyList<GoldenRow> Rows)
    {
        public static GoldenTrace Read(string path)
        {
            string[] lines = File.ReadAllLines(path);
            string[] metadata = lines[0][1..].Split(',');
            var fields = metadata.Select(item => item.Split('=', 2)).ToDictionary(item => item[0], item => item[1]);
            string[] headers = lines[1].Split(',');
            var rows = lines.Skip(2).Select(line =>
            {
                string[] cells = line.Split(',');
                var values = new Dictionary<string, double>(StringComparer.Ordinal);
                for (int index = 1; index < headers.Length; index++)
                    values[headers[index]] = double.Parse(cells[index], CultureInfo.InvariantCulture);
                return new GoldenRow(int.Parse(cells[0], CultureInfo.InvariantCulture), values);
            }).ToArray();
            return new(
                int.Parse(fields["segments"], CultureInfo.InvariantCulture),
                double.Parse(fields["decel"], CultureInfo.InvariantCulture),
                double.Parse(fields["resistor"], CultureInfo.InvariantCulture),
                fields["stopTick"] == "none" ? null : int.Parse(fields["stopTick"], CultureInfo.InvariantCulture),
                rows);
        }
    }
}

