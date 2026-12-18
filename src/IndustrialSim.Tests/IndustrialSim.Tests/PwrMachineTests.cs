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
        Assert.InRange(plant.Number("Core.FuelTemperature"), 285.0, 320.0); // hot standby: the steam dump holds the secondary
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

    [Fact]
    public void PlantStartsInASteadyStateWithTheNominalValues()
    {
        using var plant = new Plant();
        plant.Run(300.0);
        Assert.Equal(15.5, plant.Number("Primary.Pressure"), 1e-6);
        Assert.Equal(50.0, plant.Number("Primary.PressurizerLevel"), 1e-6);
        Assert.Equal(280.0, plant.Number("Primary.ColdLegTemperature"), 1e-6);
        Assert.Equal(295.0, plant.Number("Core.AverageTemperature"), 1e-6);
        Assert.Equal(5.9, plant.Number("Secondary.SteamPressure"), 1e-6);
        Assert.Equal(50.0, plant.Number("Secondary.SteamGeneratorLevel"), 1e-6);
        Assert.Equal(1.0, plant.Number("Secondary.SteamFlow"), 1e-6);
        Assert.Equal(1.0, plant.Number("Secondary.FeedwaterFlow"), 1e-6);
        Assert.Equal(1122.0, plant.Number("Turbine.ElectricPower"), 1e-3);
    }

    [Fact]
    public void AutomaticRodsMakeThePowerFollowTheLoadAndComeBack()
    {
        using var plant = new Plant();
        plant.Run(5.0);
        Assert.True(plant.Command("AutoRods").IsGood);
        Assert.True(plant.Command("SetLoad", 60.0, "percent").IsGood);
        plant.Run(600.0, 0.1);
        Assert.InRange(plant.Number("Core.NeutronPower"), 0.57, 0.68);
        Assert.InRange(plant.Number("Turbine.ElectricPower"), 600.0, 760.0);
        // the rods hold the average temperature to the program: 285 degC plus 10 K at full valve
        Assert.Equal(291.0, plant.Number("Core.AverageTemperature"), 0.2);
        Assert.Equal("", plant.Text("Machine.ActiveTrip"));
        Assert.True(plant.Number("Rods.Position") < 90.0, "less load, rods further in");

        plant.Command("SetLoad", 100.0, "percent");
        plant.Run(1200.0, 0.1);
        Assert.Equal(1.0, plant.Number("Core.NeutronPower"), 0.01);
        Assert.Equal(1122.0, plant.Number("Turbine.ElectricPower"), 5.0);
        Assert.Equal(90.0, plant.Number("Rods.Position"), 0.5);
    }

    [Fact]
    public void WithManualRodsTheTemperaturesRiseWhenTheLoadFalls()
    {
        using var plant = new Plant();
        plant.Run(5.0);
        plant.Command("SetLoad", 60.0, "percent");
        plant.Run(600.0, 0.1);
        Assert.True(plant.Number("Core.AverageTemperature") > 297.0, "nobody moved the rods, the plant heats up");
        Assert.True(plant.Number("Core.NeutronPower") > 0.7, "the feedback alone does not bring the power down to the load");
    }

    [Fact]
    public void TurbineTripScramsTheReactorAtOnceAndThePlantStaysHot()
    {
        using var plant = new Plant();
        plant.Run(5.0);
        Assert.True(plant.Command("FaultTurbineTrip", 1.0, "severity").IsGood);
        plant.Run(1.0);
        Assert.Equal("TurbineTrip", plant.Text("Machine.ActiveTrip"));
        Assert.Contains("TurbineTripped", plant.Text("Alarms.Active"));
        Assert.Equal(0.0, plant.Number("Turbine.Valve"));
        plant.Run(1800.0, 0.1);
        Assert.InRange(plant.Number("Primary.Pressure"), 14.0, 16.4);
        Assert.InRange(plant.Number("Primary.PressurizerLevel"), 20.0, 80.0);
        Assert.InRange(plant.Number("Secondary.SteamGeneratorLevel"), 45.0, 55.0);
    }

    [Fact]
    public void FeedwaterLossTripsOnLowSteamGeneratorLevelAndTheResetWaitsForTheLevel()
    {
        using var plant = new Plant();
        plant.Run(5.0);
        Assert.True(plant.Command("FaultFeedwaterLoss", 1.0, "severity").IsGood);
        double before = plant.Number("Secondary.SteamGeneratorLevel");
        plant.Run(30.0, 0.1);
        Assert.True(plant.Number("Secondary.SteamGeneratorLevel") < before - 5.0, "the level falls");
        Assert.True(plant.Text("Machine.ActiveTrip") == "", $"trip {plant.Text("Machine.ActiveTrip")}, blocked by {plant.Text("Machine.ResetBlockedBy")}, level {plant.Number("Secondary.SteamGeneratorLevel"):F1}, pressure {plant.Number("Primary.Pressure"):F2}, pzr level {plant.Number("Primary.PressurizerLevel"):F1}");
        for (int i = 0; i < 3000 && plant.Text("Machine.ActiveTrip") == ""; i++) plant.Step(0.1);
        Assert.Equal("LowSteamGeneratorLevel", plant.Text("Machine.ActiveTrip"));
        Assert.InRange(plant.Time, 40.0, 100.0);
        Assert.Contains("Trip.LowSteamGeneratorLevel", plant.Text("Alarms.Active"));

        plant.Run(30.0, 0.1);
        plant.Command("ResetScram");
        plant.Run(0.1);
        Assert.Equal("PassiveCoolingActive", plant.Text("Machine.ResetBlockedBy")); // the low level opened the passive cooling

        plant.Command("ClearFaults");
        plant.Run(900.0, 0.1);
        Assert.True(plant.Number("Secondary.SteamGeneratorLevel") > 45.0, "the controller refills the steam generator");
        plant.Command("ResetPassiveCooling");
        plant.Run(0.1);
        plant.Command("ResetScram");
        plant.Run(0.1);
        Assert.True(plant.Text("Machine.ActiveTrip") == "", $"trip {plant.Text("Machine.ActiveTrip")}, blocked by {plant.Text("Machine.ResetBlockedBy")}, level {plant.Number("Secondary.SteamGeneratorLevel"):F1}, pressure {plant.Number("Primary.Pressure"):F2}, pzr level {plant.Number("Primary.PressurizerLevel"):F1}, n {plant.Number("Core.NeutronPower"):E2}");
    }

    [Fact]
    public void LoadIsRangeChecked()
    {
        using var plant = new Plant();
        Assert.False(plant.Command("SetLoad", 120.0, "percent").IsGood);
        Assert.False(plant.Command("SetLoad", -5.0, "percent").IsGood);
    }

    [Fact]
    public void StationBlackoutIsRiddenOutByPassiveCoolingWithoutRecriticality()
    {
        using var plant = new Plant();
        plant.Run(5.0);
        Assert.True(plant.Command("FaultOffsitePowerLoss", 1.0, "severity").IsGood);
        plant.Run(10.0, 0.1);
        Assert.Equal("LowCoolantFlow", plant.Text("Machine.ActiveTrip"));
        Assert.Equal(0.0, plant.Number("Plant.OffsitePower"));
        Assert.Equal(1.0, plant.Number("Passive.Active"));
        Assert.True(plant.Number("Passive.HeatRemoval") > 100.0, "the tank takes the heat without any pump");
        Assert.True(plant.Number("Primary.FlowFraction") < 0.7, "the pumps coast down");
        plant.Run(110.0, 0.1);
        Assert.InRange(plant.Number("Primary.FlowFraction"), 0.01, 0.15); // natural circulation
        Assert.Equal(0.0, plant.Number("Turbine.Valve"));
        Assert.Equal(0.0, plant.Number("Secondary.FeedwaterFlow"));

        double maxNeutronPower = 0.0, maxReactivity = double.MinValue, maxFuel = 0.0;
        for (int i = 0; i < 14400; i++)
        {
            plant.Step(1.0);
            if (plant.Time > 300.0) maxNeutronPower = Math.Max(maxNeutronPower, plant.Number("Core.NeutronPower"));
            maxReactivity = Math.Max(maxReactivity, plant.Number("Core.Reactivity"));
            maxFuel = Math.Max(maxFuel, plant.Number("Core.FuelTemperature"));
        }
        Assert.True(maxNeutronPower < 1.0e-3, "the core stays subcritical while it cools");
        Assert.True(maxReactivity < -1000.0, $"shutdown margin kept, worst {maxReactivity:F0} pcm");
        Assert.True(maxFuel < 450.0);
        Assert.InRange(plant.Number("Core.FuelTemperature"), 90.0, 200.0); // four hours of cooling
        Assert.Equal(100.0, plant.Number("Passive.TankTemperature"), 1e-9); // the tank boils
        Assert.InRange(plant.Number("Passive.TankInventory"), 70.0, 97.0);
        Assert.Contains("PassiveTankBoiling", plant.Text("Alarms.Active"));
        Assert.Equal(-3000.0, plant.Number("Passive.BoronReactivity"), 1e-6);
    }

    [Fact]
    public void ResetNeedsThePassiveCoolingToBeServicedAndPowerToBeBack()
    {
        using var plant = new Plant();
        plant.Run(5.0);
        plant.Command("FaultOffsitePowerLoss", 1.0, "severity");
        plant.Run(600.0, 0.1);
        plant.Command("ClearFaults");
        plant.Run(120.0, 0.1);
        plant.Command("ResetScram");
        plant.Run(0.1);
        Assert.Equal("PassiveCoolingActive", plant.Text("Machine.ResetBlockedBy"));
        Assert.Equal(ScriptedMachineStatus.Running, plant.Machine.Status);

        plant.Command("ResetPassiveCooling");
        plant.Run(0.1);
        Assert.Equal(0.0, plant.Number("Passive.Active"));
        Assert.Equal(100.0, plant.Number("Passive.TankInventory"));
        Assert.Equal(40.0, plant.Number("Passive.TankTemperature"));
        Assert.Equal(0.0, plant.Number("Passive.BoronReactivity"));
        Assert.Equal(295.0, plant.Number("Core.AverageTemperature"), 1.0); // hot standby
        plant.Command("ResetScram");
        plant.Run(0.1);
        Assert.Equal("", plant.Text("Machine.ActiveTrip"));
        Assert.Equal("", plant.Text("Machine.ResetBlockedBy"));
    }

    [Fact]
    public void PassiveServiceIsRefusedWhileOffsitePowerIsLostOrTheReactorRuns()
    {
        using var plant = new Plant();
        plant.Run(5.0);
        plant.Command("ResetPassiveCooling");
        plant.Run(0.1);
        Assert.Equal("ReactorNotShutDown", plant.Text("Machine.ResetBlockedBy"));
        plant.Command("FaultOffsitePowerLoss", 1.0, "severity");
        plant.Run(600.0, 0.1);
        plant.Command("ResetPassiveCooling");
        plant.Run(0.1);
        Assert.Equal("OffsitePowerLost", plant.Text("Machine.ResetBlockedBy"));
        Assert.Equal(1.0, plant.Number("Passive.Active"));
        Assert.Equal(ScriptedMachineStatus.Running, plant.Machine.Status);
    }

    [Fact]
    public void FeedwaterLossAlsoOpensThePassiveCooling()
    {
        using var plant = new Plant();
        plant.Run(5.0);
        plant.Command("FaultFeedwaterLoss", 1.0, "severity");
        for (int i = 0; i < 3000 && plant.Text("Machine.ActiveTrip") == ""; i++) plant.Step(0.1);
        Assert.Equal("LowSteamGeneratorLevel", plant.Text("Machine.ActiveTrip"));
        plant.Run(30.0, 0.1);
        Assert.Equal(1.0, plant.Number("Passive.Active"));
        plant.Run(1800.0, 0.1);
        Assert.True(plant.Number("Core.CoolantTemperature") < 250.0, "the decay heat has a sink");
        Assert.True(plant.Number("Primary.Pressure") < 16.4, "no pressure runaway");
    }

    [Fact]
    public void ManualPassiveCoolingScramsAndOpensTheTank()
    {
        using var plant = new Plant();
        plant.Run(5.0);
        Assert.True(plant.Command("ActivatePassiveCooling").IsGood);
        plant.Run(5.0, 0.1);
        Assert.Equal(1.0, plant.Number("Machine.Scrammed"));
        Assert.Equal(1.0, plant.Number("Passive.Active"));
        Assert.True(plant.Number("Passive.HeatRemoval") > 0.0);
    }

    [Theory]
    [InlineData("scram-decay-heat", 120.0)]
    [InlineData("rod-withdrawal", 200.0)]
    [InlineData("power-step", 90.0)]
    [InlineData("load-follow", 900.0)]
    [InlineData("turbine-trip", 200.0)]
    [InlineData("feedwater-loss", 600.0)]
    [InlineData("station-blackout", 1200.0)]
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
