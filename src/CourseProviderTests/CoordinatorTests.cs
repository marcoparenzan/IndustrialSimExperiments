using ForgeScriptingLib;
using IndustrialSimLib;
using Opc.Ua;
using UaCourse;
using UaCourse.Models;
using Xunit.Abstractions;

[assembly: CollectionBehavior(DisableTestParallelization = true)]
namespace CourseProviderTests;

public sealed class CoordinatorTests(ITestOutputHelper output)
{
    private static void Good(StatusCode code, CoursePlantCoordinator course) => Assert.True(StatusCode.IsGood(code), $"{code}: {course.LastError}");
    [Fact]
    public void RecipeAndProfileWritesAreValidatedTransactions()
    {
        using var c = new CoursePlantCoordinator();
        Good(c.WriteProfile([25, 50, 75]), c);
        Assert.Equal(new double[] { 25, 50, 75 }, c.Snapshot.Profile);
        Assert.Equal((StatusCode)StatusCodes.BadOutOfRange, c.WriteProfile([20, double.NaN]));
        Assert.Equal(new double[] { 25, 50, 75 }, c.Snapshot.Profile);
        var recipe = new RecipeData { Name = "Test", Revision = 42, Target = 66, Steps = [20, 35, 66] };
        Good(c.WriteRecipe(recipe), c);
        Assert.True(recipe.IsEqual(c.Snapshot.Recipe));
        Assert.Equal(66, c.Snapshot.Setpoint);
        recipe.Steps[0] = 99;
        Assert.Equal(20, c.Snapshot.Recipe.Steps[0]);
        Assert.Equal((StatusCode)StatusCodes.BadOutOfRange, c.LoadRecipe(recipe));
        Assert.Equal(66, c.Snapshot.Setpoint);
        Assert.Equal(20, c.Snapshot.Recipe.Steps[0]);
        Assert.Equal((StatusCode)StatusCodes.BadOutOfRange, c.ApplyRecipe(91));
        Good(c.ApplyRecipe(70), c);
        Assert.Equal(70, c.Snapshot.Setpoint);
        // Applying a scalar recipe does not rewrite the structured contract or profile.
        Assert.Equal(66, c.Snapshot.Recipe.Target);
        Assert.Equal(new double[] { 25, 50, 75 }, c.Snapshot.Profile);
    }
    [Fact]
    public async Task RepeatedStartIsSerializedAndDoesNotMutateState()
    {
        using var c = new CoursePlantCoordinator();
        var results = await Task.WhenAll(Enumerable.Range(0, 16).Select(_ => Task.Run(c.Start)));
        Assert.Single(results.Where(StatusCode.IsGood));
        Assert.Equal(15, results.Count(code => code == StatusCodes.BadInvalidState));
        Assert.True(c.Snapshot.Running && c.Snapshot.WaterRunning);
        var before = c.Snapshot;
        Assert.Equal((StatusCode)StatusCodes.BadInvalidState, c.Start());
        Assert.Equal(before.Setpoint, c.Snapshot.Setpoint);
        Assert.True(before.Recipe.IsEqual(c.Snapshot.Recipe));
        Good(c.Stop(), c);
        Assert.False(c.Snapshot.Running || c.Snapshot.WaterRunning);
    }
    [Fact]
    public async Task StartStopAndWritesRaceThroughOneQueue()
    {
        using var c = new CoursePlantCoordinator();
        await Task.WhenAll(Enumerable.Range(0, 40).Select(i => Task.Run(() =>
        {
            var result = (i % 4) switch { 0 => c.Start(), 1 => c.Stop(), 2 => c.WriteSetpoint(55), _ => c.ApplyRecipe(65) };
            Assert.True(StatusCode.IsGood(result) || result == StatusCodes.BadInvalidState);
            var s = c.Snapshot;
            Assert.Equal(s.Running, s.WaterRunning);
        })));
        Good(c.Stop(), c); Good(c.WriteSetpoint(60), c);
        Assert.False(c.Snapshot.Running || c.Snapshot.WaterRunning);
        Assert.Equal(60, c.Snapshot.Setpoint);
    }
    [Fact]
    public void ScriptsHaveLocalIdempotentStartAndNumericalSharedLatchEvidence()
    {
        var root = CourseOpsRoot.Resolve();
        using var reactor = new ScriptedMachine(root, "reactor");
        Assert.True(reactor.ExecuteCommand("Start", new Dictionary<string, object?>()).IsGood);
        Assert.True(reactor.ExecuteCommand("Start", new Dictionary<string, object?>()).IsGood);
        reactor.Step(0.5);
        Assert.Equal(23.2, (double)reactor.Tags.Single(t => t.Path == "Reactor1.Temperature").Value!, 8);
        using var c = new CoursePlantCoordinator(root);
        Good(c.Start(), c); Good(c.Advance(0.5), c);
        var s = c.Snapshot;
        Assert.True(s.Temperature >= 23.2);
        Assert.True(s.Water["WaterPlant.Totalizer"] >= 30.4);
        output.WriteLine($"Healthy shared latch: T={s.Temperature:F8}, totalizer={s.Water["WaterPlant.Totalizer"]:F8}");
        Good(c.Stop(), c);
        var total = c.Snapshot.Water["WaterPlant.Totalizer"];
        Good(c.Advance(0.5), c);
        Assert.Equal(total, c.Snapshot.Water["WaterPlant.Totalizer"]);
    }
    [Fact]
    public void DeliberatelyBrokenSharedLatchIsCaughtAndRestored()
    {
        var root = CourseOpsRoot.Resolve();
        // Injection breaks only water Start, not the script equations. No production file is mutated.
        using (var c = new CoursePlantCoordinator(root, name => name == "Water"
            ? new DroppedWaterStart(new ScriptedMachine(root, "water")) : new ScriptedMachine(root, "reactor")))
        {
            Assert.Equal((StatusCode)StatusCodes.BadInvalidState, c.Start());
            Good(c.Advance(0.5), c);
            var s = c.Snapshot;
            Assert.False(s.Running || s.WaterRunning);
            Assert.Equal(20, s.Temperature);
            Assert.Equal(0, s.Water["WaterPlant.Totalizer"]);
            output.WriteLine($"Mutation caught, both latches restored: T={s.Temperature:F8}, totalizer={s.Water["WaterPlant.Totalizer"]:F8}");
        }
        using var restored = new CoursePlantCoordinator(root);
        Good(restored.Start(), restored); Good(restored.Advance(0.5), restored);
        Assert.True(restored.Snapshot.Temperature >= 23.2);
        Assert.True(restored.Snapshot.Water["WaterPlant.Totalizer"] >= 30.4);
        output.WriteLine($"Mutation removed: T={restored.Snapshot.Temperature:F8}, totalizer={restored.Snapshot.Water["WaterPlant.Totalizer"]:F8}");
    }
    private sealed class DroppedWaterStart(ScriptedMachine inner) : ICommandableMachine, IDisposable
    {
        public string Name => inner.Name;
        public double SimulationTime => inner.SimulationTime;
        public IReadOnlyCollection<SimulationTag> Tags => inner.Tags;
        public IReadOnlyCollection<MachineCommand> Commands => inner.Commands;
        public MachineCommandResult ExecuteCommand(string name, IReadOnlyDictionary<string, object?> arguments)
            => name == "Start" ? new(CommandStatus.Good) : inner.ExecuteCommand(name, arguments);
        public void Step(double seconds) => inner.Step(seconds);
        public void Dispose() => inner.Dispose();
    }
}
