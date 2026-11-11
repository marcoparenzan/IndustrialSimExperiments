using ConveyorSimLib;
using ForgeSimulationLib;
using ForgeScriptingLib;

namespace IndustrialSim.Tests;

public sealed class ForgeSimMachineSelectionTests
{
    [Fact]
    public void ConveyorSelectsScriptedMachineAndConveyorCsPreservesTheOracle()
    {
        var options = new ConveyorOptions { SegmentCount = 1 };
        using var scripted = Assert.IsType<ScriptedMachine>(
            SimulationMachineFactory.Create("Conveyor", ConveyorScriptContractTests.OpsRoot(), options));
        var csharp = Assert.IsType<ConveyorMachine>(
            SimulationMachineFactory.Create("ConveyorCs", ConveyorScriptContractTests.OpsRoot(), options));

        Assert.Equal("Conveyor", scripted.Name);
        Assert.Equal("Conveyor", csharp.Name);
        Assert.Throws<InvalidOperationException>(() =>
            SimulationMachineFactory.Create("ConveyorPySharp", ConveyorScriptContractTests.OpsRoot(), options));
    }
}
