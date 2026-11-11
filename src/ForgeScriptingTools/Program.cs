using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using ConveyorSimLib;
using ForgeHostLib;
using ForgeScriptingLib;
using IndustrialSimLib;

return args switch
{
    ["benchmark", string root, string count] when int.TryParse(count, out int segments) => Tool.Benchmark(root, segments),
    ["parity", string root] => Tool.Parity(root),
    ["golden", string root] => Tool.Golden(root),
    _ => throw new ArgumentException("Use: benchmark <ops-root> <segments> | parity <ops-root> | golden <ops-root>"),
};

internal static class Tool
{
    private const int Steps = 1500;
    private const double Dt = 0.01;
    private static readonly FieldInfo SimStateField = typeof(ConveyorMachine)
        .GetField("simState", BindingFlags.Instance | BindingFlags.NonPublic)!;
    private static readonly string[] GoldenTags =
    [
        "Supply.LineLineVoltage",
        "Supply.Frequency",
        "Packages.Count",
        "Segments.Segment0.Vfd.OutputFrequency",
        "Segments.Segment0.Vfd.BusVoltage",
        "Segments.Segment0.Vfd.BrakingPowerW",
        "Segments.Segment0.Motor.SpeedRpm",
        "Segments.Segment0.Motor.PhaseCurrent",
    ];

    public static int Benchmark(string root, int segmentCount)
    {
        using (var warm = Scripted(root, segmentCount, 10, 0))
            for (int index = 0; index < 300; index++) warm.Step(Dt);
        GC.Collect(2, GCCollectionMode.Forced, true, true);

        var loadTimer = Stopwatch.StartNew();
        using var machine = Scripted(root, segmentCount, 10, 0);
        loadTimer.Stop();
        long bytesBefore = GC.GetAllocatedBytesForCurrentThread();
        int[] collectionsBefore = [GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2)];
        (double mean, double p95, double max) scripted = Time(Steps, () => machine.Step(Dt));
        long allocated = GC.GetAllocatedBytesForCurrentThread() - bytesBefore;
        int[] collections =
        [
            GC.CollectionCount(0) - collectionsBefore[0],
            GC.CollectionCount(1) - collectionsBefore[1],
            GC.CollectionCount(2) - collectionsBefore[2],
        ];

        var csharpWarm = new ConveyorMachine(CSharpOptions(segmentCount, 10, 0));
        for (int index = 0; index < 300; index++) csharpWarm.Step(Dt);
        var csharp = new ConveyorMachine(CSharpOptions(segmentCount, 10, 0));
        (double mean, double p95, double max) native = Time(Steps, () => csharp.Step(Dt));

        Console.WriteLine($"RUNTIME framework={System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription} os={System.Runtime.InteropServices.RuntimeInformation.OSDescription} arch={System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture} cpu={Environment.GetEnvironmentVariable("PROCESSOR_IDENTIFIER")} tiered={Environment.GetEnvironmentVariable("DOTNET_TieredCompilation") ?? "default"}");
        Console.WriteLine($"BENCH machine=FinalReadableMatSharpConveyor segments={segmentCount} dt={Dt} steps={Steps} loadMs={loadTimer.Elapsed.TotalMilliseconds:F6} meanMs={scripted.mean:F6} p95Ms={scripted.p95:F6} maxMs={scripted.max:F6} bytesPerTick={(double)allocated / Steps:F1} gc={string.Join('/', collections)}");
        Console.WriteLine($"BENCH machine=CSharpConveyor segments={segmentCount} dt={Dt} steps={Steps} meanMs={native.mean:F6} p95Ms={native.p95:F6} maxMs={native.max:F6}");
        return 0;
    }

    public static int Parity(string root)
    {
        var differences = new Dictionary<string, Difference>(StringComparer.Ordinal);
        int failures = 0;
        foreach (int segments in new[] { 1, 5 })
        foreach ((string name, double decel, double resistor, bool stop) in Scenarios())
        {
            var expected = new ConveyorMachine(CSharpOptions(segments, decel, resistor));
            using var actual = Scripted(root, segments, decel, resistor);
            int tick = 0;
            for (; tick < Steps; tick++)
            {
                expected.Step(Dt); actual.Step(Dt);
                failures += Compare(Snapshot(expected), Snapshot(actual), differences, tick + 1, $"{segments}/{name}");
            }
            if (stop)
            {
                expected.SetTargetFrequency(0);
                actual.ExecuteCommand("Stop", new Dictionary<string, object?>());
                for (int index = 0; index < 300; index++, tick++)
                {
                    expected.Step(Dt); actual.Step(Dt);
                    failures += Compare(Snapshot(expected), Snapshot(actual), differences, tick + 1, $"{segments}/{name}");
                }
            }
            Console.WriteLine($"PARITY scenario={name} segments={segments} status={(actual.Status == ScriptedMachineStatus.Running ? "ok" : actual.Error)}");
        }

        foreach ((string path, Difference difference) in differences.OrderBy(item => item.Key))
            Console.WriteLine($"DIFF path={path} maxAbs={difference.MaximumAbsolute:R} maxRel={difference.MaximumRelative:R} tick={difference.Tick} expected={difference.Expected:R} actual={difference.Actual:R} scenario={difference.Scenario}");
        Difference worst = differences.Values.OrderByDescending(item => item.MaximumRelative).First();
        Console.WriteLine($"PARITY_TOTAL failures={failures} maxAbs={differences.Values.Max(item => item.MaximumAbsolute):R} maxRel={worst.MaximumRelative:R} path={differences.Single(item => ReferenceEquals(item.Value, worst)).Key}");
        return failures == 0 ? 0 : 1;
    }

    public static int Golden(string root)
    {
        string folder = Path.Combine(Path.GetFullPath(root), "tests", "golden");
        Directory.CreateDirectory(folder);
        foreach ((string name, double decel, double resistor, bool stop) in Scenarios())
        {
            var machine = new ConveyorMachine(CSharpOptions(5, decel, resistor));
            var lines = new List<string>
            {
                $"#segments=5,decel={decel.ToString("R", CultureInfo.InvariantCulture)},resistor={resistor.ToString("R", CultureInfo.InvariantCulture)},stopTick={(stop ? "1501" : "none")}",
                "tick," + string.Join(',', GoldenTags),
            };
            int finalTick = stop ? 1800 : 1500;
            for (int tick = 1; tick <= finalTick; tick++)
            {
                if (tick == 1501) machine.SetTargetFrequency(0);
                machine.Step(Dt);
                if (tick % 50 != 0) continue;
                Dictionary<string, object?> snapshot = Snapshot(machine);
                lines.Add(tick.ToString(CultureInfo.InvariantCulture) + "," + string.Join(',', GoldenTags.Select(tag =>
                    Convert.ToDouble(snapshot[tag], CultureInfo.InvariantCulture).ToString("R", CultureInfo.InvariantCulture))));
            }
            string path = Path.Combine(folder, name + ".csv");
            File.WriteAllLines(path, lines);
            Console.WriteLine($"GOLDEN path={path} rows={lines.Count - 2} bytes={new FileInfo(path).Length}");
        }
        return 0;
    }

    private static (string Name, double Decel, double Resistor, bool Stop)[] Scenarios() =>
    [
        ("default", 10, 0, false),
        ("braked-stop", 300, 40, true),
        ("unbraked-stop", 300, 0, true),
    ];

    private static ScriptedMachine Scripted(string root, int segments, double decel, double resistor) =>
        new(root, "conveyor", ScriptOptions(segments, decel, resistor));

    private static IReadOnlyDictionary<string, object?> ScriptOptions(int segmentCount, double decel, double resistor) =>
        new Dictionary<string, object?>
        {
            ["segmentCount"] = segmentCount,
            ["lengthMeters"] = 50.0,
            ["targetFrequencyHz"] = 30.0,
            ["packageSpawnPeriodSeconds"] = 1.0,
            ["packageMassKg"] = 5.0,
            ["pulleyRadiusMeters"] = 0.15,
            ["gearRatio"] = 12.0,
            ["mechanicalEfficiency"] = 0.9,
            ["rollingCoefficient"] = 0.03,
            ["vfdDecelHzPerSecond"] = decel,
            ["vfdBrakingResistorOhms"] = resistor,
        };

    private static ConveyorOptions CSharpOptions(int segmentCount, double decel, double resistor) => new()
    {
        SegmentCount = segmentCount,
        LengthMeters = 50,
        VfdDecelHzPerSecond = decel,
        VfdBrakingResistorOhms = resistor,
    };

    private static Dictionary<string, object?> Snapshot(ConveyorMachine machine)
    {
        var result = machine.Tags.ToDictionary(tag => tag.Path, tag => tag.Value, StringComparer.Ordinal);
        SimState sim = (SimState)SimStateField.GetValue(machine)!;
        result["Machine.Running"] = sim.Running;
        result["Machine.ActiveTrip"] = sim.ActiveTrip == FaultCode.None ? "" : sim.ActiveTrip.Code;
        return result;
    }

    private static Dictionary<string, object?> Snapshot(ScriptedMachine machine) => machine.Tags
        .Where(tag => !tag.Path.EndsWith(".Vfd.TargetFrequency", StringComparison.Ordinal))
        .ToDictionary(tag => tag.Path, tag => tag.Value, StringComparer.Ordinal);

    private static int Compare(
        IReadOnlyDictionary<string, object?> expected,
        IReadOnlyDictionary<string, object?> actual,
        Dictionary<string, Difference> differences,
        int tick,
        string scenario)
    {
        int failures = 0;
        if (!expected.Keys.Order().SequenceEqual(actual.Keys.Order())) return 1;
        foreach ((string path, object? expectedValue) in expected)
        {
            object? actualValue = actual[path];
            if (expectedValue is Array expectedArray && actualValue is Array actualArray)
            {
                if (expectedArray.Length != actualArray.Length) { failures++; continue; }
                for (int index = 0; index < expectedArray.Length; index++)
                    failures += CompareNumber($"{path}[{index}]", Convert.ToDouble(expectedArray.GetValue(index)), Convert.ToDouble(actualArray.GetValue(index)), differences, tick, scenario);
            }
            else if (expectedValue is bool or string)
            {
                if (!Equals(expectedValue, actualValue)) failures++;
            }
            else failures += CompareNumber(path, Convert.ToDouble(expectedValue), Convert.ToDouble(actualValue), differences, tick, scenario);
        }
        return failures;
    }

    private static int CompareNumber(string path, double expected, double actual, Dictionary<string, Difference> differences, int tick, string scenario)
    {
        double absolute = Math.Abs(actual - expected);
        double relative = absolute / Math.Max(Math.Abs(expected), 1e-12);
        if (!differences.TryGetValue(path, out Difference? difference)) differences[path] = difference = new();
        if (absolute > difference.MaximumAbsolute)
        {
            difference.MaximumAbsolute = absolute; difference.Tick = tick;
            difference.Expected = expected; difference.Actual = actual; difference.Scenario = scenario;
        }
        difference.MaximumRelative = Math.Max(difference.MaximumRelative, relative);
        return double.IsFinite(actual) && (absolute <= 1e-12 || relative <= 1e-6) ? 0 : 1;
    }

    private static (double Mean, double P95, double Max) Time(int count, Action action)
    {
        var samples = new double[count];
        for (int index = 0; index < count; index++)
        {
            long start = Stopwatch.GetTimestamp();
            action();
            samples[index] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        }
        Array.Sort(samples);
        return (samples.Average(), samples[(int)Math.Ceiling(0.95 * count) - 1], samples[^1]);
    }

    private sealed class Difference
    {
        public double MaximumAbsolute;
        public double MaximumRelative;
        public int Tick;
        public double Expected;
        public double Actual;
        public string Scenario = "";
    }
}
