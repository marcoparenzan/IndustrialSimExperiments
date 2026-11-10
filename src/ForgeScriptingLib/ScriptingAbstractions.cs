namespace ForgeScriptingLib;

public interface IScriptValue
{
    object? ToClr();
    IScriptValue GetMember(string name);
    void SetMember(string name, IScriptValue value);
    IReadOnlyList<IScriptValue> Elements { get; }
    bool IsEmpty { get; }
}

public interface IScriptEngine : IDisposable
{
    string Extension { get; }
    void LoadFiles(IEnumerable<string> paths);
    IScriptValue Call(string functionName, IReadOnlyList<object?> arguments);
    IScriptValue Call(IScriptValue function, IReadOnlyList<object?> arguments);
    IReadOnlyList<IScriptValue> CallMany(string functionName, IReadOnlyList<object?> arguments, int outputCount);
    IReadOnlyList<IScriptValue> CallMany(IScriptValue function, IReadOnlyList<object?> arguments, int outputCount);
    IScriptValue FromClr(object? value);
}

public sealed class ScriptEngineException : Exception
{
    public string? SourcePath { get; }
    public int? Line { get; }

    public ScriptEngineException(string message, string? sourcePath = null, int? line = null, Exception? inner = null)
        : base(Format(message, sourcePath, line), inner)
    {
        SourcePath = sourcePath;
        Line = line;
    }

    private static string Format(string message, string? sourcePath, int? line) =>
        sourcePath is null ? message : line is int number ? $"{sourcePath}:{number}: {message}" : $"{sourcePath}: {message}";
}

public static class ScriptEngineFactory
{
    public static IScriptEngine Create(string extension) =>
        extension.Equals(".m", StringComparison.OrdinalIgnoreCase)
            ? new MatSharpEngine()
            : throw new NotSupportedException($"No script engine is registered for '{extension}'.");
}
