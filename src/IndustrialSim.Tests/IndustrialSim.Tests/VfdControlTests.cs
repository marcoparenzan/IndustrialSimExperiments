namespace IndustrialSim.Tests;

public sealed class VfdControlTests
{
    private static ScriptDeviceRig Create()
    {
        var rig = new ScriptDeviceRig();
        rig.Setting("accelerationHzPerSecond", 1000.0);
        rig.Setting("decelerationHzPerSecond", 1000.0);
        rig.Setting("controlSource", "terminals");
        return rig;
    }

    [Fact]
    public void WithoutRunCommand_TheDriveStaysStopped()
    {
        using var rig = Create();
        rig.Input("analogSpeedReference", 10.0);
        rig.Tick(10);
        Assert.Equal(0, rig.OutputNumber("outputFrequencyHz"), 6);
        Assert.False(rig.OutputBool("runningRelay"));
    }

    [Theory]
    [InlineData(true, false, false, 10)]
    [InlineData(false, true, false, 20)]
    [InlineData(true, true, false, 30)]
    [InlineData(true, false, true, 45)] // code 5 -> fifth step frequency
    [InlineData(true, true, true, 50)]
    public void MultiStepInputs_SelectTheStepFrequency(bool ms1, bool ms2, bool ms3, double expectedHz)
    {
        using var rig = Create();
        rig.Input("runForward", true);
        rig.Input("multiStep1", ms1);
        rig.Input("multiStep2", ms2);
        rig.Input("multiStep3", ms3);
        rig.Tick(5);
        Assert.Equal(expectedHz, rig.OutputNumber("outputFrequencyHz"), 6);
    }

    [Theory]
    [InlineData("voltage0to10", 5, 25)]
    [InlineData("voltage0to10", 10, 50)]
    [InlineData("voltage0to10", 12, 50)] // above range: clamped
    [InlineData("current4to20", 12, 25)]
    [InlineData("current4to20", 4, 0)]
    [InlineData("current4to20", 2, 0)] // broken wire / below 4 mA: clamped to zero
    public void AnalogReference_IsScaledToTheMaximumOutputFrequency(string mode, double input, double expectedHz)
    {
        using var rig = Create();
        rig.Setting("analogInputMode", mode);
        rig.Input("runForward", true);
        rig.Input("analogSpeedReference", input);
        rig.Tick(5);
        Assert.Equal(expectedHz, rig.OutputNumber("outputFrequencyHz"), 6);
    }

    [Fact]
    public void MultiStep_TakesPrecedenceOverTheAnalogReference()
    {
        using var rig = Create();
        rig.Input("runForward", true);
        rig.Input("analogSpeedReference", 10.0);
        rig.Input("multiStep1", true);
        rig.Tick(5);
        Assert.Equal(10, rig.OutputNumber("outputFrequencyHz"), 6);
    }

    [Fact]
    public void SetpointMode_IgnoresTheTerminals()
    {
        using var rig = Create();
        rig.Setting("controlSource", "setpoint");
        rig.State("targetFrequencyHz", 20.0);
        rig.Tick(5);
        Assert.Equal(20, rig.OutputNumber("outputFrequencyHz"), 6);
    }

    [Fact]
    public void FaultReset_ClearsAnActiveTripOnTheRisingEdgeOnly()
    {
        using var rig = Create();
        rig.Input("runForward", true);
        rig.Input("multiStep1", true);
        rig.Input("supplyVoltageLL", 100.0);
        rig.Tick();
        Assert.Equal("UnderVoltage", rig.Trip);
        Assert.True(rig.OutputBool("faultRelay"));
        Assert.False(rig.OutputBool("runningRelay"));

        rig.Input("supplyVoltageLL", 400.0);
        rig.Tick(3);
        Assert.Equal("UnderVoltage", rig.Trip); // no reset without the input
        rig.Input("faultReset", true);
        rig.Tick();
        Assert.Equal("", rig.Trip);
        Assert.False(rig.OutputBool("faultRelay"));

        rig.Input("supplyVoltageLL", 100.0); // trips again while reset is still high
        rig.Tick();
        Assert.Equal("UnderVoltage", rig.Trip);
        rig.Tick(3);
        Assert.Equal("UnderVoltage", rig.Trip); // held input must not keep resetting
    }

    [Fact]
    public void RunningRelayAndAnalogOutput_FollowTheOutputFrequency()
    {
        using var rig = Create();
        rig.Input("runForward", true);
        rig.Input("analogSpeedReference", 5.0);
        rig.Tick(5);
        Assert.True(rig.OutputBool("runningRelay"));
        Assert.False(rig.OutputBool("faultRelay"));
        Assert.Equal(5, rig.OutputNumber("analogOutputFrequencyV"), 6); // 25 Hz of 50 Hz -> 5 V of 10 V
    }
}
