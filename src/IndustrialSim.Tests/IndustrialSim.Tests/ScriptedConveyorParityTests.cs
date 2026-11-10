using System.Globalization;
using System.Reflection;
using ConveyorSimLib;
using ForgeScriptingLib;
using IndustrialSimLib;

namespace IndustrialSim.Tests;

public sealed class ScriptedConveyorParityTests
{
    private const double Dt = 0.01;
    private static readonly FieldInfo SimStateField = typeof(ConveyorMachine)
        .GetField("simState", BindingFlags.Instance | BindingFlags.NonPublic)!;

    [Theory]
    [InlineData(1, "default")]
    [InlineData(5, "default")]
    [InlineData(1, "braked-stop")]
    [InlineData(5, "braked-stop")]
    [InlineData(1, "unbraked-stop")]
    [InlineData(5, "unbraked-stop")]
    public void ScriptedConveyor_MatchesCSharpForEveryPublishedTag(int segmentCount, string scenario)
    {
        bool stop = scenario != "default";
        double decel = stop ? 300 : 10;
        double resistor = scenario == "braked-stop" ? 40 : 0;
        var options = new ConveyorOptions
        {
            SegmentCount = segmentCount,
            LengthMeters = 50,
            VfdDecelHzPerSecond = decel,
            VfdBrakingResistorOhms = resistor,
        };
        var expected = new ConveyorMachine(options);
        using var actual = new ScriptedMachine(
            ConveyorScriptContractTests.OpsRoot(),
            "conveyor",
            ConveyorScriptContractTests.Options(segmentCount, decel, resistor));

        for (int tick = 1; tick <= 1500; tick++)
        {
            expected.Step(Dt);
            actual.Step(Dt);
            AssertSnapshots(expected, actual, tick, scenario);
        }

        if (!stop) return;
        expected.SetTargetFrequency(0);
        Assert.Equal(CommandStatus.Good, actual.ExecuteCommand("Stop", new Dictionary<string, object?>()).Status);
        bool chopperWasActive = false;
        for (int tick = 1501; tick <= 1800; tick++)
        {
            expected.Step(Dt);
            actual.Step(Dt);
            chopperWasActive |= Convert.ToBoolean(actual.Tags.Single(tag =>
                tag.Path == "Segments.Segment0.Vfd.BrakeChopperActive").Value, CultureInfo.InvariantCulture);
            AssertSnapshots(expected, actual, tick, scenario);
        }

        string trip = Convert.ToString(actual.Tags.Single(tag => tag.Path == "Machine.ActiveTrip").Value, CultureInfo.InvariantCulture)!;
        Assert.Equal(scenario == "unbraked-stop" ? "OverVoltage" : "", trip);
        Assert.Equal(scenario == "braked-stop", chopperWasActive);
        Assert.Equal(CommandStatus.BadOutOfRange,
            actual.ExecuteCommand("SetTargetFrequency", new Dictionary<string, object?> { ["hertz"] = 51.0 }).Status);
        Assert.Equal(CommandStatus.Good,
            actual.ExecuteCommand("ResetFault", new Dictionary<string, object?>()).Status);
        ((SimState)SimStateField.GetValue(expected)!).ResetTrip();
        expected.Step(Dt);
        actual.Step(Dt);
        AssertSnapshots(expected, actual, 1801, scenario);
    }

    [Fact]
    public void GentleStopMatchesWithoutTripOrBrakeChopper()
    {
        var options = new ConveyorOptions { SegmentCount = 1, LengthMeters = 50, VfdDecelHzPerSecond = 10 };
        var expected = new ConveyorMachine(options);
        using var actual = new ScriptedMachine(
            ConveyorScriptContractTests.OpsRoot(), "conveyor",
            ConveyorScriptContractTests.Options(1, 10, 0));
        for (int tick = 1; tick <= 1500; tick++) { expected.Step(Dt); actual.Step(Dt); }
        expected.SetTargetFrequency(0);
        Assert.Equal(CommandStatus.Good, actual.ExecuteCommand("Stop", new Dictionary<string, object?>()).Status);
        bool chopperWasActive = false;
        for (int tick = 1501; tick <= 2000; tick++)
        {
            expected.Step(Dt); actual.Step(Dt);
            chopperWasActive |= Convert.ToBoolean(actual.Tags.Single(tag =>
                tag.Path == "Segments.Segment0.Vfd.BrakeChopperActive").Value, CultureInfo.InvariantCulture);
        }
        Assert.False(chopperWasActive);
        Assert.Equal("", actual.Tags.Single(tag => tag.Path == "Machine.ActiveTrip").Value);
        double expectedSpeed = Convert.ToDouble(expected.Tags.Single(tag =>
            tag.Path == "Segments.Segment0.Motor.SpeedRpm").Value, CultureInfo.InvariantCulture);
        double actualSpeed = Convert.ToDouble(actual.Tags.Single(tag =>
            tag.Path == "Segments.Segment0.Motor.SpeedRpm").Value, CultureInfo.InvariantCulture);
        // At near-zero speed the stiff slip equation amplifies floating-point ordering differences;
        // the achieved absolute error is sub-microrpm and does not change the regeneration branch.
        Assert.InRange(Math.Abs(actualSpeed - expectedSpeed), 0, 1e-6);
    }

    [Theory]
    [InlineData("default.csv")]
    [InlineData("braked-stop.csv")]
    [InlineData("unbraked-stop.csv")]
    public void ScriptedConveyor_MatchesGoldenTraceWithoutUsingTheCSharpMachine(string fileName)
    {
        string path = Path.Combine(ConveyorScriptContractTests.OpsRoot(), "tests", "golden", fileName);
        Assert.True(File.Exists(path), $"Golden trace is missing: {path}");
        GoldenTrace trace = GoldenTrace.Read(path);
        using var machine = new ScriptedMachine(
            ConveyorScriptContractTests.OpsRoot(), "conveyor",
            ConveyorScriptContractTests.Options(trace.SegmentCount, trace.Deceleration, trace.Resistor));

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

    private static void AssertSnapshots(ConveyorMachine expected, ScriptedMachine actual, int tick, string scenario)
    {
        Assert.Equal(ScriptedMachineStatus.Running, actual.Status);
        Dictionary<string, object?> expectedTags = expected.Tags.ToDictionary(tag => tag.Path, tag => tag.Value, StringComparer.Ordinal);
        SimState sim = (SimState)SimStateField.GetValue(expected)!;
        expectedTags["Machine.Running"] = sim.Running;
        expectedTags["Machine.ActiveTrip"] = sim.ActiveTrip == FaultCode.None ? "" : sim.ActiveTrip.Code;
        Dictionary<string, object?> actualTags = actual.Tags
            .Where(tag => !tag.Path.EndsWith(".Vfd.TargetFrequency", StringComparison.Ordinal))
            .ToDictionary(tag => tag.Path, tag => tag.Value, StringComparer.Ordinal);
        Assert.Equal(expectedTags.Keys.Order(), actualTags.Keys.Order());

        foreach ((string path, object? expectedValue) in expectedTags)
        {
            object? actualValue = actualTags[path];
            if (expectedValue is Array expectedArray && actualValue is Array actualArray)
            {
                Assert.Equal(expectedArray.Length, actualArray.Length);
                for (int index = 0; index < expectedArray.Length; index++)
                    AssertNumeric($"{path}[{index}]", tick,
                        Convert.ToDouble(expectedArray.GetValue(index), CultureInfo.InvariantCulture),
                        Convert.ToDouble(actualArray.GetValue(index), CultureInfo.InvariantCulture));
            }
            else if (expectedValue is bool or string)
            {
                Assert.True(Equals(expectedValue, actualValue), $"{scenario} tick {tick} {path}: expected {expectedValue}, actual {actualValue}");
            }
            else
            {
                AssertNumeric(path, tick,
                    Convert.ToDouble(expectedValue, CultureInfo.InvariantCulture),
                    Convert.ToDouble(actualValue, CultureInfo.InvariantCulture));
            }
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
