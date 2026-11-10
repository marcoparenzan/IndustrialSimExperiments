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
}
