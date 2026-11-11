using System.Globalization;
using System.Runtime.CompilerServices;
using ForgeScriptingLib;

namespace IndustrialSim.Tests;

/// <summary>Executes the shipped .m contracts only. No legacy device oracle or snapshot generation.</summary>
internal sealed class ScriptDeviceRig : IDisposable
{
    private readonly MatSharpEngine engine = new();
    private IScriptValue sim;
    public IScriptValue Vfd { get; private set; }
    public IScriptValue Motor { get; private set; }
    public IScriptValue Supply { get; private set; }
    public IScriptValue Package { get; private set; }
    public IScriptValue Conveyor { get; }
    public IScriptValue ConveyorState { get; private set; }
    public double MaxBusVoltage { get; private set; }
    public bool ChopperWasActive { get; private set; }

    public ScriptDeviceRig(int segments = 1, double length = 10)
    {
        string ops = OpsRoot();
        engine.LoadFiles(new[] { "supply", "vfd", "motor", "package" }
            .Select(name => Path.Combine(ops, "components", name, name + ".m"))
            .Append(Path.Combine(ops, "machines", "conveyor", "machine.m")));
        Vfd = engine.Call("vfd_component", []);
        Motor = engine.Call("motor_component", []);
        Supply = engine.Call("supply_component", []);
        Package = engine.Call("package_component", []);
        sim = engine.FromClr(new Dictionary<string, object?> { ["time"] = 0.0, ["running"] = true, ["activeTrip"] = "" });
        Conveyor = engine.Call("conveyor_component", [new Dictionary<string, object?>
        {
            ["segmentCount"] = (double)segments, ["lengthMeters"] = length, ["targetFrequencyHz"] = 30.0,
            ["packageSpawnPeriodSeconds"] = 1.0, ["packageMassKg"] = 5.0,
            ["pulleyRadiusMeters"] = 0.15, ["gearRatio"] = 12.0, ["mechanicalEfficiency"] = 0.9,
            ["rollingCoefficient"] = 0.03, ["vfdDecelHzPerSecond"] = 10.0, ["vfdBrakingResistorOhms"] = 0.0,
        }]);
        ConveyorState = Conveyor.GetMember("state");
    }

    public static IScriptValue Get(IScriptValue value, string path)
    {
        foreach (string member in path.Split('.')) value = value.GetMember(member);
        return value;
    }
    public static double Number(IScriptValue value, string path) => Convert.ToDouble(Get(value, path).ToClr(), CultureInfo.InvariantCulture);
    public static bool Boolean(IScriptValue value, string path) => Convert.ToBoolean(Get(value, path).ToClr(), CultureInfo.InvariantCulture);
    public static string Text(IScriptValue value, string path) => Convert.ToString(Get(value, path).ToClr(), CultureInfo.InvariantCulture)!;
    public void Set(IScriptValue value, string path, object data)
    {
        int split = path.LastIndexOf('.');
        IScriptValue parent = split < 0 ? value : Get(value, path[..split]);
        parent.SetMember(path[(split + 1)..], engine.FromClr(data));
    }
    public void Setting(string name, object value) => Set(Vfd, "settings." + name, value);
    public void State(string name, object value) => Set(Vfd, "state." + name, value);
    public void Input(string name, object value) => Set(Vfd, "inputs." + name, value);
    public double StateNumber(string name) => Number(Vfd, "state." + name);
    public double OutputNumber(string name) => Number(Vfd, "outputs." + name);
    public bool OutputBool(string name) => Boolean(Vfd, "outputs." + name);
    public string Trip => Text(sim, "activeTrip");
    public void Control(double dt)
    {
        Set(sim, "time", Number(sim, "time") + dt);
        var result = engine.CallMany("vfd_control_phase", [Vfd, sim, dt], 3);
        Vfd = result[0];
        sim = engine.Call("conveyor_latch_trip", [result[1], result[2]]);
    }
    public void Protection(double dt)
    {
        var result = engine.CallMany("vfd_protection_phase", [Vfd, sim, dt], 2);
        Vfd = result[0];
        sim = engine.Call("conveyor_latch_trip", [sim, result[1]]);
        MaxBusVoltage = Math.Max(MaxBusVoltage, StateNumber("busVoltageV"));
        ChopperWasActive |= Boolean(Vfd, "state.brakeChopperActive");
    }
    public void Tick(int count = 1, double dt = 0.01)
    {
        for (int i = 0; i < count; i++) { Control(dt); Protection(dt); }
    }
    public void MotorStep(double dt) => Motor = engine.Call("motor_step_phase", [Motor, dt]);
    public void SupplyStep(double dt) => Supply = engine.Call("supply_step_phase", [Supply, dt]);
    public void PackageStep(double dt) => Package = engine.Call("package_move_phase", [Package, dt]);
    public void ConveyorStep(double dt) => ConveyorState = engine.Call(Conveyor.GetMember("step"), [ConveyorState, dt]);
    public IScriptValue SegmentVfd(int index = 0) => ConveyorState.GetMember("segments").Elements[index].GetMember("vfd");
    public IScriptValue SegmentMotor(int index = 0) => ConveyorState.GetMember("segments").Elements[index].GetMember("motor");
    public IScriptValue TagValue(IScriptValue tag)
    {
        // Sources in this contract are paths, including MATLAB one-based segment cell indices.
        string source = Text(tag, "source");
        IScriptValue value = ConveyorState;
        foreach (string part in source.Split('.').Skip(1))
        {
            int brace = part.IndexOf('{');
            value = brace < 0 ? value.GetMember(part) : value.GetMember(part[..brace]).Elements[int.Parse(part[(brace + 1)..^1], CultureInfo.InvariantCulture) - 1];
        }
        return value;
    }
    public double ConveyorTag(string path) => Convert.ToDouble(TagValue(Conveyor.GetMember("tags").Elements.Single(tag => Text(tag, "path") == path)).ToClr(), CultureInfo.InvariantCulture);

    public void RunCoupled(double seconds, double dt = 0.001)
    {
        for (int i = 0; i < (int)(seconds / dt); i++)
        {
            // Same phase/feedback order as conveyor_step: previous current sets static bus load,
            // new motor current and signed shaft power feed this tick's DC-link protection.
            Control(dt);
            Set(Motor, "inputs.driveFrequencyHz", OutputNumber("outputFrequencyHz"));
            Set(Motor, "inputs.driveVoltageLL", OutputNumber("outputVoltageLL"));
            MotorStep(dt);
            Input("motorCurrentFeedbackA", Number(Motor, "outputs.phaseCurrentA"));
            Input("motorPowerFeedbackW", Number(Motor, "outputs.shaftPowerW"));
            Protection(dt);
        }
    }
    private static string OpsRoot([CallerFilePath] string source = "")
    {
        for (DirectoryInfo? current = new(Path.GetDirectoryName(source)!); current is not null; current = current.Parent)
            if (File.Exists(Path.Combine(current.FullName, "ops", "components", "vfd", "vfd.m"))) return Path.Combine(current.FullName, "ops");
        throw new DirectoryNotFoundException("Cannot locate scripted ops contracts.");
    }
    public void Dispose() => engine.Dispose();
}
