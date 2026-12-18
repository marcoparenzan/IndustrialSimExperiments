using System.Diagnostics;
using System.Globalization;
using SimHostLib;
using SimScriptingLib;

namespace SimScriptingTools;
public static class ScriptTools
{
    public static int Run(string[] args)
    {
        try
        {
            return args switch
            {
                ["benchmark", string root, string count] when int.TryParse(count, out var segments) && segments is >= 1 and <= 32 => Benchmark(root, segments),
                ["check-golden", string root] => CheckGolden(root),
                ["export", string root, string machine, string file, .. var options] => Export(root, machine, file, options),
                ["--help"] or [] => Help(),
                _ => throw new ArgumentException("Use: benchmark <ops-root> <segments> | check-golden <ops-root> | export <ops-root> <machine> <file.csv> [--hours H] [--every SECONDS] [--scenario NAME]. C# parity/golden generation is archived in sim-csharp-oracle.")
            };
        }
        catch(Exception ex){Console.Error.WriteLine(ex.Message);return 2;}
    }
    private static int Help(){Console.WriteLine("sim scripts benchmark <ops-root> <segments> | check-golden <ops-root>\nexport writes the data of a machine as CSV: export <ops-root> <machine> <file.csv> [--hours H] [--every SECONDS] [--scenario NAME]\nBenchmark gate: mean <=2ms, p95 <=4ms (1500 ticks, dt=0.01; default runtime). Golden check never writes fixtures.");return 0;}
    private static string ResolveRoot(string root)
    {
        var full=Path.GetFullPath(root);
        if(Directory.Exists(Path.Combine(full,"machines")))return full;
        if(!Path.IsPathRooted(root)) foreach(var start in new[]{Environment.CurrentDirectory,AppContext.BaseDirectory})
            for(var dir=new DirectoryInfo(start);dir is not null;dir=dir.Parent)
            {var candidate=Path.Combine(dir.FullName,root);if(Directory.Exists(Path.Combine(candidate,"machines")))return candidate;}
        throw new DirectoryNotFoundException($"Script root '{root}' is missing; pass the complete ops directory.");
    }
    private static int Export(string root, string name, string file, string[] options)
    {
        double hours = 24, every = 60;
        string? scenarioName = null;
        for (int i = 0; i < options.Length; i += 2)
        {
            if (i + 1 >= options.Length) throw new ArgumentException($"{options[i]} needs a value.");
            switch (options[i])
            {
                case "--hours": hours = double.Parse(options[i + 1], CultureInfo.InvariantCulture); break;
                case "--every": every = double.Parse(options[i + 1], CultureInfo.InvariantCulture); break;
                case "--scenario": scenarioName = options[i + 1]; break;
                default: throw new ArgumentException($"Unknown option '{options[i]}'.");
            }
        }
        string ops = ResolveRoot(root);
        using var machine = new ScriptedMachine(ops, name.ToLowerInvariant());
        Scenario? scenario = scenarioName is null ? null : Scenario.Load(File.Exists(scenarioName)
            ? scenarioName
            : Path.Combine(ops, "scenarios", name.ToLowerInvariant(), scenarioName + ".json"));
        var buffer = new StringWriter();
        int rows = DataExport.Write(machine, buffer, hours, every, scenario);
        File.WriteAllText(file, buffer.ToString());
        Console.WriteLine($"EXPORT machine={machine.Name} rows={rows} file={Path.GetFullPath(file)}");
        return 0;
    }

    private static ScriptedMachine Machine(string root,int segments,double decel=10,double resistor=0,double? standstillHold=null)=>new(ResolveRoot(root),"conveyor",Options(segments,decel,resistor,standstillHold));
    private static Dictionary<string,object?> Options(int segments,double decel,double resistor,double? standstillHold=null){var options=BaseOptions(segments,decel,resistor);if(standstillHold is {} hold)options["standstillHoldSeconds"]=hold;return options;}
    private static Dictionary<string,object?> BaseOptions(int segments,double decel,double resistor)=>new()
    {
        ["segmentCount"]=segments,["lengthMeters"]=50.0,["targetFrequencyHz"]=30.0,["packageSpawnPeriodSeconds"]=1.0,["packageMassKg"]=5.0,
        ["pulleyRadiusMeters"]=0.15,["gearRatio"]=12.0,["mechanicalEfficiency"]=0.9,["rollingCoefficient"]=0.03,["vfdDecelHzPerSecond"]=decel,["vfdBrakingResistorOhms"]=resistor
    };
    public static int Benchmark(string root,int segments)
    {
        using(var warm=Machine(root,segments))for(int i=0;i<300;i++)warm.Step(0.01);
        GC.Collect(2,GCCollectionMode.Forced,true,true);
        var load=Stopwatch.StartNew();using var machine=Machine(root,segments);load.Stop();
        var bytes=GC.GetAllocatedBytesForCurrentThread();var gc=new[]{GC.CollectionCount(0),GC.CollectionCount(1),GC.CollectionCount(2)};var times=new double[1500];
        for(int i=0;i<times.Length;i++){var start=Stopwatch.GetTimestamp();machine.Step(0.01);times[i]=Stopwatch.GetElapsedTime(start).TotalMilliseconds;}
        var allocated=GC.GetAllocatedBytesForCurrentThread()-bytes;var counts=Enumerable.Range(0,3).Select(i=>GC.CollectionCount(i)-gc[i]).ToArray();
        if(machine.Status!=ScriptedMachineStatus.Running)throw new InvalidOperationException(machine.Error);
        Array.Sort(times);var mean=times.Average();var p95=times[(int)Math.Ceiling(times.Length*0.95)-1];var pass=mean<=2&&p95<=4;
        Console.WriteLine(FormattableString.Invariant($"BENCH segments={segments} ticks=1500 dt=0.01 loadMs={load.Elapsed.TotalMilliseconds:F3} meanMs={mean:F6} p95Ms={p95:F6} maxMs={times[^1]:F6} bytesPerTick={(double)allocated/times.Length:F0} gc={string.Join('/',counts)} gate={(pass?"PASS":"FAIL")}"));
        return pass?0:1;
    }
    public static int CheckGolden(string root)
    {
        root=ResolveRoot(root);
        var failures=0;
        foreach(var name in new[]{"default","braked-stop","unbraked-stop"})
        {
            var path=Path.Combine(root,"tests","golden",name+".csv");var lines=File.ReadAllLines(path);
            var fields=lines[0][1..].Split(',').Select(s=>s.Split('=',2)).ToDictionary(s=>s[0],s=>s[1]);var tags=lines[1].Split(',');
            var segments=int.Parse(fields["segments"],CultureInfo.InvariantCulture);var decel=double.Parse(fields["decel"],CultureInfo.InvariantCulture);var resistor=double.Parse(fields["resistor"],CultureInfo.InvariantCulture);int? stop=fields["stopTick"]=="none"?null:int.Parse(fields["stopTick"],CultureInfo.InvariantCulture);
            // The traces come from the old physics, which never switched the output off at standstill (the same option as ScriptedConveyorGoldenTests).
            using var machine=Machine(root,segments,decel,resistor,standstillHold:1e9);var tick=0;var rows=0;
            foreach(var line in lines.Skip(2))
            {
                var cells=line.Split(',');var wanted=int.Parse(cells[0],CultureInfo.InvariantCulture);
                while(tick<wanted){if(tick+1==stop)machine.ExecuteCommand("Stop",new Dictionary<string,object?>());machine.Step(0.01);tick++;}
                if(machine.Status!=ScriptedMachineStatus.Running)throw new InvalidOperationException(machine.Error);
                for(int i=1;i<tags.Length;i++)
                {
                    var expected=double.Parse(cells[i],CultureInfo.InvariantCulture);var actual=Convert.ToDouble(machine.Tags.Single(t=>t.Path==tags[i]).Value,CultureInfo.InvariantCulture);
                    var abs=Math.Abs(actual-expected);var rel=abs/Math.Max(Math.Abs(expected),1e-12);
                    if(!double.IsFinite(actual)||!(abs<=1e-12||rel<=1e-6)){failures++;Console.Error.WriteLine($"GOLDEN mismatch {name} tick={tick} tag={tags[i]} expected={expected:R} actual={actual:R}");}
                }
                rows++;
            }
            Console.WriteLine($"GOLDEN_CHECK scenario={name} rows={rows} unchangedTolerance=abs1e-12-or-rel1e-6");
        }
        Console.WriteLine($"GOLDEN_CHECK_TOTAL failures={failures}");return failures==0?0:1;
    }
}
