using SimScriptingLib;
using Xunit;

namespace IndustrialSim.Tests;

public sealed class ScriptLimitsTests : IDisposable
{
    private readonly string folder = Directory.CreateTempSubdirectory("sim-limits-").FullName;

    private string Script(string text)
    {
        string path = Path.Combine(folder, "script.m");
        File.WriteAllText(path, text);
        return path;
    }

    [Fact]
    public void MachineScriptsCannotReadTheEnvironment()
    {
        using var engine = new MatSharpEngine();
        engine.LoadFiles([Script("function y = leak()\n y = getenv('PATH');\nend\n")]);

        var error = Assert.Throws<ScriptEngineException>(() => engine.Call("leak", []));

        Assert.Contains("not allowed by the host", error.Message);
    }

    [Fact]
    public void AStepThatNeverReturnsIsStopped()
    {
        using var engine = new MatSharpEngine(TimeSpan.FromMilliseconds(200));
        engine.LoadFiles([Script("function y = spin()\n while true\n end\n y = 0;\nend\n")]);

        var error = Assert.Throws<ScriptEngineException>(() => engine.Call("spin", []));

        Assert.Contains("ran longer than", error.Message);
        Assert.Contains("script.m", error.Message);
    }

    public void Dispose() => Directory.Delete(folder, recursive: true);
}
