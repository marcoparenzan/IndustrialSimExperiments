using System.Globalization;
using System.Runtime.CompilerServices;
using SimHostLib;
using SimScriptingLib;
using SimScreensLib;
using Xunit;
using Xunit.Abstractions;

namespace IndustrialSim.Tests;

/// <summary>The cold store and the photovoltaic plant, seen through the data they export.</summary>
public sealed class PlantMachineTests(ITestOutputHelper output)
{
    private static string Ops([CallerFilePath] string source = "")
    {
        for (DirectoryInfo? d = new(Path.GetDirectoryName(source)!); d is not null; d = d.Parent)
            if (Directory.Exists(Path.Combine(d.FullName, "ops", "scenarios"))) return Path.Combine(d.FullName, "ops");
        throw new DirectoryNotFoundException("ops");
    }

    private sealed record Table(string[] Columns, List<string[]> Rows)
    {
        public double Number(int row, string column) => double.Parse(Text(row, column), CultureInfo.InvariantCulture);
        public string Text(int row, string column) => Rows[row][Array.IndexOf(Columns, column)];
        public IEnumerable<double> All(string column, int from, int to) => Enumerable.Range(from, to - from).Select(r => Number(r, column));
    }

    private static Scenario Load(string machine, string scenario) =>
        Scenario.Load(Path.Combine(Ops(), "scenarios", machine, scenario + ".json"));

    private Table Export(string machine, string? scenario, double hours, double everySeconds)
    {
        using var scripted = new ScriptedMachine(Ops(), machine);
        var writer = new StringWriter();
        DataExport.Write(scripted, writer, hours, everySeconds, scenario is null ? null : Load(machine, scenario));
        string[] lines = writer.ToString().TrimEnd('\n').Split('\n');
        var table = new Table(lines[0].Split(','), lines.Skip(1).Select(l => l.Split(',')).ToList());
        output.WriteLine($"{machine}/{scenario}: {table.Rows.Count} rows, last {lines[^1]}");
        return table;
    }

    private static HashSet<string> Alarms(string machine, string? scenario, double plantMinutes)
    {
        using var scripted = new ScriptedMachine(Ops(), machine);
        var player = scenario is null ? null : new ScenarioPlayer(Load(machine, scenario), scripted);
        var seen = new HashSet<string>();
        while (scripted.SimulationTime < plantMinutes)
        {
            player?.ApplyDue(scripted.SimulationTime);
            scripted.Step(1);
            Assert.Null(scripted.Error);
            seen.UnionWith(scripted.ActiveAlarms);
        }
        Assert.All(seen, a => Assert.Contains(scripted.Alarms, d => d.Name == a));
        return seen;
    }

    [Fact]
    public void AHealthyColdStoreStaysBelowTheThreshold()
    {
        Table data = Export("coldroom", null, 48, 60);
        Assert.Equal(2880, data.Rows.Count);
        Assert.Equal("2026-09-14T00:00:00", data.Text(0, "timestamp"));
        Assert.Equal("2026-09-15T00:00:00", data.Text(1440, "timestamp"));
        Assert.InRange(data.All("temp_cella_c", 0, 2880).Max(), 2.4, 3.8);
        Assert.InRange(data.All("temp_cella_c", 0, 2880).Min(), 1.0, 1.6);
        Assert.Contains(1.0, data.All("sbrinamento", 0, 1440));
        Assert.Contains(1.0, data.All("porta_aperta", 480, 1080));
    }

    [Theory]
    [InlineData("coldroom", 7 * 1440)]
    [InlineData("solar", 14 * 1440)]
    public void AHealthyPlantRaisesNoAlarm(string machine, double plantMinutes) =>
        Assert.Empty(Alarms(machine, null, plantMinutes));

    [Fact]
    public void TheDoorLeftOpenBreaksTheColdChain()
    {
        Table data = Export("coldroom", "door-left-open", 24, 60);
        Assert.True(data.All("temp_cella_c", 840, 900).Max() > 4);
        Assert.True(data.All("temp_cella_c", 960, 1100).Max() < 4);
        HashSet<string> alarms = Alarms("coldroom", "door-left-open", 1000);
        Assert.Contains("DoorOpenLong", alarms);
        Assert.Contains("TemperatureHigh", alarms);
    }

    [Fact]
    public void AWornCompressorVibratesAndThenTrips()
    {
        Table data = Export("coldroom", "compressor-wear", 144, 60);
        Assert.True(data.All("vibrazione_mm_s", 0, 2880).Max() < 3.5);
        Assert.True(data.All("vibrazione_mm_s", 5760, 7200).Max() > 3.5);
        int trip = data.Rows.FindIndex(r => r[^1] == "CompressorOverload");
        output.WriteLine($"trip at minute {trip}");
        Assert.InRange(trip, 5760, 8640);
        HashSet<string> alarms = Alarms("coldroom", "compressor-wear", 8640);
        Assert.Contains("VibrationHigh", alarms);
        Assert.Contains("Trip.CompressorOverload", alarms);
    }

    [Fact]
    public void ALeakLowersThePressureAndWarmsTheChamber()
    {
        HashSet<string> alarms = Alarms("coldroom", "refrigerant-leak", 4000);
        Assert.Contains("SuctionPressureLow", alarms);
        Assert.Contains("TemperatureHigh", alarms);
    }

    [Fact]
    public void EightWeeksOfPhotovoltaicDataShowTheFault()
    {
        Table data = Export("solar", "eight-weeks", 56 * 24, 3600);
        Assert.Equal(1344, data.Rows.Count);
        Assert.Equal("2026-07-27T00:00:00", data.Text(0, "timestamp"));
        Assert.Equal(0, data.Number(0, "potenza_ac_kw"));
        Assert.InRange(data.All("potenza_ac_kw", 0, 1344).Max(), 500, 600);
        Assert.InRange(data.All("stato_inverter", 0, 1344).Count(s => s == 0), 4, 6);
        Assert.Equal(1, data.Number(1343, "stato_inverter"));
    }

    [Fact]
    public void LostStringsAreUnderperformance() =>
        Assert.Contains("Underperformance", Alarms("solar", "string-loss", 4000));

    [Fact]
    public void TheSameRunGivesTheSameData()
    {
        Assert.Equal(Export("solar", null, 48, 3600).Rows, Export("solar", null, 48, 3600).Rows);
        Assert.Equal(Export("coldroom", null, 6, 60).Rows, Export("coldroom", null, 6, 60).Rows);
    }

    [Theory]
    [InlineData("coldroom")]
    [InlineData("solar")]
    public void TheScreenShowsOnlyTagsAndCommandsThatExist(string machine)
    {
        using var scripted = new ScriptedMachine(Ops(), machine);
        ScreenDefinition screen = Assert.Single(ScreenCatalog.ForMachine(Ops(), machine).Screens);
        Assert.All(screen.Labels, label => Assert.Contains(scripted.Tags, t => t.Path == label.Node));
        Assert.All(screen.Commands, command => Assert.Contains(scripted.Commands, c => c.Name == command.Method));
    }
}
