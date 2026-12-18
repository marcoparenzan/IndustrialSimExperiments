using System.Globalization;
using System.Runtime.CompilerServices;
using IndustrialSimLib;
using SimHostLib;
using SimScriptingLib;
using Xunit;

namespace IndustrialSim.Tests;

/// <summary>
/// The PWR core is a teaching model with no real plant behind it, so there are no recorded traces to compare with.
/// The tests check physical properties: a steady state that holds, an energy balance, the shape of the decay heat,
/// the sign of the feedback, agreement between two step sizes, and the behaviour of the trips.
/// </summary>
public sealed class PwrMachineTests
{
    private const double NominalWatts = 3400.0e6;

    private static string Ops([CallerFilePath] string source = "")
    {
        for (DirectoryInfo? d = new(Path.GetDirectoryName(source)!); d is not null; d = d.Parent)
            if (Directory.Exists(Path.Combine(d.FullName, "ops", "machines", "pwr"))) return Path.Combine(d.FullName, "ops");
        throw new DirectoryNotFoundException("ops");
    }

    private sealed class Plant : IDisposable
    {
        private readonly ScriptedMachine machine = new(Ops(), "pwr");
        private readonly Dictionary<string, SimulationTag> tags;

        public Plant() => tags = machine.Tags.ToDictionary(t => t.Path);

        public ScriptedMachine Machine => machine;
        public double Number(string path) => Convert.ToDouble(tags[path].Value, CultureInfo.InvariantCulture);
        public string Text(string path) => (string)tags[path].Value!;
        public double Time => machine.SimulationTime;
        public double ThermalFraction => Number("Core.ThermalPower") * 1.0e6 / NominalWatts;

        public void Run(double seconds, double dt = 0.01)
        {
            int steps = (int)Math.Round(seconds / dt);
            for (int i = 0; i < steps; i++) Step(dt);
        }

        public void Step(double dt)
        {
            machine.Step(dt);
            Assert.Null(machine.Error);
        }

        public MachineCommandResult Command(string name, double? value = null, string argument = "position") =>
            machine.ExecuteCommand(name, value is null
                ? new Dictionary<string, object?>()
                : new Dictionary<string, object?> { [argument] = value.Value });

        public void Dispose() => machine.Dispose();
    }

    [Fact]
    public void SteadyStateHoldsAndBalancesEnergy()
    {
        using var plant = new Plant();
        plant.Run(300.0);
        Assert.Equal(1.0, plant.Number("Core.NeutronPower"), 1e-9);
        Assert.Equal(610.0, plant.Number("Core.FuelTemperature"), 1e-6);
        Assert.Equal(310.0, plant.Number("Core.CoolantTemperature"), 1e-6);
        Assert.Equal(0.0, plant.Number("Core.Reactivity"), 1e-6);
        Assert.Equal("", plant.Text("Machine.ActiveTrip"));
        Assert.Equal("", plant.Text("Alarms.Active"));
        // energy balance: the heat leaving with the coolant is the thermal power (30 K rise, flow = power / 30 K)
        double removed = NominalWatts / 30.0 * (plant.Number("Core.CoolantTemperature") - 280.0);
        Assert.Equal(1.0, plant.Number("Core.ThermalPower") * 1.0e6 / removed, 1e-6);
    }

    [Fact]
    public void ScramDropsNeutronPowerAndLeavesDecayHeat()
    {
        using var plant = new Plant();
        plant.Run(20.0);
        Assert.True(plant.Command("Scram").IsGood);
        plant.Run(1.0);
        Assert.True(plant.Number("Core.NeutronPower") < 0.3, "neutron power falls within a second or two of the rods dropping");
        Assert.Equal(1.0, plant.Number("Machine.Scrammed"));
        Assert.Equal("ManualScram", plant.Text("Machine.ActiveTrip"));
        plant.Run(29.0);
        Assert.InRange(plant.ThermalFraction, 0.05, 0.10);
        plant.Run(570.0, 0.1);
        Assert.True(plant.Number("Core.NeutronPower") < 1.0e-4);
        // decay heat falls slowly: about one percent an hour after the scram
        plant.Run(3000.0, 0.1);
        Assert.InRange(plant.ThermalFraction, 0.010, 0.016);
        Assert.True(plant.Number("Core.FuelTemperature") < 300.0, "the cooling keeps running, so the fuel cools down");
    }

    [Fact]
    public void TemperatureFeedbackIsNegativeAndLimitsAPowerRise()
    {
        using var plant = new Plant();
        plant.Run(5.0);
        Assert.True(plant.Command("SetRodTarget", 91.0).IsGood);
        plant.Run(5.0);
        double early = plant.Number("Core.Reactivity");
        Assert.True(early > 0.0, "withdrawing the rods adds reactivity");
        plant.Run(120.0);
        Assert.True(plant.Number("Core.NeutronPower") > 1.01, "the power rises");
        Assert.True(plant.Number("Core.NeutronPower") < 1.09, "and settles below the trip");
        Assert.True(plant.Number("Core.Reactivity") < early, "the heating takes the reactivity back");
        Assert.InRange(plant.Number("Core.Reactivity"), -5.0, 5.0);
        Assert.True(plant.Number("Core.FuelTemperature") > 610.0);
        Assert.True(plant.Number("Core.CoolantTemperature") > 310.0);
    }

    [Fact]
    public void ResultDoesNotDependOnTheStepSize()
    {
        double[] Final(double dt)
        {
            using var plant = new Plant();
            plant.Run(5.0, dt);
            plant.Command("SetRodTarget", 91.0);
            plant.Run(60.0, dt);
            return [plant.Number("Core.NeutronPower"), plant.Number("Core.FuelTemperature"), plant.Number("Core.CoolantTemperature")];
        }
        double[] coarse = Final(0.1);
        double[] fine = Final(0.01);
        for (int i = 0; i < coarse.Length; i++)
            Assert.Equal(fine[i], coarse[i], Math.Abs(fine[i]) * 2.0e-3);
    }

    [Fact]
    public void RodWithdrawalTripsOnHighFluxAndTheResetWaitsForTheFaultToBeCleared()
    {
        using var plant = new Plant();
        plant.Run(5.0);
        Assert.True(plant.Command("FaultRodWithdrawal", 1.0, "severity").IsGood);
        for (int i = 0; i < 6000 && plant.Text("Machine.ActiveTrip") == ""; i++) plant.Step(0.01);
        Assert.Equal("HighFlux", plant.Text("Machine.ActiveTrip"));
        Assert.Contains("Trip.HighFlux", plant.Text("Alarms.Active"));
        plant.Run(120.0, 0.1);
        Assert.True(plant.Number("Core.NeutronPower") < 0.05);

        plant.Command("ResetScram");
        plant.Run(0.01);
        Assert.Equal("HighFlux", plant.Text("Machine.ActiveTrip"));
        Assert.Equal("RodFaultActive", plant.Text("Machine.ResetBlockedBy"));

        plant.Command("ClearFaults");
        plant.Command("ResetScram");
        plant.Run(0.01);
        Assert.Equal("", plant.Text("Machine.ActiveTrip"));
        Assert.Equal("", plant.Text("Machine.ResetBlockedBy"));
        Assert.Equal("", plant.Text("Faults.Active"));
    }

    [Fact]
    public void ResetIsRefusedWhileNeutronPowerIsHighAndTheMachineKeepsRunning()
    {
        using var plant = new Plant();
        plant.Run(5.0);
        plant.Command("Scram");
        plant.Run(0.02);
        plant.Command("ResetScram");
        plant.Run(0.01);
        Assert.Equal("NeutronPowerNotLow", plant.Text("Machine.ResetBlockedBy"));
        Assert.Equal("ManualScram", plant.Text("Machine.ActiveTrip"));
        Assert.Equal(ScriptedMachineStatus.Running, plant.Machine.Status);
    }

    [Fact]
    public void RodPositionIsRangeChecked()
    {
        using var plant = new Plant();
        Assert.False(plant.Command("SetRodTarget", 150.0).IsGood);
        Assert.False(plant.Command("SetRodTarget", -1.0).IsGood);
        Assert.True(plant.Command("SetRodTarget", 90.0).IsGood);
    }

    [Theory]
    [InlineData("scram-decay-heat", 120.0)]
    [InlineData("rod-withdrawal", 200.0)]
    [InlineData("power-step", 90.0)]
    public void ShippedScenariosPlayWithoutErrors(string name, double seconds)
    {
        using var machine = new ScriptedMachine(Ops(), "pwr");
        var scenario = Scenario.Load(Path.Combine(Ops(), "scenarios", "pwr", name + ".json"));
        var player = new ScenarioPlayer(scenario, machine);
        for (int i = 0; i < (int)Math.Round(seconds / 0.05); i++)
        {
            player.ApplyDue(machine.SimulationTime);
            machine.Step(0.05);
            Assert.Null(machine.Error);
        }
        Assert.NotEmpty(player.Log);
        Assert.All(player.Log, step => Assert.True(step.Result.IsGood, step.Result.Message));
    }
}
