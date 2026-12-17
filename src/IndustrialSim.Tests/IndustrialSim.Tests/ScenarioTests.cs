using System.Globalization;
using System.Runtime.CompilerServices;
using SimHostLib;
using SimScriptingLib;
using Xunit;
using Xunit.Abstractions;

namespace IndustrialSim.Tests;

public sealed class ScenarioTests(ITestOutputHelper output)
{
    private const double Dt = 0.01;

    private sealed record Sample(double Time, string Trip, string Faults, double Speed, double Current, double Bus);

    private static string Ops([CallerFilePath] string source = "")
    {
        for (DirectoryInfo? d = new(Path.GetDirectoryName(source)!); d is not null; d = d.Parent)
            if (Directory.Exists(Path.Combine(d.FullName, "ops", "scenarios"))) return Path.Combine(d.FullName, "ops");
        throw new DirectoryNotFoundException("ops");
    }

    private static Scenario Shipped(string name) => Scenario.Load(Path.Combine(Ops(), "scenarios", "conveyor", name + ".json"));

    private List<Sample> Play(Scenario scenario, double seconds)
    {
        using var machine = new ScriptedMachine(Ops(), "conveyor", Options);
        var player = new ScenarioPlayer(scenario, machine);
        var tags = machine.Tags.ToDictionary(t => t.Path);
        double Number(string path) => Convert.ToDouble(tags[path].Value, CultureInfo.InvariantCulture);
        var samples = new List<Sample>();
        for (int step = 0; step < (int)Math.Round(seconds / Dt); step++)
        {
            player.ApplyDue(machine.SimulationTime);
            machine.Step(Dt);
            Assert.Null(machine.Error);
            samples.Add(new(machine.SimulationTime, (string)tags["Machine.ActiveTrip"].Value!, (string)tags["Faults.Active"].Value!,
                Number("Segments.Segment0.Motor.SpeedRpm"), Number("Segments.Segment0.Motor.PhaseCurrent"),
                Number("Segments.Segment0.Vfd.BusVoltage")));
        }
        Assert.All(player.Log, step => Assert.True(step.Result.IsGood, step.Result.Message));
        foreach (var s in samples.Where((_, i) => i % 200 == 199))
            output.WriteLine($"{s.Time,6:F1} trip={s.Trip,-12} rpm={s.Speed,7:F1} A={s.Current,6:F2} bus={s.Bus,6:F0} {s.Faults}");
        return samples;
    }

    private static readonly Dictionary<string, object?> Options = Defaults();

    private static Dictionary<string, object?> Defaults()
    {
        var o = new ConveyorOptions();
        return new()
        {
            ["segmentCount"] = (double)o.SegmentCount, ["lengthMeters"] = o.LengthMeters,
            ["targetFrequencyHz"] = o.TargetFrequencyHz, ["packageSpawnPeriodSeconds"] = o.PackageSpawnPeriodSeconds,
            ["packageMassKg"] = o.PackageMassKg, ["pulleyRadiusMeters"] = o.PulleyRadiusMeters,
            ["gearRatio"] = o.GearRatio, ["mechanicalEfficiency"] = o.MechanicalEfficiency,
            ["rollingCoefficient"] = o.RollingCoefficient, ["vfdDecelHzPerSecond"] = o.VfdDecelHzPerSecond,
            ["vfdBrakingResistorOhms"] = o.VfdBrakingResistorOhms,
        };
    }

    private static Sample At(List<Sample> samples, double time) => samples.First(s => s.Time >= time - 1e-6);

    [Fact]
    public void TheSagIsRiddenThroughAndTheDeepDipTrips()
    {
        var run = Play(Shipped("voltage-sag"), 35);
        Assert.Equal("", At(run, 15).Trip);
        Assert.Equal("UnderVoltage", At(run, 24).Trip);
        Assert.Equal("", At(run, 30).Trip);
        Assert.True(At(run, 34).Speed > 100);
    }

    [Fact]
    public void WornBearingsRaiseTheCurrentWithoutATrip()
    {
        var run = Play(Shipped("bearing-wear"), 110);
        Assert.True(At(run, 109).Current > At(run, 19).Current);
        Assert.All(run, s => Assert.Equal("", s.Trip));
    }

    [Fact]
    public void AJamStallsTheMotorAndItRecovers()
    {
        var run = Play(Shipped("load-jam"), 35);
        Assert.True(At(run, 24).Speed < At(run, 14).Speed / 2);
        Assert.Equal("LoadJam@0", At(run, 24).Faults);
        Assert.True(At(run, 34).Speed > At(run, 14).Speed * 0.9);
    }

    [Fact]
    public void AResetWithTheGroundFaultStillThereTripsAgain()
    {
        var run = Play(Shipped("ground-fault"), 22);
        Assert.Equal("GroundFault", At(run, 11).Trip);
        Assert.Equal("GroundFault", At(run, 15).Trip);
        Assert.Equal("", At(run, 21).Trip);
    }

    [Fact]
    public void ALostPhaseTrips()
    {
        var run = Play(Shipped("phase-loss"), 22);
        Assert.Equal("PhaseLoss", At(run, 14).Trip);
        Assert.Equal("", At(run, 21).Trip);
    }

    [Fact]
    public void TheHardStopRunsToTheEnd()
    {
        var run = Play(Shipped("hard-stop"), 45);
        Assert.True(At(run, 19).Speed > 1000);
        Assert.Equal(0, At(run, 34).Speed);
        Assert.Equal(0, At(run, 34).Current);
        Assert.True(At(run, 44).Speed > 100);
    }

    [Theory]
    [InlineData("load-jam", 24, "MotorStalled.Segment0 MotorCurrentHigh.Segment0")]
    [InlineData("bearing-wear", 109, "MotorCurrentHigh.Segment0")]
    [InlineData("voltage-sag", 24, "Trip.UnderVoltage")]
    [InlineData("phase-loss", 14, "Trip.PhaseLoss")]
    [InlineData("ground-fault", 11, "Trip.GroundFault")]
    public void TheScenarioRaisesItsAlarms(string name, double time, string expected)
    {
        using var machine = new ScriptedMachine(Ops(), "conveyor", Options);
        var player = new ScenarioPlayer(Shipped(name), machine);
        while (machine.SimulationTime < time) { player.ApplyDue(machine.SimulationTime); machine.Step(Dt); }
        Assert.Null(machine.Error);
        Assert.Equal(expected.Split(' ').Order(), machine.ActiveAlarms.Order());
        Assert.All(machine.ActiveAlarms, a => Assert.Contains(machine.Alarms, d => d.Name == a));
    }

    [Fact]
    public void NormalRunningRaisesNoAlarm()
    {
        using var machine = new ScriptedMachine(Ops(), "conveyor", Options);
        for (int i = 0; i < 3000; i++)
        {
            machine.Step(Dt);
            Assert.Empty(machine.ActiveAlarms);
        }
    }

    [Fact]
    public void TheSameSeedGivesTheSameShiftAndTheSameRun()
    {
        Scenario first = Shipped("shift"), second = Shipped("shift");
        Assert.Equal(first.Events.Select(e => $"{e.At} {e}"), second.Events.Select(e => $"{e.At} {e}"));
        Assert.True(first.Events.Count >= 9);
        Assert.Equal(Play(first, 150), Play(second, 150));
    }

    [Theory]
    [InlineData("""{"events":[{"at":1,"command":"Explode"}]}""", "unknown command")]
    [InlineData("""{"events":[{"at":1,"command":"FaultLoadJam","arguments":{"segment":9,"severity":1}}]}""", "FaultLoadJam")]
    [InlineData("""{"events":[{"at":1,"command":"FaultUnderVoltage","arguments":{"severity":2}}]}""", "FaultUnderVoltage")]
    [InlineData("""{"machine":"Water","events":[{"at":1,"command":"Start"}]}""", "not Conveyor")]
    public void AMistakeInTheFileIsReportedBeforeTheRun(string json, string expected)
    {
        using var machine = new ScriptedMachine(Ops(), "conveyor", Options);
        var error = Assert.Throws<InvalidOperationException>(() => new ScenarioPlayer(Scenario.Parse(json), machine));
        Assert.Contains(expected, error.Message);
    }

    [Fact]
    public async Task TheHostPlaysTheScenario()
    {
        var registry = new MachineRegistry(Ops(), scriptedFactory: folder => new ScriptedMachine(Ops(), folder, Options));
        await using var host = new SimulationHost(registry, [], [], "Conveyor", speedFactor: 100);
        host.Scenario = Scenario.Parse("""{"events":[{"at":0.05,"command":"FaultLoadJam","arguments":{"segment":0,"severity":1}}]}""");
        await host.StartAsync();
        for (int i = 0; i < 500 && host.ScenarioLog.Count == 0; i++) await Task.Delay(20);
        await Task.Delay(100);
        await host.StopAsync();
        Assert.True(Assert.Single(host.ScenarioLog).Result.IsGood);
        Assert.Equal("LoadJam@0", host.Snapshot.Values["Faults.Active"]);
    }
}
