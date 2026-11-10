using ForgeScriptingLib;
using IndustrialSimLib;

namespace IndustrialSim.Tests;

public sealed class ScriptedMachineTests
{
    [Fact]
    public void MatSharpEngine_LoadsCallsAndReportsSourceLocations()
    {
        string folder = CreateFixture("engine");
        string good = WriteScript(folder, "good.m", "function value = fixture_add(left, right)\n value = left + right;\nend\n");
        using var engine = new MatSharpEngine();
        engine.LoadFiles([good]);

        Assert.Equal(5.0, engine.Call("fixture_add", [2.0, 3.0]).ToClr());

        string bad = WriteScript(folder, "bad.m", "function value = fixture_bad()\n value = missing_name;\nend\n");
        using var badEngine = new MatSharpEngine();
        badEngine.LoadFiles([bad]);
        ScriptEngineException error = Assert.Throws<ScriptEngineException>(() => badEngine.Call("fixture_bad", []));
        Assert.Contains(Path.GetFullPath(bad), error.Message);
        Assert.True(error.Line > 0);
    }

    [Fact]
    public void MatSharpEngine_RejectsDuplicateFunctionsWithBothFiles()
    {
        string folder = CreateFixture("duplicates");
        string first = WriteScript(folder, "first.m", "function value = duplicate_name(), value = 1; end\n");
        string second = WriteScript(folder, "second.m", "function value = duplicate_name(), value = 2; end\n");
        using var engine = new MatSharpEngine();

        ScriptEngineException error = Assert.Throws<ScriptEngineException>(() => engine.LoadFiles([first, second]));

        Assert.Contains(Path.GetFullPath(first), error.Message);
        Assert.Contains(Path.GetFullPath(second), error.Message);
    }

    [Fact]
    public void EngineFactory_SelectsMatSharpByExtension()
    {
        using IScriptEngine engine = ScriptEngineFactory.Create(".m");
        Assert.IsType<MatSharpEngine>(engine);
        Assert.Throws<NotSupportedException>(() => ScriptEngineFactory.Create(".py"));
    }

    [Fact]
    public void ScriptedMachine_QueuesWritesAndCommandsUntilTheTickThread()
    {
        string root = CreateTinyMachine();
        using var machine = new ScriptedMachine(root, "tiny");
        SimulationTag target = Assert.Single(machine.Tags, tag => tag.Path == "Machine.Target");

        Assert.Equal(CommandStatus.BadInvalidArgument,
            machine.ExecuteCommand("SetTarget", new Dictionary<string, object?> { ["value"] = "bad" }).Status);
        Assert.Equal(CommandStatus.Good,
            machine.ExecuteCommand("SetTarget", new Dictionary<string, object?> { ["value"] = 12.0 }).Status);
        Assert.Equal(CommandStatus.Good, target.TryWrite(14).Status);

        Assert.Equal(0.0, target.Value);
        machine.Step(0.1);
        Assert.Equal(14.0, target.Value);
        Assert.Equal(0.1, machine.SimulationTime, 12);
    }

    [Fact]
    public void ScriptedMachine_TickFailureFaultsWithoutEscaping()
    {
        string root = CreateTinyMachine(failingStep: true);
        using var machine = new ScriptedMachine(root, "tiny");

        Exception? failure = Record.Exception(() => machine.Step(0.1));

        Assert.Null(failure);
        Assert.Equal(ScriptedMachineStatus.Faulted, machine.Status);
        Assert.Contains("machine.m", machine.Error, StringComparison.OrdinalIgnoreCase);
    }

    private static string CreateTinyMachine(bool failingStep = false)
    {
        string root = CreateFixture(failingStep ? "fault" : "queue");
        string machine = Path.Combine(root, "machines", "tiny");
        Directory.CreateDirectory(machine);
        string step = failingStep ? "state.target = missing_name;" : "state.time = state.time + dt;";
        WriteScript(machine, "machine.m", $$"""
            function component = tiny_component()
                component = struct();
                component.name = 'Tiny';
                component.state = struct('time', 0.0, 'target', 0.0);
                component.step = @tiny_step;
                component.tags = {tiny_tag('Machine.Target', 'double', 'Hz', 0.0, 50.0, 'readwrite', 'state.target')};
                component.commands = {tiny_command('SetTarget', {tiny_argument('value', 'double', 0.0, 50.0)}, @tiny_set_target)};
            end
            function state = tiny_step(state, dt)
                {{step}}
            end
            function state = tiny_set_target(state, arguments)
                state.target = arguments.value;
            end
            function descriptor = tiny_tag(path, dataType, unit, minValue, maxValue, access, source)
                descriptor = struct('path', path, 'dataType', dataType, 'unit', unit, 'min', minValue, 'max', maxValue, 'access', access, 'source', source);
            end
            function descriptor = tiny_argument(name, dataType, minValue, maxValue)
                descriptor = struct('name', name, 'dataType', dataType, 'min', minValue, 'max', maxValue);
            end
            function descriptor = tiny_command(name, inputs, handler)
                outputs = {};
                descriptor = struct('name', name, 'description', '', 'inputs', {inputs}, 'outputs', {outputs}, 'handler', handler);
            end
            """);
        return root;
    }

    private static string CreateFixture(string name)
    {
        string folder = Path.Combine(
            "D:\\Dev\\BuildArtifacts\\IndustrialSimExperiments\\build\\testdata",
            $"{name}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        return folder;
    }

    private static string WriteScript(string folder, string name, string text)
    {
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, name);
        File.WriteAllText(path, text);
        return path;
    }
}
