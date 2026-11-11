using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using ForgeScreensLib;
using ForgeScriptingLib;
using IndustrialSimLib;
using Xunit;
using Xunit.Abstractions;

namespace IndustrialSim.Tests;

/// <summary>
/// The oracle compiles PlantNodeManager.Update VERBATIM from the frozen test-only course source.
/// Only UA node storage, notification and locking plumbing are shimmed. No independently
/// reimplemented stepping equation, checked-in golden, course binary or timer race is used.
/// A .NET 11 SDK is required, and missing/unrecognizable course source is a hard failure.
/// </summary>
public sealed class CourseMachineParityTests(ITestOutputHelper output)
{
    private static readonly Lazy<CourseOracle> Oracle = new(() => new CourseOracle());
    private static readonly IReadOnlyDictionary<string, object?> Empty = new Dictionary<string, object?>();

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void BothMachinesMatchActualCourseSteppingForEverySignal(int scenario)
    {
        using var reactor = new ScriptedMachine(OpsRoot(), "reactor");
        using var water = new ScriptedMachine(OpsRoot(), "water");
        bool running = false;
        double target = 60;
        var inputs = new List<OracleInput>();
        for (int tick = 0; tick < 800; tick++)
        {
            if (scenario != 0)
            {
                if (tick is 0 or 180 or 480 or 799) running = true;
                if (tick is 90 or 360 or 650) running = false;
                if (tick == 25) target = scenario == 1 ? 90 : 20;
                if (tick == 95) target = scenario == 1 ? 20 : 90;
                if (tick == 400) target = 47.25;
            }
            inputs.Add(new(running, target));
        }
        IReadOnlyList<OracleRow> expected = Oracle.Value.Trace(inputs);
        AssertInitial(reactor, water);
        bool previousRunning = false;
        double previousTarget = 60;
        for (int tick = 0; tick < inputs.Count; tick++)
        {
            var input = inputs[tick];
            if (input.Running != previousRunning)
            {
                Command(reactor, input.Running ? "Start" : "Stop");
                Command(water, input.Running ? "Start" : "Stop");
            }
            if (input.Target != previousTarget)
            {
                // Exercise both the command and validated writable-tag paths.
                if (tick % 2 == 0) Command(reactor, "ApplyRecipe", new Dictionary<string, object?> { ["Target"] = input.Target });
                else Assert.Equal(CommandStatus.Good, Tag(reactor, "Reactor1.Setpoint").TryWrite(input.Target).Status);
            }
            reactor.Step(0.5);
            water.Step(0.5);
            AssertRow(expected[tick], reactor, water, tick);
            previousRunning = input.Running;
            previousTarget = input.Target;
        }
        output.WriteLine($"Scenario {scenario}: 800 actual C# ticks, every temperature/setpoint/latch/profile and 20 water signals compared.");
    }

    [Fact]
    public void FixedTickClockIsPartitionInvariantAndDoesNotUpdateEarly()
    {
        var expected = Oracle.Value.Trace(Enumerable.Repeat(new OracleInput(true, 60), 100).ToArray());
        using var reactor = new ScriptedMachine(OpsRoot(), "reactor");
        using var water = new ScriptedMachine(OpsRoot(), "water");
        Command(reactor, "Start"); Command(water, "Start");
        reactor.Step(0); water.Step(0);
        Assert.Equal(true, Tag(reactor, "Reactor1.Running").Value);
        AssertNumber(20, Number(reactor, "Reactor1.Temperature"), "zero-dt temperature");
        for (int tick = 0; tick < 100; tick++)
        {
            // Unequal substeps summing to 500 ms, including a zero step.
            foreach (double dt in new[] { 0.01, 0.07, 0.0, 0.19, 0.229 })
            {
                reactor.Step(dt); water.Step(dt);
                if (tick == 0) AssertNumber(20, Number(reactor, "Reactor1.Temperature"), "no early tick");
            }
            reactor.Step(0.001); water.Step(0.001);
            AssertRow(expected[tick], reactor, water, tick);
        }
        using var batchReactor = new ScriptedMachine(OpsRoot(), "reactor");
        using var batchWater = new ScriptedMachine(OpsRoot(), "water");
        Command(batchReactor, "Start"); Command(batchWater, "Start");
        batchReactor.Step(50); batchWater.Step(50);
        AssertRow(expected[^1], batchReactor, batchWater, 99);
    }

    [Theory]
    [InlineData("reactor")]
    [InlineData("water")]
    public void CommandsAreQueuedInOrderAndRepeatedStartIsDocumentedIdempotent(string machineName)
    {
        using var machine = new ScriptedMachine(OpsRoot(), machineName);
        Command(machine, "Start"); Command(machine, "Stop"); Command(machine, "Start");
        Assert.Equal(false, Tag(machine, "Reactor1.Running").Value);
        machine.Step(0);
        Assert.Equal(true, Tag(machine, "Reactor1.Running").Value);
        Command(machine, "Start"); machine.Step(0);
        Assert.Equal(true, Tag(machine, "Reactor1.Running").Value);
        Command(machine, "Stop"); machine.Step(0);
        Assert.Equal(false, Tag(machine, "Reactor1.Running").Value);
        AssertHealthy(machine);
        Assert.Equal(CommandStatus.BadNotSupported, machine.ExecuteCommand("Unknown", Empty).Status);
    }

    [Fact]
    public void TagsCommandsAndValidationMatchPublishedScalarContract()
    {
        using var reactor = new ScriptedMachine(OpsRoot(), "reactor");
        using var water = new ScriptedMachine(OpsRoot(), "water");
        Assert.Equal(new[] { "ApplyRecipe", "LoadRecipe", "Start", "Stop" }, reactor.Commands.Select(c => c.Name).Order());
        Assert.Equal(new[] { "Start", "Stop" }, water.Commands.Select(c => c.Name).Order());
        Assert.Equal(new[] { "Reactor1.Profile", "Reactor1.Running", "Reactor1.Setpoint", "Reactor1.Temperature" }, reactor.Tags.Select(t => t.Path).Order());
        Assert.Equal(21, water.Tags.Count);
        SimulationTag setpoint = Tag(reactor, "Reactor1.Setpoint");
        Assert.Equal(typeof(double), setpoint.DataType);
        Assert.Equal("degC", setpoint.Unit); Assert.Equal(20, setpoint.Minimum); Assert.Equal(90, setpoint.Maximum);
        Assert.True(setpoint.IsWritable);
        var parameter = Assert.Single(reactor.Commands.Single(c => c.Name == "ApplyRecipe").Parameters);
        Assert.Equal("Target", parameter.Name); Assert.Equal(typeof(double), parameter.DataType);
        Assert.Equal("degC", parameter.Unit); Assert.Equal(20, parameter.Minimum); Assert.Equal(90, parameter.Maximum);
        foreach (double invalid in new[] { 19.999, 90.001, double.NaN, double.PositiveInfinity, double.NegativeInfinity })
        {
            var expectedStatus = double.IsFinite(invalid) ? CommandStatus.BadOutOfRange : CommandStatus.BadInvalidArgument;
            Assert.Equal(expectedStatus, setpoint.TryWrite(invalid).Status);
            Assert.Equal(expectedStatus, reactor.ExecuteCommand("ApplyRecipe", new Dictionary<string, object?> { ["Target"] = invalid }).Status);
        }
        Assert.Equal(CommandStatus.BadInvalidArgument, reactor.ExecuteCommand("ApplyRecipe", Empty).Status);
        Assert.Equal(CommandStatus.BadInvalidArgument, reactor.ExecuteCommand("ApplyRecipe", new Dictionary<string, object?> { ["Target"] = "hot" }).Status);
        Assert.Equal(CommandStatus.BadInvalidArgument, reactor.ExecuteCommand("Start", new Dictionary<string, object?> { ["extra"] = 1 }).Status);
        foreach (double endpoint in new[] { 20.0, 90.0 })
        {
            Assert.Equal(CommandStatus.Good, setpoint.TryWrite(endpoint).Status);
            reactor.Step(0); AssertNumber(endpoint, Number(reactor, setpoint.Path), "endpoint accepted");
        }
        // S9b adds a coordinator-writable script Profile; UA remains read-only (WireTests).
        var profile = Tag(reactor, "Reactor1.Profile");
        Assert.True(profile.IsWritable);
        Assert.Equal(CommandStatus.BadInvalidArgument, profile.TryWrite(0.0).Status);
        foreach (SimulationTag tag in reactor.Tags.Concat(water.Tags).Where(t => t.Path != setpoint.Path && t.Path != profile.Path))
        {
            Assert.False(tag.IsWritable);
            Assert.Equal(CommandStatus.BadNotSupported, tag.TryWrite(0.0).Status);
        }
        // Water ranges deliberately unset: the source is additive, not clamped, and declares none.
        foreach (SimulationTag tag in water.Tags.Where(t => t.Path.StartsWith("WaterPlant.", StringComparison.Ordinal)))
        {
            Assert.Equal(typeof(double), tag.DataType); Assert.Null(tag.Minimum); Assert.Null(tag.Maximum);
            Assert.False(string.IsNullOrEmpty(tag.Unit));
        }
        AssertHealthy(reactor); AssertHealthy(water);
    }

    [Theory]
    [InlineData("reactor", -1.0)]
    [InlineData("water", -1.0)]
    [InlineData("reactor", double.NaN)]
    [InlineData("water", double.PositiveInfinity)]
    public void InvalidTimeFaultsWithoutChangingPhysics(string machineName, double dt)
    {
        using var machine = new ScriptedMachine(OpsRoot(), machineName);
        var before = machine.Tags.ToDictionary(t => t.Path, t => t.Value);
        machine.Step(dt);
        Assert.Equal(ScriptedMachineStatus.Faulted, machine.Status);
        Assert.Contains("finite and nonnegative", machine.Error);
        Assert.Equal(0, machine.SimulationTime);
        foreach (var tag in machine.Tags) Assert.Equal(before[tag.Path], tag.Value);
        Assert.Equal(CommandStatus.BadInvalidState, machine.ExecuteCommand("Start", Empty).Status);
    }

    [Theory]
    [InlineData("reactor")]
    [InlineData("water")]
    public void LocalHmiRetainsCourseLabelsCommandsUnitsAndSvg(string name)
    {
        using var machine = new ScriptedMachine(OpsRoot(), name);
        var screen = Assert.Single(ScreenCatalog.ForMachine(OpsRoot(), name).Screens);
        var course = new ScreenCatalog().Screens.Single(s => s.Id == name);
        Assert.Equal(ScreenSources.Local, screen.Source);
        Assert.Equal(course.Labels, screen.Labels);
        Assert.Equal(course.Commands, screen.Commands);
        Assert.Equal($"/hmi-assets/{name}/{name}.svg", screen.Background);
        foreach (var label in screen.Labels)
        {
            SimulationTag tag = Tag(machine, label.Node);
            Assert.Equal(label.Unit == "°C" ? "degC" : label.Unit, tag.Unit ?? "");
            Assert.InRange(label.X, 0, 100); Assert.InRange(label.Y, 0, 100);
        }
        foreach (var command in screen.Commands) Assert.Contains(machine.Commands, c => c.Name == command.Method && c.Parameters.Count == 0);
        var svg = XDocument.Load(Path.Combine(OpsRoot(), "machines", name, "hmi", name + ".svg"));
        Assert.Equal("svg", svg.Root!.Name.LocalName);
        Assert.Equal(File.ReadAllText(Path.Combine(RepositoryRoot(), "src", "ForgeScreensLib", "wwwroot", "screens", name + ".svg")).Replace("\r\n", "\n").Trim(),
            File.ReadAllText(Path.Combine(OpsRoot(), "machines", name, "hmi", name + ".svg")).Replace("\r\n", "\n").Trim());
    }

    [Theory]
    [InlineData("reactor", "'gainPerTick', 0.08", "'gainPerTick', 0.09")]
    [InlineData("reactor", "'ambientC', 20.0", "'ambientC', 21.0")]
    [InlineData("reactor", "'periodSeconds', 0.5", "'periodSeconds', 0.25")]
    [InlineData("water", "'phasePerTick', 0.2", "'phasePerTick', 0.21")]
    [InlineData("water", "'filterAmplitude', 0.3", "'filterAmplitude', 0.03")]
    [InlineData("water", "'signalAmplitude', 0.015", "'signalAmplitude', 0.15")]
    [InlineData("water", "'totalizerPerTick', 30.4", "'totalizerPerTick', 30.0")]
    [InlineData("water", "+ index - 1.0", "+ index")]
    [InlineData("water", "if index >= 13", "if index >= 2")]
    public void ActualCourseOracleDetectsPhysicsMutations(string name, string original, string replacement)
    {
        string temp = Path.Combine(Path.GetTempPath(), "course-mutant-" + Guid.NewGuid().ToString("N"));
        try
        {
            string folder = Path.Combine(temp, "machines", name); Directory.CreateDirectory(folder);
            string script = File.ReadAllText(Path.Combine(OpsRoot(), "machines", name, "machine.m"));
            Assert.Single(Regex.Matches(script, Regex.Escape(original)).Cast<Match>());
            File.WriteAllText(Path.Combine(folder, "machine.m"), script.Replace(original, replacement, StringComparison.Ordinal));
            using var mutant = new ScriptedMachine(temp, name);
            var inputs = Enumerable.Range(0, 16).Select(i => new OracleInput(i < 8, 60)).ToArray();
            var rows = Oracle.Value.Trace(inputs);
            int differences = 0;
            for (int i = 0; i < rows.Count; i++)
            {
                if (i == 0) Command(mutant, "Start");
                if (i == 8) Command(mutant, "Stop");
                mutant.Step(0.5); AssertHealthy(mutant); // an interpreter failure is not a killed physics mutant
                var values = name == "reactor" ? new Dictionary<string, double> { ["Reactor1.Temperature"] = rows[i].Temperature } : rows[i].Water;
                differences += values.Count(pair => Math.Abs(Number(mutant, pair.Key) - pair.Value) > 1e-10);
            }
            Assert.True(differences > 0, $"SURVIVED: {name}: {original} -> {replacement}");
            output.WriteLine($"KILLED {name}: {original} -> {replacement}; {differences} differing samples; script remained healthy.");
        }
        finally { if (Directory.Exists(temp)) Directory.Delete(temp, true); }
    }

    private static void AssertInitial(ScriptedMachine reactor, ScriptedMachine water)
    {
        AssertNumber(20, Number(reactor, "Reactor1.Temperature"), "initial temperature");
        AssertNumber(60, Number(reactor, "Reactor1.Setpoint"), "initial setpoint");
        Assert.Equal(false, Tag(reactor, "Reactor1.Running").Value);
        Assert.Equal(false, Tag(water, "Reactor1.Running").Value);
        foreach (var pair in Oracle.Value.InitialWater) AssertNumber(pair.Value, Number(water, pair.Key), "initial " + pair.Key);
    }
    private static void AssertRow(OracleRow row, ScriptedMachine reactor, ScriptedMachine water, int tick)
    {
        AssertHealthy(reactor); AssertHealthy(water);
        AssertNumber(row.Temperature, Number(reactor, "Reactor1.Temperature"), $"tick {tick} temperature");
        AssertNumber(row.Target, Number(reactor, "Reactor1.Setpoint"), $"tick {tick} target");
        Assert.Equal(row.Running, Tag(reactor, "Reactor1.Running").Value);
        Assert.Equal(row.Running, Tag(water, "Reactor1.Running").Value);
        Assert.Equal(new[] { 20.0, 40.0, 60.0 }, (double[])Tag(reactor, "Reactor1.Profile").Value!);
        foreach (var pair in row.Water) AssertNumber(pair.Value, Number(water, pair.Key), $"tick {tick} {pair.Key}");
    }
    private static void AssertNumber(double expected, double actual, string context) => Assert.True(
        double.IsFinite(actual) && Math.Abs(actual - expected) <= 1e-10,
        $"{context}: expected {expected:R}, actual {actual:R}, error {Math.Abs(actual - expected):R}");
    private static void AssertHealthy(ScriptedMachine machine) => Assert.True(machine.Status == ScriptedMachineStatus.Running, machine.Error);
    private static SimulationTag Tag(ScriptedMachine machine, string path) => machine.Tags.Single(t => t.Path == path);
    private static double Number(ScriptedMachine machine, string path) => Convert.ToDouble(Tag(machine, path).Value, CultureInfo.InvariantCulture);
    private static void Command(ScriptedMachine machine, string name, IReadOnlyDictionary<string, object?>? args = null) =>
        Assert.Equal(CommandStatus.Good, machine.ExecuteCommand(name, args ?? Empty).Status);
    private static string OpsRoot() => Path.Combine(RepositoryRoot(), "ops");
    private static string RepositoryRoot([CallerFilePath] string file = "") => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(file)!, "..", ".."));
    private sealed record OracleInput(bool Running, double Target);
    private sealed record OracleRow(double Temperature, double Target, bool Running, Dictionary<string, double> Water);

    private sealed class CourseOracle
    {
        private readonly string folder = Path.Combine(Path.GetTempPath(), "course-oracle-" + Guid.NewGuid().ToString("N"));
        private readonly string dll;
        public Dictionary<string, double> InitialWater { get; }
        public CourseOracle()
        {
            string source = File.ReadAllText(Path.Combine(RepositoryRoot(), "src", "IndustrialSim.Tests", "Fixtures", "LegacyPlantNodeManager.cs.txt"));
            string update = ExtractMethod(source, "private void Update(object? state)");
            int begin = source.IndexOf("foreach (var (name, initial)", StringComparison.Ordinal);
            int end = source.IndexOf("}) waterSignals.Add", begin, StringComparison.Ordinal);
            Assert.True(begin >= 0 && end > begin, "Course water initialization contract changed; update oracle extraction explicitly.");
            var pairs = Regex.Matches(source[begin..end], "\\(\"(?<name>[^\"]+)\", (?<value>[0-9.]+)\\)");
            Assert.Equal(20, pairs.Count);
            InitialWater = pairs.ToDictionary(m => "WaterPlant." + m.Groups["name"].Value, m => double.Parse(m.Groups["value"].Value, CultureInfo.InvariantCulture));
            string defaults = string.Join("\n", pairs.Select(m => $"waterSignals.Add(new Signal(\"{m.Groups["name"].Value}\", {m.Groups["value"].Value}d));"));
            // Initialization is also taken from the real course source, not from the scripts.
            string Initial(string field, string name) => Regex.Match(source, $"{field} = Variable\\(reactor, \"Reactor1.{name}\", \"{name}\", DataTypeIds.\\w+, (?<value>[^,)]+)").Groups["value"].Value;
            string fixture = $$"""
                using System.Text.Json;
                public sealed record Input(bool Running, double Target);
                public sealed record Browse(string Name);
                public sealed class Signal(string name, object value) { public Browse BrowseName = new(name); public object Value = value; }
                public sealed class Fixture
                {
                    private readonly object Lock = new();
                    private long tick;
                    private readonly Signal temperature = new("Temperature", (double)({{Initial("temperature", "Temperature")}}));
                    private readonly Signal setpoint = new("Setpoint", (double)({{Initial("setpoint", "Setpoint")}}));
                    private readonly Signal running = new("Running", {{Initial("running", "Running")}});
                    private readonly List<Signal> waterSignals = [];
                    private void Set(Signal node, object value) => node.Value = value;
                    private void Emit(string message, ushort severity) { }
                    {{update}}
                    public Fixture() { {{defaults}} }
                    public static void Main(string[] args)
                    {
                        var fixture = new Fixture();
                        var inputs = JsonSerializer.Deserialize<Input[]>(File.ReadAllText(args[0]))!;
                        var rows = new List<object>();
                        foreach (var input in inputs)
                        {
                            fixture.running.Value = input.Running; fixture.setpoint.Value = input.Target;
                            fixture.Update(null);
                            rows.Add(new { Temperature = (double)fixture.temperature.Value, Target = (double)fixture.setpoint.Value,
                                Running = (bool)fixture.running.Value, Water = fixture.waterSignals.ToDictionary(s => "WaterPlant." + s.BrowseName.Name, s => (double)s.Value) });
                        }
                        Console.Write(JsonSerializer.Serialize(rows));
                    }
                }
                """;
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "Oracle.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net11.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable></PropertyGroup></Project>");
            File.WriteAllText(Path.Combine(folder, "Program.cs"), fixture);
            Run("build", Path.Combine(folder, "Oracle.csproj"), "--nologo", "-v:q");
            dll = Path.Combine(folder, "bin", "Debug", "net11.0", "Oracle.dll");
            Assert.True(File.Exists(dll), "Compiled actual-course oracle is missing.");
            // Test-owned temp artifacts are removed on process exit; no repository files are created.
            AppDomain.CurrentDomain.ProcessExit += (_, _) => { try { Directory.Delete(folder, true); } catch (IOException) { } };
        }
        public IReadOnlyList<OracleRow> Trace(IReadOnlyList<OracleInput> inputs)
        {
            string input = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".json");
            try
            {
                File.WriteAllText(input, JsonSerializer.Serialize(inputs));
                return JsonSerializer.Deserialize<List<OracleRow>>(Run(dll, input))!;
            }
            finally { File.Delete(input); }
        }
        private static string ExtractMethod(string source, string signature)
        {
            int start = source.IndexOf(signature, StringComparison.Ordinal);
            Assert.True(start >= 0, "Frozen course Update method is missing.");
            int brace = source.IndexOf('{', start), depth = 0;
            for (int i = brace; i < source.Length; i++)
            {
                if (source[i] == '{') depth++;
                if (source[i] == '}') depth--;
                if (depth == 0) return source[start..(i + 1)];
            }
            throw new InvalidDataException("Could not extract the course Update method.");
        }
        private static string Run(params string[] arguments)
        {
            var start = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            foreach (string argument in arguments) start.ArgumentList.Add(argument);
            using var process = Process.Start(start)!;
            Task<string> stdout = process.StandardOutput.ReadToEndAsync(), stderr = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(120_000)) { process.Kill(true); throw new TimeoutException("Course oracle process exceeded 120 seconds."); }
            Task.WaitAll(stdout, stderr);
            Assert.True(process.ExitCode == 0, $"Course oracle failed ({process.ExitCode}): {stdout.Result}\n{stderr.Result}");
            return stdout.Result;
        }
    }
}

