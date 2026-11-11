using IndustrialSimLib;
using IndustrialSimLib.SimEvents;

namespace IndustrialSim.Tests;

public sealed class SimulationTests
{
    [Fact]
    public void Bindables_SetAddAndReset_Work()
    {
        DoubleBindable number = 2.5;
        number.Add(1.5);
        Assert.Equal(4, number.Value);
        number.Reset();
        Assert.Equal(0, number.Value);
    }

    [Fact]
    public void TimedEvent_ClampsNegativeTime_AndAppliesAction()
    {
        bool applied = false;
        var evt = new ToggleAnomalyActionEvent(-1, _ => applied = true);
        evt.Apply(new SimState((_, _) => { }));
        Assert.Equal(0, evt.Time);
        Assert.True(applied);
    }

    [Fact]
    public void Vfd_RampsFrequency_AndTripsOnUndervoltage()
    {
        using var rig = new ScriptDeviceRig();
        rig.Setting("accelerationHzPerSecond", 10.0);
        rig.Setting("ratedVoltageLL", 400.0);
        rig.State("targetFrequencyHz", 20.0);
        rig.Input("supplyVoltageLL", 400.0);
        rig.Control(0.5);
        Assert.Equal(5, rig.OutputNumber("outputFrequencyHz"), 6);
        rig.Input("supplyVoltageLL", 100.0);
        rig.Tick(dt: 0.1);
        Assert.Equal("UnderVoltage", rig.Trip);
    }

    [Fact]
    public void Motor_AcceleratesAndProducesCurrent()
    {
        using var rig = new ScriptDeviceRig();
        rig.Set(rig.Motor, "state.ratedTorqueNm", 30.0);
        rig.Set(rig.Motor, "state.ratedVoltageLL", 400.0);
        rig.Set(rig.Motor, "inputs.driveFrequencyHz", 25.0);
        rig.Set(rig.Motor, "inputs.driveVoltageLL", 200.0);
        rig.MotorStep(0.01);
        Assert.True(ScriptDeviceRig.Number(rig.Motor, "state.speedRpm") > 0);
        Assert.True(ScriptDeviceRig.Number(rig.Motor, "outputs.phaseCurrentA") > 0);
    }

    [Fact]
    public void Package_HasValidDefaultMass()
    {
        using var rig = new ScriptDeviceRig();
        Assert.InRange(ScriptDeviceRig.Number(rig.Package, "state.massKg"), 0.5, 20);
        Assert.Equal(1, ScriptDeviceRig.Number(rig.Package, "outputs.massKg"), 6);
    }

    [Fact]
    public void Package_MovePhaseAdvancesPositionAndPreservesMass()
    {
        using var rig = new ScriptDeviceRig();
        rig.Set(rig.Package, "inputs.beltSpeedMetersPerSecond", 2.0);
        rig.PackageStep(0.25);
        Assert.Equal(0.5, ScriptDeviceRig.Number(rig.Package, "state.positionM"), 6);
        Assert.Equal(0.5, ScriptDeviceRig.Number(rig.Package, "outputs.positionM"), 6);
        Assert.Equal(1, ScriptDeviceRig.Number(rig.Package, "outputs.massKg"), 6);
    }

    [Theory]
    [InlineData("underVoltage", 350, 200)]
    [InlineData("overVoltage", 450, 500)]
    public void Supply_AnomalySlewsToTargetAndRecovers(string anomaly, double firstVoltage, double finalVoltage)
    {
        using var rig = new ScriptDeviceRig();
        rig.Set(rig.Supply, "state.anomalies." + anomaly, true);
        rig.SupplyStep(0.1);
        Assert.Equal(firstVoltage, ScriptDeviceRig.Number(rig.Supply, "outputs.lineLineVoltage"), 6);
        rig.SupplyStep(0.5);
        Assert.Equal(finalVoltage, ScriptDeviceRig.Number(rig.Supply, "outputs.lineLineVoltage"), 6);
        rig.Set(rig.Supply, "state.anomalies." + anomaly, false);
        rig.SupplyStep(0.5);
        Assert.Equal(400, ScriptDeviceRig.Number(rig.Supply, "outputs.lineLineVoltage"), 6);
        Assert.Equal(50, ScriptDeviceRig.Number(rig.Supply, "outputs.frequencyHz"), 6);
    }

    [Fact]
    public void Conveyor_AdvancesAndExposesProtocolNeutralTags()
    {
        using var rig = new ScriptDeviceRig(segments: 2, length: 20);
        for (int i = 0; i < 100; i++) rig.ConveyorStep(0.01);
        Assert.Equal(1, ScriptDeviceRig.Number(rig.ConveyorState, "sim.time"), 8);
        Assert.True(ScriptDeviceRig.Number(rig.ConveyorState, "packageCount") > 0);
        var tags = rig.Conveyor.GetMember("tags").Elements;
        Assert.Contains(tags, tag => ScriptDeviceRig.Text(tag, "path") == "Segments.Segment0.Motor.SpeedRpm");
        Assert.All(tags, tag => Assert.NotNull(rig.TagValue(tag).ToClr()));
        Assert.All(rig.ConveyorState.GetMember("packages").Elements,
            package => Assert.Equal(5, ScriptDeviceRig.Number(package, "state.massKg"), 6));
        Assert.Contains(rig.ConveyorState.GetMember("packages").Elements,
            package => ScriptDeviceRig.Number(package, "state.positionM") > 0);
    }
}
