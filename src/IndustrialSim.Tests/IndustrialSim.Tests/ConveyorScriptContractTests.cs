using SimScriptingLib;
using IndustrialSimLib;
using System.Runtime.CompilerServices;

namespace IndustrialSim.Tests;

public sealed class ConveyorScriptContractTests
{
    [Fact]
    public void FinalScripts_UseNamedContractsWithoutPositionalStateOrModelConstantsInPhases()
    {
        string root = OpsRoot();
        foreach (string path in Directory.GetFiles(root, "*.m", SearchOption.AllDirectories))
        {
            string text = File.ReadAllText(path);
            Assert.DoesNotMatch(@"\b(?:state|settings|inputs|outputs|segment|vfd|motor|supply)\s*\(\s*\d+", text);
            Assert.Contains("settings", text, StringComparison.Ordinal);
            Assert.Contains("state", text, StringComparison.Ordinal);
        }

        string vfd = File.ReadAllText(Path.Combine(root, "components", "vfd", "vfd.m"));
        Assert.Contains("ratedVoltageLL", vfd);
        Assert.Contains("dcLinkCapacitanceF", vfd);
        Assert.Contains("multiStepFrequencies", vfd);
        Assert.Contains("phases", vfd);
    }

    [Fact]
    public void ConveyorScript_ExposesCompleteTagsCommandsAndWritableTargets()
    {
        using var machine = new ScriptedMachine(OpsRoot(), "conveyor", Options(1));

        string[] requiredTags =
        [
            "Supply.LineLineVoltage", "Supply.Frequency", "Packages.Count", "Packages.Positions", "Packages.Masses",
            "Machine.Running", "Machine.ActiveTrip", "Faults.Active", "Alarms.Active", "Segments.Segment0.Vfd.TargetFrequency",
            "Segments.Segment0.Vfd.OutputFrequency", "Segments.Segment0.Vfd.OutputVoltage",
            "Segments.Segment0.Vfd.BusVoltage", "Segments.Segment0.Vfd.BusVoltageNominal",
            "Segments.Segment0.Vfd.BrakeChopperActive", "Segments.Segment0.Vfd.BrakingPowerW",
            "Segments.Segment0.Vfd.FaultRelay", "Segments.Segment0.Vfd.RunningRelay",
            "Segments.Segment0.Vfd.AnalogOutFrequency", "Segments.Segment0.Vfd.HeatsinkTemp",
            "Segments.Segment0.Motor.SpeedRpm", "Segments.Segment0.Motor.PhaseCurrent",
        ];
        Assert.Equal(requiredTags.Order(), machine.Tags.Select(tag => tag.Path).Order());
        Assert.Equal(["ClearFaults", "FaultBearingWear", "FaultFrequencyDrift", "FaultGroundFault", "FaultLoadJam", "FaultOverVoltage",
            "FaultPhaseLoss", "FaultUnderVoltage", "ResetFault", "SetTargetFrequency", "Start", "Stop"], machine.Commands.Select(command => command.Name).Order());

        SimulationTag target = machine.Tags.Single(tag => tag.Path.EndsWith("TargetFrequency", StringComparison.Ordinal));
        Assert.True(target.IsWritable);
        Assert.Equal("Hz", target.Unit);
        Assert.Equal(0, target.Minimum);
        Assert.Equal(50, target.Maximum);
        Assert.Equal(CommandStatus.Good, target.TryWrite(20).Status);
        Assert.NotEqual(20.0, target.Value);
        machine.Step(0.01);
        Assert.Equal(20.0, target.Value);
        Assert.Equal(ScriptedMachineStatus.Running, machine.Status);
    }

    [Fact]
    public void ConveyorScript_SmokeStepsWithOneAndFiveSegments()
    {
        foreach (int count in new[] { 1, 5 })
        {
            using var machine = new ScriptedMachine(OpsRoot(), "conveyor", Options(count));
            for (int index = 0; index < 25; index++) machine.Step(0.01);

            Assert.Equal(ScriptedMachineStatus.Running, machine.Status);
            Assert.Equal(0.25, machine.SimulationTime, 12);
            Assert.True(Convert.ToInt32(machine.Tags.Single(tag => tag.Path == "Packages.Count").Value) >= 1);
        }
    }

    internal static IReadOnlyDictionary<string, object?> Options(
        int segmentCount,
        double decel = 10,
        double resistor = 0) => new Dictionary<string, object?>
    {
        ["segmentCount"] = segmentCount,
        ["lengthMeters"] = 50.0,
        ["targetFrequencyHz"] = 30.0,
        ["packageSpawnPeriodSeconds"] = 1.0,
        ["packageMassKg"] = 5.0,
        ["pulleyRadiusMeters"] = 0.15,
        ["gearRatio"] = 12.0,
        ["mechanicalEfficiency"] = 0.9,
        ["rollingCoefficient"] = 0.03,
        ["vfdDecelHzPerSecond"] = decel,
        ["vfdBrakingResistorOhms"] = resistor,
    };

    internal static string OpsRoot([CallerFilePath] string sourcePath = "")
    {
        string current = Path.GetDirectoryName(sourcePath)!;
        while (Directory.GetParent(current) is DirectoryInfo parent)
        {
            string candidate = Path.Combine(current, "ops");
            if (Directory.Exists(candidate)) return candidate;
            current = parent.FullName;
        }
        throw new DirectoryNotFoundException("Could not locate the repository ops folder.");
    }
}
