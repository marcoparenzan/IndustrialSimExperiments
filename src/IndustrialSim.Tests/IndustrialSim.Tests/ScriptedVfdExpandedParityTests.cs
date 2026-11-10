using ForgeScriptingLib;
using IndustrialSimLib;
using ThreePhaseSupplySimLib;
using VfdSimLib;

namespace IndustrialSim.Tests;

public sealed class ScriptedVfdExpandedParityTests
{
    [Theory]
    [InlineData(1, 10)]
    [InlineData(2, 20)]
    [InlineData(3, 30)]
    [InlineData(4, 40)]
    [InlineData(5, 45)]
    [InlineData(6, 50)]
    [InlineData(7, 50)]
    public void TerminalMultiStep_RelaysAndAfmMatchCSharp(int code, double expectedFrequency)
    {
        using var script = new ScriptVfdRig();
        var csharp = new CSharpVfdRig();
        script.SetSetting("controlSource", "terminals");
        script.SetSetting("accelerationHzPerSecond", 1000.0);
        csharp.Settings.ControlSource = VfdControlSource.Terminals;
        csharp.Settings.Accel = 1000;
        SetBoth(script, csharp, "runForward", true);
        SetBoth(script, csharp, "multiStep1", (code & 1) != 0);
        SetBoth(script, csharp, "multiStep2", (code & 2) != 0);
        SetBoth(script, csharp, "multiStep3", (code & 4) != 0);

        TickBoth(script, csharp, 5);

        Assert.Equal(expectedFrequency, csharp.Outputs.OutputFrequency.Value, 9);
        AssertNear(csharp.Outputs.OutputFrequency.Value, script.Output("outputFrequencyHz"));
        Assert.Equal(csharp.Outputs.RunningRelay.Value, script.Output("runningRelay"));
        Assert.Equal(csharp.Outputs.FaultRelay.Value, script.Output("faultRelay"));
        AssertNear(csharp.Outputs.AnalogOutFrequency.Value, script.Output("analogOutputFrequencyV"));
    }

    [Theory]
    [InlineData("voltage0to10", 5, 25)]
    [InlineData("voltage0to10", 12, 50)]
    [InlineData("current4to20", 12, 25)]
    [InlineData("current4to20", 4, 0)]
    [InlineData("current4to20", 2, 0)]
    public void AnalogTerminalScalingMatchesCSharp(string mode, double reference, double expectedFrequency)
    {
        using var script = new ScriptVfdRig();
        var csharp = new CSharpVfdRig();
        script.SetSetting("controlSource", "terminals");
        script.SetSetting("analogInputMode", mode);
        script.SetSetting("accelerationHzPerSecond", 1000.0);
        csharp.Settings.ControlSource = VfdControlSource.Terminals;
        csharp.Settings.AnalogMode = mode == "current4to20" ? VfdAnalogInputMode.Current4To20 : VfdAnalogInputMode.Voltage0To10;
        csharp.Settings.Accel = 1000;
        SetBoth(script, csharp, "runForward", true);
        SetBoth(script, csharp, "analogSpeedReference", reference);

        TickBoth(script, csharp, 5);

        Assert.Equal(expectedFrequency, csharp.Outputs.OutputFrequency.Value, 9);
        AssertNear(csharp.Outputs.OutputFrequency.Value, script.Output("outputFrequencyHz"));
        AssertNear(csharp.Outputs.AnalogOutFrequency.Value, script.Output("analogOutputFrequencyV"));
    }

    [Fact]
    public void FaultResetIsRisingEdgeOnlyOnBothImplementations()
    {
        using var script = new ScriptVfdRig();
        var csharp = new CSharpVfdRig();
        script.SetSetting("controlSource", "terminals");
        csharp.Settings.ControlSource = VfdControlSource.Terminals;
        SetBoth(script, csharp, "runForward", true);
        SetBoth(script, csharp, "supplyVoltageLL", 100.0);
        TickBoth(script, csharp);
        Assert.Equal("UnderVoltage", script.ActiveTrip);
        Assert.Equal(VfdFaultCode.UnderVoltage, csharp.Sim.ActiveTrip);

        SetBoth(script, csharp, "supplyVoltageLL", 400.0);
        TickBoth(script, csharp, 3);
        SetBoth(script, csharp, "faultReset", true);
        TickBoth(script, csharp);
        Assert.Equal("", script.ActiveTrip);
        Assert.Equal(FaultCode.None, csharp.Sim.ActiveTrip);

        SetBoth(script, csharp, "supplyVoltageLL", 100.0);
        TickBoth(script, csharp, 2);
        Assert.Equal("UnderVoltage", script.ActiveTrip);
        Assert.Equal(VfdFaultCode.UnderVoltage, csharp.Sim.ActiveTrip);
    }

    [Theory]
    [InlineData("groundFault", "GroundFault", 0.01)]
    [InlineData("phaseLoss", "PhaseLoss", 0.5)]
    public void InjectedVfdAnomaliesLatchTheSameTrip(string anomaly, string expectedTrip, double dt)
    {
        using var script = new ScriptVfdRig();
        var csharp = new CSharpVfdRig();
        script.SetAnomaly(anomaly, true);
        if (anomaly == "groundFault") csharp.State.An_GroundFault.Set(true);
        else csharp.State.An_PhaseLoss.Set(true);

        script.Tick(dt);
        csharp.Tick(dt);

        Assert.Equal(expectedTrip, script.ActiveTrip);
        Assert.Equal(expectedTrip, csharp.Sim.ActiveTrip.Code);
        Assert.Equal(csharp.Outputs.FaultRelay.Value, script.Output("faultRelay"));
    }

    [Theory]
    [InlineData("underVoltage", 200)]
    [InlineData("overVoltage", 500)]
    public void SupplyVoltageAnomaliesMatchCSharp(string anomaly, double expectedVoltage)
    {
        string path = Path.Combine(ConveyorScriptContractTests.OpsRoot(), "components", "supply", "supply.m");
        using var engine = new MatSharpEngine();
        engine.LoadFiles([path]);
        IScriptValue component = engine.Call("supply_component", []);
        component.GetMember("state").GetMember("anomalies").SetMember(anomaly, engine.FromClr(true));
        component = engine.Call("supply_step_phase", [component, 1.0]);

        var settings = new ThreePhaseSupplySettings();
        var state = new ThreePhaseSupplyState();
        state.TargetVoltageLL.Set(settings.NominalVoltageLL);
        state.TargetFrequency.Set(settings.NominalFrequency);
        if (anomaly == "underVoltage") state.An_UnderVoltage.Set(true); else state.An_OverVoltage.Set(true);
        var outputs = new ThreePhaseSupplyOutputs();
        outputs.LineLineVoltage.Set(settings.NominalVoltageLL);
        outputs.Frequency.Set(settings.NominalFrequency);
        new ThreePhaseSupply(settings, state, new(), outputs).Step(1.0, new SimState((_, _) => { }));

        double scripted = Convert.ToDouble(component.GetMember("outputs").GetMember("lineLineVoltage").ToClr());
        Assert.Equal(expectedVoltage, outputs.LineLineVoltage.Value, 9);
        AssertNear(outputs.LineLineVoltage.Value, scripted);
    }

    private static void TickBoth(ScriptVfdRig script, CSharpVfdRig csharp, int count = 1)
    {
        for (int index = 0; index < count; index++)
        {
            script.Tick(0.01);
            csharp.Tick(0.01);
        }
    }

    private static void SetBoth(ScriptVfdRig script, CSharpVfdRig csharp, string name, object value)
    {
        script.SetInput(name, value);
        switch (name)
        {
            case "runForward": csharp.Inputs.RunForward.Set((bool)value); break;
            case "faultReset": csharp.Inputs.FaultReset.Set((bool)value); break;
            case "multiStep1": csharp.Inputs.MultiStep1.Set((bool)value); break;
            case "multiStep2": csharp.Inputs.MultiStep2.Set((bool)value); break;
            case "multiStep3": csharp.Inputs.MultiStep3.Set((bool)value); break;
            case "analogSpeedReference": csharp.Inputs.AnalogSpeedRef.Set((double)value); break;
            case "supplyVoltageLL": csharp.Inputs.SupplyVoltageLL.Set((double)value); break;
            default: throw new ArgumentOutOfRangeException(nameof(name));
        }
    }

    private static void AssertNear(double expected, object? actual)
    {
        double observed = Convert.ToDouble(actual);
        double absolute = Math.Abs(observed - expected);
        double relative = absolute / Math.Max(Math.Abs(expected), 1e-12);
        Assert.True(absolute <= 1e-12 || relative <= 1e-6, $"expected {expected:R}, actual {observed:R}");
    }

    private sealed class CSharpVfdRig
    {
        public VfdSettings Settings { get; } = new();
        public VfdState State { get; } = new();
        public VfdInputs Inputs { get; } = new();
        public VfdOutputs Outputs { get; } = new();
        public SimState Sim { get; } = new((_, _) => { });
        private readonly Vfd vfd;

        public CSharpVfdRig()
        {
            Inputs.SupplyVoltageLL.Set(400);
            State.VdcNom.Set(Math.Sqrt(2) * Settings.RatedVoltageLL);
            State.BusVoltage.Set(State.VdcNom);
            State.HeatsinkTemp.Set(Settings.AmbientTemp);
            vfd = new(Settings, State, Inputs, Outputs);
        }

        public void Tick(double dt)
        {
            Sim.Step(dt);
            vfd.Step(dt, Sim);
            vfd.Step2(dt, Sim);
        }
    }

    private sealed class ScriptVfdRig : IDisposable
    {
        private readonly MatSharpEngine engine = new();
        private IScriptValue vfd;
        private IScriptValue sim;

        public ScriptVfdRig()
        {
            string path = Path.Combine(ConveyorScriptContractTests.OpsRoot(), "components", "vfd", "vfd.m");
            engine.LoadFiles([path]);
            vfd = engine.Call("vfd_component", []);
            sim = engine.FromClr(new Dictionary<string, object?> { ["time"] = 0.0, ["running"] = true, ["activeTrip"] = "" });
        }

        public string ActiveTrip => Convert.ToString(sim.GetMember("activeTrip").ToClr())!;
        public object? Output(string name) => vfd.GetMember("outputs").GetMember(name).ToClr();
        public void SetInput(string name, object value) => vfd.GetMember("inputs").SetMember(name, engine.FromClr(value));
        public void SetSetting(string name, object value) => vfd.GetMember("settings").SetMember(name, engine.FromClr(value));
        public void SetAnomaly(string name, object value) => vfd.GetMember("state").GetMember("anomalies").SetMember(name, engine.FromClr(value));

        public void Tick(double dt)
        {
            double time = Convert.ToDouble(sim.GetMember("time").ToClr()) + dt;
            sim.SetMember("time", engine.FromClr(time));
            IReadOnlyList<IScriptValue> control = engine.CallMany("vfd_control_phase", [vfd, sim, dt], 3);
            vfd = control[0]; sim = control[1]; Latch(Convert.ToString(control[2].ToClr())!);
            IReadOnlyList<IScriptValue> protection = engine.CallMany("vfd_protection_phase", [vfd, sim, dt], 2);
            vfd = protection[0]; Latch(Convert.ToString(protection[1].ToClr())!);
        }

        private void Latch(string trip)
        {
            if (ActiveTrip.Length != 0 || trip.Length == 0) return;
            sim.SetMember("activeTrip", engine.FromClr(trip));
            sim.SetMember("running", engine.FromClr(false));
        }

        public void Dispose() => engine.Dispose();
    }
}
