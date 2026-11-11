using SimulationLib;
using SimHostLib;
using SimScriptingLib;
namespace IndustrialSim.Tests;
public sealed class SimMachineSelectionTests
{
    [Fact]
    public void ConveyorSelectsScriptedMachineAndRemovedOracleAliasFailsClearly()
    {
        var options=new ConveyorOptions{SegmentCount=1};
        using var machine=Assert.IsType<ScriptedMachine>(SimulationMachineFactory.Create("Conveyor",ConveyorScriptContractTests.OpsRoot(),options));
        Assert.Equal("Conveyor",machine.Name);
        Assert.Throws<InvalidOperationException>(()=>SimulationMachineFactory.Create("ConveyorCs",ConveyorScriptContractTests.OpsRoot(),options));
        Assert.Throws<InvalidOperationException>(()=>SimulationMachineFactory.Create("ConveyorPySharp",ConveyorScriptContractTests.OpsRoot(),options));
    }
}
