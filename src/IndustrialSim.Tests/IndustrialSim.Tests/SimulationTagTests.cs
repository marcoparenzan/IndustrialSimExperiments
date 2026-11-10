using IndustrialSimLib;

namespace IndustrialSim.Tests;

public sealed class SimulationTagTests
{
    [Fact]
    public void ExistingConstructorAndFactory_CreateReadOnlyTags()
    {
        var constructed = new SimulationTag("Machine.Speed", typeof(double), () => 12.5);
        var created = SimulationTag.Create("Machine.Running", () => true);

        Assert.False(constructed.IsWritable);
        Assert.Null(constructed.Write);
        Assert.Equal(12.5, constructed.Value);
        Assert.False(created.IsWritable);
        Assert.Equal(true, created.Value);
    }

    [Fact]
    public void WritableConstructor_ExposesWriter()
    {
        object? written = null;
        var tag = new SimulationTag("Machine.Target", typeof(double), () => 20.0, value => written = value);

        Assert.True(tag.IsWritable);
        tag.Write!(35.0);

        Assert.Equal(35.0, written);
    }

    [Fact]
    public void WritableFactory_PreservesTheTypedWriter()
    {
        double written = 0;
        var tag = SimulationTag.Create("Machine.Target", () => written, value => written = value);

        tag.Write!(42.5);

        Assert.Equal(typeof(double), tag.DataType);
        Assert.Equal(42.5, tag.Value);
    }

    [Fact]
    public void TagMetadata_IsOptionalAndWriteValidationUsesIt()
    {
        var tag = SimulationTag.Create("Machine.Target", () => 0.0, _ => { }) with
        {
            Unit = "Hz",
            Minimum = 0,
            Maximum = 50,
            Description = "Requested output frequency",
        };

        Assert.Equal("Hz", tag.Unit);
        Assert.Equal(0, tag.Minimum);
        Assert.Equal(50, tag.Maximum);
        Assert.Equal("Requested output frequency", tag.Description);
        Assert.Equal(CommandStatus.Good, MachineCommandValidator.ValidateWrite(tag, 25).Status);
        Assert.Equal(CommandStatus.BadOutOfRange, MachineCommandValidator.ValidateWrite(tag, 51).Status);
    }

    [Fact]
    public void TryWrite_CoercesLosslesslyAndRejectsWrongTypesWithoutThrowing()
    {
        double written = 0;
        var tag = SimulationTag.Create("Machine.Target", () => written, value => written = value);

        MachineCommandResult widened = tag.TryWrite(25);
        MachineCommandResult wrongType = tag.TryWrite("25");
        MachineCommandResult nonFinite = tag.TryWrite(double.PositiveInfinity);

        Assert.Equal(CommandStatus.Good, widened.Status);
        Assert.Equal(25.0, written);
        Assert.Equal(CommandStatus.BadInvalidArgument, wrongType.Status);
        Assert.Equal(CommandStatus.BadInvalidArgument, nonFinite.Status);
    }
}
