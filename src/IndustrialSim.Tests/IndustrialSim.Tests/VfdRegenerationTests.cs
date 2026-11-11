namespace IndustrialSim.Tests;

public sealed class VfdRegenerationTests
{
    private const double Dt = 0.001;

    private static ScriptDeviceRig SpunUp(Action<ScriptDeviceRig>? configure = null)
    {
        var rig = new ScriptDeviceRig();
        rig.Setting("accelerationHzPerSecond", 50.0);
        rig.Set(rig.Motor, "settings.constantLoadTorqueNm", 3.0);
        configure?.Invoke(rig);
        rig.State("targetFrequencyHz", 30.0);
        rig.RunCoupled(3, Dt);
        Assert.Equal("", rig.Trip); // the ramp-up itself must be clean
        return rig;
    }

    [Fact]
    public void Motor_RunningFasterThanTheDriveFrequency_GeneratesNegativeTorqueAndPower()
    {
        using var rig = new ScriptDeviceRig();
        rig.Set(rig.Motor, "state.speedRpm", 900.0);
        rig.Set(rig.Motor, "inputs.driveFrequencyHz", 10.0);
        rig.Set(rig.Motor, "inputs.driveVoltageLL", 80.0);
        rig.MotorStep(Dt);
        Assert.True(ScriptDeviceRig.Number(rig.Motor, "state.electromagneticTorqueNm") < 0);
        Assert.True(ScriptDeviceRig.Number(rig.Motor, "outputs.shaftPowerW") < 0);
    }

    [Fact]
    public void Motor_WithPositiveSlip_StillProducesPositivePower()
    {
        using var rig = new ScriptDeviceRig();
        rig.Set(rig.Motor, "state.speedRpm", 600.0);
        rig.Set(rig.Motor, "inputs.driveFrequencyHz", 30.0);
        rig.Set(rig.Motor, "inputs.driveVoltageLL", 240.0);
        rig.MotorStep(Dt);
        Assert.True(ScriptDeviceRig.Number(rig.Motor, "state.electromagneticTorqueNm") > 0);
        Assert.True(ScriptDeviceRig.Number(rig.Motor, "outputs.shaftPowerW") > 0);
    }

    [Fact]
    public void GentleDeceleration_DoesNotTripAndDoesNotNeedTheChopper()
    {
        using var rig = SpunUp();
        rig.State("targetFrequencyHz", 0.0);
        rig.RunCoupled(5, Dt);
        Assert.Equal("", rig.Trip);
        Assert.False(rig.ChopperWasActive);
    }

    [Fact]
    public void FastDeceleration_WithoutBrakingResistor_TripsOnOverVoltage()
    {
        using var rig = SpunUp(r => r.Setting("decelerationHzPerSecond", 300.0));
        rig.State("targetFrequencyHz", 0.0);
        rig.RunCoupled(1, Dt);
        Assert.Equal("OverVoltage", rig.Trip);
        Assert.False(rig.ChopperWasActive);
    }

    [Fact]
    public void FastDeceleration_WithBrakingResistor_RidesThroughWithTheChopper()
    {
        using var rig = SpunUp(r => { r.Setting("decelerationHzPerSecond", 300.0); r.Setting("brakingResistorOhms", 40.0); });
        rig.State("targetFrequencyHz", 0.0);
        rig.RunCoupled(1, Dt);
        Assert.Equal("", rig.Trip);
        Assert.True(rig.ChopperWasActive);
        Assert.True(rig.MaxBusVoltage < ScriptDeviceRig.Number(rig.Vfd, "settings.overVoltageNominalDcPU") * rig.StateNumber("nominalBusVoltageV"));
    }

    [Fact]
    public void BrakeChopper_SwitchesOffAgainOnceTheEnergyIsDissipated()
    {
        using var rig = SpunUp(r => { r.Setting("decelerationHzPerSecond", 300.0); r.Setting("brakingResistorOhms", 40.0); });
        rig.State("targetFrequencyHz", 0.0);
        rig.RunCoupled(3, Dt);
        Assert.True(rig.ChopperWasActive); // verifies this is switch-off, not a chopper that never fired
        Assert.False(ScriptDeviceRig.Boolean(rig.Vfd, "state.brakeChopperActive"));
        Assert.Equal(0, rig.StateNumber("brakingPowerW"), 6);
        Assert.True(rig.StateNumber("busVoltageV") < 1.1 * rig.StateNumber("nominalBusVoltageV"));
    }

    [Fact]
    public void Thermal_ConductionLossHeatsTheDrive_AndStoppedDriveCools()
    {
        using var rig = new ScriptDeviceRig();
        rig.Setting("accelerationHzPerSecond", 1000.0);
        rig.State("targetFrequencyHz", 25.0);
        rig.Input("motorCurrentFeedbackA", 15.0);
        rig.Tick(dt: 0.1);
        // 228 V * 15 A * .02 / 25 degC/W * .1 s = .2736 degC at ambient.
        Assert.Equal(25.2736, rig.StateNumber("heatsinkTemperatureC"), 6);
        rig.State("anomalies.groundFault", true);
        rig.Control(0.1); // stopped control branch cools with zero losses
        Assert.Equal(25.272916, rig.StateNumber("heatsinkTemperatureC"), 6);
    }

    [Fact]
    public void Thermal_OverTemperatureTripsAndLatchesFaultRelay()
    {
        using var rig = new ScriptDeviceRig();
        rig.State("heatsinkTemperatureC", 86.0);
        rig.Tick();
        Assert.Equal("OverTemp", rig.Trip);
        Assert.True(rig.OutputBool("faultRelay"));
        Assert.False(rig.OutputBool("runningRelay"));
        rig.State("heatsinkTemperatureC", 25.0);
        rig.Tick();
        Assert.Equal("OverTemp", rig.Trip);
        Assert.Equal(0, rig.OutputNumber("outputFrequencyHz"), 6);
    }
}
