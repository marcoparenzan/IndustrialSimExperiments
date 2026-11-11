using System.Globalization;
using System.Runtime.CompilerServices;
using ForgeScriptingLib;

namespace IndustrialSim.Tests;

/// <summary>
/// S10a removal-proof assertions: only .m contracts are executed; no device models or parity helpers.
/// Numeric snapshots below are fixed, hand-derived from the script equations (not captured at runtime).
/// No golden files are produced. Temporary mutation input lives outside the repository.
/// </summary>
public sealed class ExpandedScriptBranchesTests
{
    [Theory]
    [InlineData(1, 10)]
    [InlineData(2, 20)]
    [InlineData(3, 30)]
    [InlineData(4, 40)]
    [InlineData(5, 45)]
    [InlineData(6, 50)]
    [InlineData(7, 50)]
    public void Terminals_MultiStepBitsOverrideAnalog_ThenReturnToAnalog(int selection, double frequency)
    {
        using var rig = new VfdRig();
        rig.Terminals();
        rig.Input("analogSpeedReference", 1.5); // 7.5 Hz, deliberately different from every preset.
        rig.Input("multiStep1", (selection & 1) != 0);
        rig.Input("multiStep2", (selection & 2) != 0);
        rig.Input("multiStep3", (selection & 4) != 0);
        rig.Tick(0.1);
        rig.Snapshot(frequency, Math.Min(400, 8 * frequency + 28), frequency / 5, true, false);
        Near(frequency, rig.StateNumber("targetFrequencyHz"));

        rig.Input("multiStep1", false);
        rig.Input("multiStep2", false);
        rig.Input("multiStep3", false);
        rig.Tick(0.1);
        rig.Snapshot(7.5, 88, 1.5, true, false);
        Near(7.5, rig.StateNumber("targetFrequencyHz"));
        rig.Input("runForward", false);
        rig.Tick(0.1);
        // Stopped V/F retains the script's 0.1-Hz floor and 7% boost, not zero volts.
        rig.Snapshot(0, 28.8, 0, false, false);
        Near(0, rig.StateNumber("targetFrequencyHz"));
    }

    [Fact]
    public void MultiStepSelectionClampsToShortConfiguredTable()
    {
        using var rig = new VfdRig();
        rig.Terminals();
        rig.Setting("multiStepFrequencies", new double[] { 13, 27 });
        rig.Input("multiStep1", true);
        rig.Input("multiStep2", true);
        rig.Input("multiStep3", true);
        rig.Tick(0.1);
        rig.Snapshot(27, 244, 5.4, true, false);
    }

    [Theory]
    [InlineData("voltage0to10", -2, 0)]
    [InlineData("voltage0to10", 2.5, 12.5)]
    [InlineData("voltage0to10", 5, 25)]
    [InlineData("voltage0to10", 10, 50)]
    [InlineData("voltage0to10", 12, 50)]
    [InlineData("current4to20", 2, 0)]
    [InlineData("current4to20", 4, 0)]
    [InlineData("current4to20", 8, 12.5)]
    [InlineData("current4to20", 12, 25)]
    [InlineData("current4to20", 20, 50)]
    [InlineData("current4to20", 24, 50)]
    public void AnalogReference_OffsetSpanAndBothClampsHaveFixedNumericSnapshots(string mode, double input, double frequency)
    {
        using var rig = new VfdRig();
        rig.Terminals();
        rig.Setting("analogInputMode", mode);
        rig.Input("analogSpeedReference", input);
        rig.Tick(0.1);
        rig.Snapshot(frequency, Math.Min(400, 8 * Math.Max(0.1, frequency) + 28), frequency / 5, frequency > 0, false);
        rig.Input("analogSpeedReference", mode == "current4to20" ? 16.0 : 7.5);
        rig.Tick(0.1);
        rig.Snapshot(37.5, 328, 7.5, true, false);
    }

    [Fact]
    public void AnalogCalibrationAndAfmFullScaleAreSettings_NotHardCodedDefaults()
    {
        using var rig = new VfdRig();
        rig.Terminals();
        rig.Setting("maximumOutputFrequencyHz", 60.0);
        rig.Setting("analogVoltageFullScale", 12.0);
        rig.Input("analogSpeedReference", 3.0);
        rig.Tick(0.1);
        rig.Snapshot(15, 148, 3, true, false);
        rig.Setting("analogInputMode", "current4to20");
        rig.Setting("analogCurrentZero", 6.0);
        rig.Setting("analogCurrentSpan", 12.0);
        rig.Input("analogSpeedReference", 15.0);
        rig.Tick(0.1);
        rig.Snapshot(45, 388, 9, true, false);
    }

    [Fact]
    public void ControlSourceSwitchAndRunForwardUseDistinctRampBranches()
    {
        using var rig = new VfdRig();
        rig.State("targetFrequencyHz", 20.0);
        rig.Input("runForward", false);
        rig.Input("multiStep3", true);
        rig.Input("analogSpeedReference", 10.0);
        // setpoint ignores terminal inputs: default accel 10 Hz/s.
        rig.Tick(0.2);
        rig.Snapshot(2, 44, 0.4, true, false);
        rig.Setting("controlSource", "terminals");
        rig.Setting("decelerationHzPerSecond", 5.0);
        rig.Tick(0.2);
        rig.Snapshot(1, 36, 0.2, true, false); // relay remains on while ramping to stop
        rig.Tick(0.2);
        rig.Snapshot(0, 28.8, 0, false, false);
        rig.Input("runForward", true);
        rig.Tick(0.2);
        rig.Snapshot(2, 44, 0.4, true, false);
        Near(40, rig.StateNumber("targetFrequencyHz"));
        rig.Setting("controlSource", "setpoint");
        rig.State("targetFrequencyHz", 3.0);
        rig.Tick(0.2); // reaches target instead of overshooting by the full slew
        rig.Snapshot(3, 52, 0.6, true, false);
    }

    [Theory]
    [InlineData("underVoltage", "UnderVoltage", 200)]
    [InlineData("overVoltage", "OverVoltage", 500)]
    [InlineData("groundFault", "GroundFault", 400)]
    [InlineData("phaseLoss", "PhaseLoss", 400)]
    public void FourVfdAnomalies_NumericBusTripLatchAndRelayTransitions(string anomaly, string trip, double voltage)
    {
        using var rig = new VfdRig();
        rig.Terminals();
        rig.Input("analogSpeedReference", 5.0);
        rig.Tick(0.01);
        rig.Snapshot(10, 108, 2, true, false);
        rig.Anomaly(anomaly, true);
        if (anomaly == "phaseLoss")
        {
            rig.Time(0.48);
            rig.Tick(0.01); // outside modulo window
            Assert.Equal("", rig.Trip);
            rig.Snapshot(20, 188, 4, true, false);
        }
        rig.Tick(0.01);
        Assert.Equal(trip, rig.Trip);
        Near(voltage * Math.Sqrt(2), rig.StateNumber("busVoltageV"));
        Assert.False(rig.Running);
        Assert.True(rig.OutputBool("faultRelay"));
        // Protection trips occur AFTER control, so output is nonzero on the detection tick;
        // GroundFault is a control-phase trip and suppresses output immediately.
        Near(anomaly == "groundFault" ? 0 : anomaly == "phaseLoss" ? 25 : 20, rig.OutputNumber("outputFrequencyHz"));
        Assert.False(rig.OutputBool("runningRelay")); // protection request drops relay even before latch propagation
        rig.Anomaly(anomaly, false);
        rig.Tick(0.01);
        rig.Snapshot(0, 0, 0, false, true);
        Assert.Equal(trip, rig.Trip); // removing cause does not clear first-fault latch
        Near(400 * Math.Sqrt(2), rig.StateNumber("busVoltageV"));
    }

    [Fact]
    public void TerminalFaultResetRequiresNewRisingEdge_AndDoesNotMaskPersistentCause()
    {
        using var rig = new VfdRig();
        rig.Terminals();
        rig.Input("analogSpeedReference", 5.0);
        rig.Anomaly("groundFault", true);
        rig.Tick(0.01);
        rig.Snapshot(0, 0, 0, false, true);
        rig.Input("faultReset", true);
        rig.Tick(0.01); // reset + still-present cause = immediately re-latched
        Assert.Equal("GroundFault", rig.Trip);
        rig.Anomaly("groundFault", false);
        rig.Tick(0.01); // held high is not another reset
        rig.Snapshot(0, 0, 0, false, true);
        Assert.Equal("GroundFault", rig.Trip);
        rig.Input("faultReset", false);
        rig.Tick(0.01);
        Assert.Equal("GroundFault", rig.Trip);
        rig.Input("faultReset", true);
        rig.Tick(0.01);
        Assert.Equal("", rig.Trip);
        Assert.True(rig.Running);
        rig.Snapshot(10, 108, 2, true, false);
        rig.Tick(0.01);
        rig.Snapshot(20, 188, 4, true, false);
    }

    [Theory]
    [InlineData("underVoltage", "UnderVoltage", 395, 200)]
    [InlineData("overVoltage", "OverVoltage", 405, 500)]
    [InlineData("groundFault", "GroundFault", 400, 400)]
    [InlineData("phaseLoss", "PhaseLoss", 400, 400)]
    public void ConveyorFourExpandedAnomalies_AndResetFaultCommandAcrossTwoSegments(
        string anomaly, string trip, double firstVoltage, double finalVoltage)
    {
        using var rig = new ConveyorRig();
        rig.Tick(0.01);
        Near(0.1, rig.VfdNumber(0, "outputs", "outputFrequencyHz"));
        Near(0.02, rig.VfdNumber(1, "outputs", "analogOutputFrequencyV"));
        // These are the four names used by the old expanded tests: supply under/overVoltage,
        // and VFD groundFault/phaseLoss. Inject contracts directly, not a nonexistent scenario API.
        rig.Anomaly(anomaly, true);
        if (anomaly == "phaseLoss") rig.Time(0.48);
        rig.Tick(0.01);
        Near(firstVoltage, rig.SupplyVoltage);
        if (anomaly != "groundFault") Assert.Equal("", rig.Trip);
        if (anomaly is "underVoltage" or "overVoltage")
            for (int tick = 0; tick < 40; tick++) rig.Tick(0.01);
        else if (anomaly == "phaseLoss") rig.Tick(0.01);
        Near(finalVoltage, rig.SupplyVoltage);
        Assert.Equal(trip, rig.Trip);
        Assert.False(rig.Running);
        double[] previousCurrents = Enumerable.Range(0, 2)
            .Select(segment => rig.VfdNumber(segment, "inputs", "motorCurrentFeedbackA")).ToArray();
        rig.Tick(0.01); // downstream suppression on following tick
        for (int segment = 0; segment < 2; segment++)
        {
            Near(0, rig.VfdNumber(segment, "outputs", "outputFrequencyHz"));
            Near(0, rig.VfdNumber(segment, "outputs", "analogOutputFrequencyV"));
            Assert.True(rig.VfdBool(segment, "outputs", "faultRelay"));
            Assert.False(rig.VfdBool(segment, "outputs", "runningRelay"));
            // Control computes static bus using previous feedback, then protection adds residual
            // regeneration energy. Validate the script's C=0.002 F energy/voltage identity, not
            // the incorrect assumption that a tripped motor has discharged the bus immediately.
            double load = Math.Clamp(previousCurrents[segment] / 30, 0, 1);
            double staticBus = finalVoltage * (Math.Sqrt(2) - (Math.Sqrt(2) - 1.35) * load);
            double excessEnergy = rig.VfdNumber(segment, "state", "busExcessEnergyJ");
            Assert.True(double.IsFinite(excessEnergy) && excessEnergy >= 0);
            Near(Math.Sqrt(staticBus * staticBus + 1000 * excessEnergy),
                rig.VfdNumber(segment, "state", "busVoltageV"));
        }
        rig.Command("Start"); // cannot bypass an active trip
        Assert.False(rig.Running);
        Assert.Equal(trip, rig.Trip);
        rig.SetResetHistory(true);
        rig.Command("ResetFault");
        Assert.Equal("", rig.Trip);
        Assert.True(rig.Running);
        for (int segment = 0; segment < 2; segment++)
        {
            Assert.False(rig.VfdBool(segment, "state", "faultResetWasHigh"));
            Near(30, rig.VfdNumber(segment, "state", "targetFrequencyHz"));
        }
        if (anomaly == "phaseLoss") rig.Time(0.99);
        rig.Tick(0.01); // ResetFault deliberately does not clear anomaly flags
        Assert.Equal(trip, rig.Trip);
        Assert.False(rig.Running);
        rig.Anomaly(anomaly, false);
        for (int tick = 0; tick < 40; tick++) rig.Tick(0.01); // supply recovers while latch holds
        Near(400, rig.SupplyVoltage);
        Assert.Equal(trip, rig.Trip);
        rig.Command("ResetFault");
        rig.Tick(0.01);
        Assert.Equal("", rig.Trip);
        Assert.True(rig.Running);
        for (int segment = 0; segment < 2; segment++)
        {
            Near(0.1, rig.VfdNumber(segment, "outputs", "outputFrequencyHz"));
            Near(28.8, rig.VfdNumber(segment, "outputs", "outputVoltageLL"));
            Near(0.02, rig.VfdNumber(segment, "outputs", "analogOutputFrequencyV"));
            Assert.True(rig.VfdBool(segment, "outputs", "runningRelay"));
            Assert.False(rig.VfdBool(segment, "outputs", "faultRelay"));
        }
    }

    [Fact]
    public void IsolatedMutationOfMultiStepWeight_IsRejectedByTheSameNumericSnapshot()
    {
        string originalPath = VfdPath();
        string original = File.ReadAllText(originalPath);
        const string expression = "inputs.multiStep1 + 2.0 * inputs.multiStep2 + 4.0 * inputs.multiStep3";
        Assert.Equal(1, original.Split(expression, StringSplitOptions.None).Length - 1);
        string directory = Path.Combine(Path.GetTempPath(), "IndustrialSim-ExpandedScriptBranches-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            string mutant = Path.Combine(directory, "vfd.m");
            File.WriteAllText(mutant, original.Replace(expression,
                "inputs.multiStep1 + 3.0 * inputs.multiStep2 + 4.0 * inputs.multiStep3", StringComparison.Ordinal));
            using var baseline = new VfdRig(originalPath);
            using var changed = new VfdRig(mutant);
            foreach (VfdRig rig in new[] { baseline, changed })
            {
                rig.Terminals();
                rig.Input("multiStep2", true);
                rig.Tick(0.1);
            }
            baseline.Snapshot(20, 188, 4, true, false);
            // Deliberate mutation numerically changes 20 -> 30 Hz, 188 -> 268 V and 4 -> 6 V AFM.
            changed.Snapshot(30, 268, 6, true, false);
            Near(10, changed.OutputNumber("outputFrequencyHz") - baseline.OutputNumber("outputFrequencyHz"));
            Exception? rejected = Record.Exception(() => changed.Snapshot(20, 188, 4, true, false));
            Assert.NotNull(rejected);
            Assert.IsAssignableFrom<Xunit.Sdk.XunitException>(rejected);
            Assert.Contains("expected 20", rejected.Message);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
            Assert.Equal(original, File.ReadAllText(originalPath)); // never writes or restores real ops
        }
    }

    private static void Near(double expected, double actual) => Assert.True(
        double.IsFinite(actual) && Math.Abs(expected - actual) <= 1e-9 * Math.Max(1, Math.Abs(expected)),
        $"expected {expected:R}, actual {actual:R}");

    private static double Number(IScriptValue value) => Convert.ToDouble(value.ToClr(), CultureInfo.InvariantCulture);
    private static bool Boolean(IScriptValue value) => Convert.ToBoolean(value.ToClr(), CultureInfo.InvariantCulture);
    private static string Text(IScriptValue value) => Convert.ToString(value.ToClr(), CultureInfo.InvariantCulture)!;
    private static string VfdPath() => Path.Combine(OpsRoot(), "components", "vfd", "vfd.m");
    private static string ConveyorPath() => Path.Combine(OpsRoot(), "machines", "conveyor", "machine.m");

    private static string OpsRoot([CallerFilePath] string source = "")
    {
        for (DirectoryInfo? current = new(Path.GetDirectoryName(source)!); current is not null; current = current.Parent)
        {
            string ops = Path.Combine(current.FullName, "ops");
            if (File.Exists(Path.Combine(ops, "components", "vfd", "vfd.m"))) return ops;
        }
        throw new DirectoryNotFoundException("Cannot locate scripted ops contracts.");
    }

    private sealed class VfdRig : IDisposable
    {
        private readonly MatSharpEngine engine = new();
        private IScriptValue vfd;
        private IScriptValue sim;
        public VfdRig(string? path = null)
        {
            engine.LoadFiles([path ?? VfdPath(), ConveyorPath()]);
            vfd = engine.Call("vfd_component", []);
            sim = engine.FromClr(new Dictionary<string, object?> { ["time"] = 0.0, ["running"] = true, ["activeTrip"] = "" });
        }
        public string Trip => Text(sim.GetMember("activeTrip"));
        public bool Running => Boolean(sim.GetMember("running"));
        public void Input(string name, object value) => Set(vfd.GetMember("inputs"), name, value);
        public void Setting(string name, object value) => Set(vfd.GetMember("settings"), name, value);
        public void State(string name, object value) => Set(vfd.GetMember("state"), name, value);
        public void Anomaly(string name, bool value) => Set(vfd.GetMember("state").GetMember("anomalies"), name, value);
        public void Time(double time) => Set(sim, "time", time);
        public double StateNumber(string name) => Number(vfd.GetMember("state").GetMember(name));
        public double OutputNumber(string name) => Number(vfd.GetMember("outputs").GetMember(name));
        public bool OutputBool(string name) => Boolean(vfd.GetMember("outputs").GetMember(name));
        private void Set(IScriptValue target, string name, object value) => target.SetMember(name, engine.FromClr(value));
        public void Terminals()
        {
            Setting("controlSource", "terminals");
            Setting("accelerationHzPerSecond", 1000.0);
            Setting("decelerationHzPerSecond", 1000.0);
            Input("runForward", true);
        }
        public void Tick(double dt)
        {
            Time(Number(sim.GetMember("time")) + dt);
            IReadOnlyList<IScriptValue> control = engine.CallMany("vfd_control_phase", [vfd, sim, dt], 3);
            vfd = control[0];
            sim = engine.Call("conveyor_latch_trip", [control[1], control[2]]);
            IReadOnlyList<IScriptValue> protection = engine.CallMany("vfd_protection_phase", [vfd, sim, dt], 2);
            vfd = protection[0];
            sim = engine.Call("conveyor_latch_trip", [sim, protection[1]]);
        }
        public void Snapshot(double hz, double volts, double afm, bool running, bool fault)
        {
            Near(hz, OutputNumber("outputFrequencyHz"));
            Near(volts, OutputNumber("outputVoltageLL"));
            Near(afm, OutputNumber("analogOutputFrequencyV"));
            Assert.Equal(running, OutputBool("runningRelay"));
            Assert.Equal(fault, OutputBool("faultRelay"));
        }
        public void Dispose() => engine.Dispose();
    }

    private sealed class ConveyorRig : IDisposable
    {
        private readonly MatSharpEngine engine = new();
        private readonly IScriptValue component;
        private IScriptValue state;
        public ConveyorRig()
        {
            string components = Path.Combine(OpsRoot(), "components");
            engine.LoadFiles(new[] { "supply", "vfd", "motor", "package" }
                .Select(name => Path.Combine(components, name, name + ".m")).Append(ConveyorPath()));
            component = engine.Call("conveyor_component", [new Dictionary<string, object?>
            {
                ["segmentCount"] = 2.0, ["lengthMeters"] = 50.0, ["targetFrequencyHz"] = 30.0,
                ["packageSpawnPeriodSeconds"] = 1.0, ["packageMassKg"] = 5.0,
                ["pulleyRadiusMeters"] = 0.15, ["gearRatio"] = 12.0, ["mechanicalEfficiency"] = 0.9,
                ["rollingCoefficient"] = 0.03, ["vfdDecelHzPerSecond"] = 10.0, ["vfdBrakingResistorOhms"] = 0.0,
            }]);
            state = component.GetMember("state");
        }
        private IScriptValue Sim => state.GetMember("sim");
        private IScriptValue Vfd(int segment) => state.GetMember("segments").Elements[segment].GetMember("vfd");
        public string Trip => Text(Sim.GetMember("activeTrip"));
        public bool Running => Boolean(Sim.GetMember("running"));
        public double SupplyVoltage => Number(state.GetMember("supply").GetMember("outputs").GetMember("lineLineVoltage"));
        public double VfdNumber(int segment, string area, string name) => Number(Vfd(segment).GetMember(area).GetMember(name));
        public bool VfdBool(int segment, string area, string name) => Boolean(Vfd(segment).GetMember(area).GetMember(name));
        public void Time(double time) => Sim.SetMember("time", engine.FromClr(time));
        public void Tick(double dt) => state = engine.Call(component.GetMember("step"), [state, dt]);
        public void Command(string name)
        {
            IScriptValue command = component.GetMember("commands").Elements.Single(item => Text(item.GetMember("name")) == name);
            state = engine.Call(command.GetMember("handler"), [state, new Dictionary<string, object?>()]);
        }
        public void SetResetHistory(bool value)
        {
            for (int index = 0; index < 2; index++)
                Vfd(index).GetMember("state").SetMember("faultResetWasHigh", engine.FromClr(value));
        }
        public void Anomaly(string name, bool enabled)
        {
            if (name is "underVoltage" or "overVoltage")
                state.GetMember("supply").GetMember("state").GetMember("anomalies").SetMember(name, engine.FromClr(enabled));
            else
                for (int index = 0; index < 2; index++)
                    Vfd(index).GetMember("state").GetMember("anomalies").SetMember(name, engine.FromClr(enabled));
        }
        public void Dispose() => engine.Dispose();
    }
}
