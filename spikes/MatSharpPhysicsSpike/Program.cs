using System.Diagnostics;
using System.Reflection;
using ConveyorSimLib;
using IndustrialSimLib;
using MatSharpLib;
using MatSharpLib.Parsing;
using MatSharpLib.Runtime;

if (args is ["self-test"]) { Spike.SelfTest(); return; }
if (args is ["benchmark", string root, string count] && int.TryParse(count, out int segments)) { Spike.Benchmark(root, segments); return; }
if (args is ["parity", string parityRoot]) { Environment.ExitCode = Spike.Parity(parityRoot); return; }
throw new ArgumentException("Use: self-test | benchmark <ops-root> <segments> | parity <ops-root>");

record ScriptSource(string Path, string Text);

static class ScriptLoader
{
    public static List<MatSharpLib.Parsing.Program> ValidateUniqueFunctions(IEnumerable<ScriptSource> sources)
    {
        var programs = new List<MatSharpLib.Parsing.Program>(); var owners = new Dictionary<string, (string Path, int Line)>(StringComparer.Ordinal);
        foreach (var source in sources)
        {
            MatSharpLib.Parsing.Program program = Parser.Parse(source.Text, source.Path); programs.Add(program);
            foreach (var function in program.Body.OfType<FuncDef>())
            {
                if (owners.TryGetValue(function.Name, out var first))
                    throw new InvalidOperationException($"Function '{function.Name}' at {source.Path}:{function.Line} duplicates {first.Path}:{first.Line}.");
                owners.Add(function.Name, (source.Path, function.Line));
            }
        }
        return programs;
    }

    public static MatEngine Load(string root)
    {
        string[] relative = ["components/supply/supply.m", "components/motor/motor.m", "components/vfd/vfd.m", "machines/conveyor/machine.m"];
        var sources = relative.Select(path => { string full = Path.GetFullPath(Path.Combine(root, path)); return new ScriptSource(full, File.ReadAllText(full)); }).ToArray();
        List<MatSharpLib.Parsing.Program> programs = ValidateUniqueFunctions(sources);
        var engine = new MatEngine(TextWriter.Null, TextWriter.Null);
        foreach (MatSharpLib.Parsing.Program program in programs) engine.Interp.Run(program);
        return engine;
    }
}

sealed class MatConveyor
{
    readonly MatEngine engine; readonly MFunc step; readonly MFunc setTarget; readonly MValue[] stepArgs; MStruct state;
    public double LoadMilliseconds { get; }

    public MatConveyor(string root, int segments, double decel = 10, double resistor = 0)
    {
        var timer = Stopwatch.StartNew(); engine = ScriptLoader.Load(root);
        _ = Factory("supply_component", 1); _ = Factory("motor_component", 1); _ = Factory("vfd_component", 2);
        MStruct machine = Factory("conveyor_component", 6); step = (MFunc)machine.Get("step");
        setTarget = new MFunc("conveyor_set_target");
        state = (MStruct)engine.Interp.CallNamed("conveyor_init", [Mat.Scalar(segments), Mat.Scalar(decel), Mat.Scalar(resistor)], 1)[0];
        stepArgs = [state, Mat.Scalar(0.01)]; timer.Stop(); LoadMilliseconds = timer.Elapsed.TotalMilliseconds;
    }

    MStruct Factory(string name, int phases)
    {
        var component = (MStruct)engine.Interp.CallNamed(name, [], 1)[0];
        if (((MCell)component.Get("phases")).Numel != phases) throw new InvalidOperationException($"{name} phase count changed.");
        return component;
    }

    public void Step() { stepArgs[0] = state; state = (MStruct)engine.Interp.Call(step, stepArgs, 1)[0]; }
    public void SetTarget(double value) => state = (MStruct)engine.Interp.Call(setTarget, [state, Mat.Scalar(value)], 1)[0];

    public Dictionary<string, object> Snapshot()
    {
        Mat supply = Field("supply"), packages = Field("packages"), vfd = Field("vfd"), motor = Field("motor");
        var sim = (MStruct)state.Get("sim"); int n = vfd.Rows;
        var tags = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["Supply.LineLineVoltage"] = supply.Re[2], ["Supply.Frequency"] = supply.Re[3], ["Packages.Count"] = packages.Rows,
            ["Packages.Positions"] = Column(packages, 0), ["Packages.Masses"] = Column(packages, 1),
            ["Machine.Running"] = Scalar(sim, "running") != 0, ["Machine.ActiveTrip"] = ((Mat)sim.Get("activeTrip")).AsString(),
        };
        for (int i = 0; i < n; i++)
        {
            string root = $"Segments.Segment{i}";
            tags[$"{root}.Vfd.OutputFrequency"] = At(vfd, i, 12); tags[$"{root}.Vfd.OutputVoltage"] = At(vfd, i, 13);
            tags[$"{root}.Vfd.BusVoltage"] = At(vfd, i, 1); tags[$"{root}.Vfd.BusVoltageNominal"] = At(vfd, i, 2);
            tags[$"{root}.Vfd.BrakeChopperActive"] = At(vfd, i, 6) != 0; tags[$"{root}.Vfd.BrakingPowerW"] = At(vfd, i, 7);
            tags[$"{root}.Vfd.FaultRelay"] = At(vfd, i, 8) != 0; tags[$"{root}.Vfd.RunningRelay"] = At(vfd, i, 9) != 0;
            tags[$"{root}.Vfd.AnalogOutFrequency"] = At(vfd, i, 10); tags[$"{root}.Vfd.HeatsinkTemp"] = At(vfd, i, 11);
            tags[$"{root}.Motor.SpeedRpm"] = At(motor, i, 0); tags[$"{root}.Motor.PhaseCurrent"] = At(motor, i, 4);
        }
        return tags;
    }

    Mat Field(string name) => (Mat)state.Get(name);
    static double Scalar(MStruct value, string name) => ((Mat)value.Get(name)).S;
    static double At(Mat value, int row, int column) => value.Re[column * value.Rows + row];
    static double[] Column(Mat value, int column) => value.Rows == 0 ? [] : value.Re.Skip(column * value.Rows).Take(value.Rows).ToArray();
}

sealed class ParityReport(string label)
{
    sealed class Difference { public double Abs, Rel; public int Tick; public double Expected, Actual; }
    readonly Dictionary<string, Difference> differences = new(StringComparer.Ordinal); readonly List<string> failures = [];
    public int FailureCount { get; private set; }

    public void Observe(int tick, Dictionary<string, object> expected, Dictionary<string, object> actual)
    {
        if (!expected.Keys.Order().SequenceEqual(actual.Keys.Order())) Fail($"tag sets differ at tick {tick}");
        foreach ((string path, object value) in expected)
        {
            if (!actual.TryGetValue(path, out object? observed)) { Fail($"{path} missing at tick {tick}"); continue; }
            if (value is Array ea && observed is Array aa)
            {
                if (ea.Length != aa.Length) { Fail($"{path} length {ea.Length} vs {aa.Length} at tick {tick}"); continue; }
                for (int i = 0; i < ea.Length; i++) Number($"{path}[{i}]", tick, Convert.ToDouble(ea.GetValue(i)), Convert.ToDouble(aa.GetValue(i)));
            }
            else if (value is bool || value is string) { if (!Equals(value, observed)) Fail($"{path}: {value} vs {observed} at tick {tick}"); }
            else Number(path, tick, Convert.ToDouble(value), Convert.ToDouble(observed));
        }
    }

    void Number(string path, int tick, double expected, double actual)
    {
        double abs = Math.Abs(actual - expected), rel = abs / Math.Max(Math.Abs(expected), 1e-12);
        if (!differences.TryGetValue(path, out Difference? d)) differences[path] = d = new();
        if (abs > d.Abs) { d.Abs = abs; d.Tick = tick; d.Expected = expected; d.Actual = actual; }
        d.Rel = Math.Max(d.Rel, rel);
        if (!double.IsFinite(actual) || (abs > 1e-12 && rel > 1e-6)) Fail($"{path}: {expected:R} vs {actual:R} at tick {tick}");
    }

    void Fail(string message) { FailureCount++; if (failures.Count < 20) failures.Add(message); }
    public void Print()
    {
        Console.WriteLine($"PARITY {label} failures={FailureCount}");
        foreach (string failure in failures) Console.WriteLine($"FAIL {failure}");
        foreach ((string path, Difference d) in differences.OrderBy(pair => pair.Key))
            Console.WriteLine($"DIFF {path} maxAbs={d.Abs:R} maxRel={d.Rel:R} tick={d.Tick} expected={d.Expected:R} actual={d.Actual:R}");
    }
}

static class Spike
{
    static readonly FieldInfo SimStateField = typeof(ConveyorMachine).GetField("simState", BindingFlags.Instance | BindingFlags.NonPublic)!;
    const int Steps = 1500; const double Dt = 0.01;

    public static void SelfTest()
    {
        var sources = new[] { new ScriptSource("first.m", "function value = duplicate(), value = 1; end"), new ScriptSource("second.m", "function value = duplicate(), value = 2; end") };
        try { ScriptLoader.ValidateUniqueFunctions(sources); throw new Exception("Expected duplicate-function validation to fail."); }
        catch (InvalidOperationException ex) when (ex.Message.Contains("duplicate") && ex.Message.Contains("first.m") && ex.Message.Contains("second.m"))
        { Console.WriteLine("PASS duplicate function collision reports both files and lines."); }
    }

    public static void Benchmark(string root, int segments)
    {
        var warm = new MatConveyor(root, segments); for (int i = 0; i < 300; i++) warm.Step();
        GC.Collect(2, GCCollectionMode.Forced, true, true); var script = new MatConveyor(root, segments);
        long bytes = GC.GetAllocatedBytesForCurrentThread(); int[] gc = [GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2)];
        (double mean, double p95, double max) scriptStats = Time(Steps, script.Step);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - bytes; int[] collections = [GC.CollectionCount(0) - gc[0], GC.CollectionCount(1) - gc[1], GC.CollectionCount(2) - gc[2]];
        var options = Options(segments, 10, 0); var csharpWarm = new ConveyorMachine(options); for (int i = 0; i < 300; i++) csharpWarm.Step(Dt);
        var csharp = new ConveyorMachine(options); var csharpStats = Time(Steps, () => csharp.Step(Dt));
        Console.WriteLine($"RUNTIME framework={System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription} os={System.Runtime.InteropServices.RuntimeInformation.OSDescription} arch={System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture} cpu={Environment.GetEnvironmentVariable("PROCESSOR_IDENTIFIER")}");
        Console.WriteLine($"BENCH machine=MatSharpConveyor segments={segments} dt={Dt} steps={Steps} loadMs={script.LoadMilliseconds:F6} meanMs={scriptStats.mean:F6} p95Ms={scriptStats.p95:F6} maxMs={scriptStats.max:F6} bytesPerTick={(double)allocated / Steps:F1} gc={string.Join('/', collections)}");
        Console.WriteLine($"BENCH machine=CSharpConveyor segments={segments} dt={Dt} steps={Steps} meanMs={csharpStats.mean:F6} p95Ms={csharpStats.p95:F6} maxMs={csharpStats.max:F6}");
    }

    public static int Parity(string root)
    {
        int failures = 0;
        foreach (int segments in new[] { 1, 5 })
        foreach ((string name, double decel, double resistor, bool stop, string expectedTrip) in new[] { ("default", 10d, 0d, false, ""), ("braked-stop", 300d, 40d, true, ""), ("unbraked-stop", 300d, 0d, true, "OverVoltage") })
        {
            var expected = new ConveyorMachine(Options(segments, decel, resistor)); var actual = new MatConveyor(root, segments, decel, resistor); var report = new ParityReport($"segments={segments} scenario={name}"); int tick = 0; bool chopper = false;
            for (; tick < Steps; tick++) { expected.Step(Dt); actual.Step(); report.Observe(tick + 1, Snapshot(expected), actual.Snapshot()); }
            if (stop)
            {
                expected.SetTargetFrequency(0); actual.SetTarget(0);
                for (int i = 0; i < 300; i++, tick++) { expected.Step(Dt); actual.Step(); var snapshot = actual.Snapshot(); chopper |= (bool)snapshot["Segments.Segment0.Vfd.BrakeChopperActive"]; report.Observe(tick + 1, Snapshot(expected), snapshot); }
            }
            string trip = (string)actual.Snapshot()["Machine.ActiveTrip"];
            if (trip != expectedTrip || (stop && chopper != (resistor > 0))) Console.WriteLine($"FAIL scenario outcome trip={trip} expected={expectedTrip} chopper={chopper}");
            report.Print(); failures += report.FailureCount + (trip == expectedTrip && (!stop || chopper == (resistor > 0)) ? 0 : 1);
        }
        Console.WriteLine($"PARITY_TOTAL failures={failures}"); return failures == 0 ? 0 : 1;
    }

    static ConveyorOptions Options(int segments, double decel, double resistor) => new() { SegmentCount = segments, LengthMeters = 50, VfdDecelHzPerSecond = decel, VfdBrakingResistorOhms = resistor };
    static Dictionary<string, object> Snapshot(ConveyorMachine machine)
    {
        var result = machine.Tags.ToDictionary(tag => tag.Path, tag => tag.Value!); var sim = (SimState)SimStateField.GetValue(machine)!;
        result["Machine.Running"] = sim.Running; result["Machine.ActiveTrip"] = sim.ActiveTrip == FaultCode.None ? "" : sim.ActiveTrip.Code; return result;
    }
    static (double mean, double p95, double max) Time(int count, Action action)
    {
        var samples = new double[count];
        for (int i = 0; i < count; i++) { long start = Stopwatch.GetTimestamp(); action(); samples[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds; }
        Array.Sort(samples); return (samples.Average(), samples[(int)Math.Ceiling(0.95 * count) - 1], samples[^1]);
    }
}
