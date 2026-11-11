namespace IndustrialSim.Tests;

public sealed class VfdBusVoltageTests
{
    private static ScriptDeviceRig Create(double supplyLL = 400)
    {
        var rig = new ScriptDeviceRig();
        rig.Setting("ratedVoltageLL", 400.0);
        rig.Setting("maximumCurrentA", 30.0);
        rig.State("targetFrequencyHz", 30.0);
        rig.Input("supplyVoltageLL", supplyLL);
        return rig;
    }

    [Fact]
    public void BusVoltage_AtNoLoad_IsThePeakOfTheLineVoltage()
    {
        using var rig = Create();
        rig.Control(0.01);
        Assert.Equal(400 * Math.Sqrt(2), rig.StateNumber("busVoltageV"), 6);
    }

    [Fact]
    public void BusVoltage_AtFullLoad_DropsToTheSixPulseAverage()
    {
        using var rig = Create();
        rig.Input("motorCurrentFeedbackA", 30.0);
        rig.Control(0.01);
        Assert.Equal(400 * 1.35, rig.StateNumber("busVoltageV"), 6);
    }

    [Fact]
    public void BusVoltage_AboveFullLoad_IsClampedAtFullLoadValue()
    {
        using var rig = Create();
        rig.Input("motorCurrentFeedbackA", 45.0);
        rig.Control(0.01);
        Assert.Equal(400 * 1.35, rig.StateNumber("busVoltageV"), 6);
    }

    [Fact]
    public void BusVoltage_AtHalfLoad_IsBetweenPeakAndAverage()
    {
        using var rig = Create();
        rig.Input("motorCurrentFeedbackA", 15.0);
        rig.Control(0.01);
        Assert.Equal(400 * (Math.Sqrt(2) + 1.35) / 2, rig.StateNumber("busVoltageV"), 6);
    }

    [Fact]
    public void OverVoltageTrip_UsesNominalBusVoltageWhenSet()
    {
        using var rig = Create();
        rig.State("nominalBusVoltageV", 450.0); // 1.20 x 450 = 540 V < 566 V no-load bus
        rig.Tick();
        Assert.Equal("OverVoltage", rig.Trip);
    }

    [Fact]
    public void OverVoltageTrip_FallsBackToRatedVoltageWhenNominalIsNotSet()
    {
        using var rig = Create();
        rig.State("nominalBusVoltageV", 0.0); // explicitly exercise fallback; script default is initialized
        rig.Tick();
        Assert.Equal("", rig.Trip);
    }

    [Fact]
    public void CSharpConveyor_ExposesNominalBusVoltage()
    {
        // Historical name retained; the conveyor component contract is now the subject.
        using var rig = new ScriptDeviceRig();
        Assert.Equal(400 * Math.Sqrt(2), rig.ConveyorTag("Segments.Segment0.Vfd.BusVoltageNominal"), 6);
    }

    [Fact]
    public void CSharpConveyor_BusVoltage_SagsBelowNominalWhileTheMotorRuns()
    {
        using var rig = new ScriptDeviceRig(segments: 1, length: 10);
        for (int i = 0; i < 1500; i++) rig.ConveyorStep(0.01);
        double current = rig.ConveyorTag("Segments.Segment0.Motor.PhaseCurrent");
        Assert.True(current > 0, "motor must be drawing current for this test to mean anything");
        Assert.True(rig.ConveyorTag("Segments.Segment0.Vfd.BusVoltage") < rig.ConveyorTag("Segments.Segment0.Vfd.BusVoltageNominal"));
        Assert.True(rig.ConveyorTag("Segments.Segment0.Vfd.BusVoltage") > 400 * 1.35);
        Assert.Equal(400, ScriptDeviceRig.Number(rig.ConveyorState, "supply.outputs.lineLineVoltage"), 6);
    }
}
