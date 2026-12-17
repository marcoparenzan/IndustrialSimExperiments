using MatSharpLib;
using MatSharpLib.Interpretation;
using MatSharpLib.Lexing;
using MatSharpLib.Parsing;
using MatSharpLib.Runtime;
using MatProgram = MatSharpLib.Parsing.Program;

namespace SimScriptingLib;

public sealed class MatSharpEngine : IScriptEngine
{
    /// <summary>Longest a script may take to load or to answer one call of the host: far above a simulation step.</summary>
    public static readonly TimeSpan DefaultCallTimeLimit = TimeSpan.FromSeconds(2);

    private readonly MatEngine engine = new(TextWriter.Null, TextWriter.Null);
    private readonly Dictionary<string, string> functionSources = new(StringComparer.Ordinal);

    public MatSharpEngine(TimeSpan? callTimeLimit = null)
    {
        // Machine scripts compute state from their arguments: they need nothing from the computer.
        engine.Interp.AllowHostAccess = false;
        engine.Interp.CallTimeLimit = callTimeLimit ?? DefaultCallTimeLimit;
    }

    public string Extension => ".m";

    public void LoadFiles(IEnumerable<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var parsed = new List<(string Path, MatProgram Program)>();
        var functions = new Dictionary<string, (string Path, int Line)>(StringComparer.Ordinal);

        foreach (string suppliedPath in paths)
        {
            string path = Path.GetFullPath(suppliedPath);
            try
            {
                MatProgram program = Parser.Parse(File.ReadAllText(path), path);
                foreach (FuncDef function in program.Body.OfType<FuncDef>())
                {
                    if (functions.TryGetValue(function.Name, out (string Path, int Line) first))
                        throw new ScriptEngineException(
                            $"Function '{function.Name}' duplicates {first.Path}:{first.Line}.", path, function.Line);
                    functions.Add(function.Name, (path, function.Line));
                }
                parsed.Add((path, program));
            }
            catch (MatSyntaxError exception)
            {
                throw new ScriptEngineException(exception.Message, path, exception.Line, exception);
            }
        }

        foreach ((string path, MatProgram program) in parsed)
        {
            try { engine.Interp.Run(program); }
            catch (MatException exception) { throw Wrap(exception, path); }
            catch (MatTimeLimitException exception) { throw new ScriptEngineException(exception.Message, path, null, exception); }
        }

        foreach ((string name, (string path, _)) in functions)
            functionSources[name] = path;
    }

    public IScriptValue Call(string functionName, IReadOnlyList<object?> arguments) =>
        CallMany(functionName, arguments, 1)[0];

    public IReadOnlyList<IScriptValue> CallMany(
        string functionName,
        IReadOnlyList<object?> arguments,
        int outputCount)
    {
        try
        {
            MValue[] result = engine.Interp.CallNamed(functionName, ConvertArguments(arguments), outputCount);
            return result.Select(value => (IScriptValue)new MatSharpValue(value)).ToArray();
        }
        catch (MatException exception)
        {
            functionSources.TryGetValue(functionName, out string? path);
            throw Wrap(exception, path);
        }
        catch (MatTimeLimitException exception)
        {
            functionSources.TryGetValue(functionName, out string? path);
            throw new ScriptEngineException(exception.Message, path, null, exception);
        }
    }

    public IScriptValue Call(IScriptValue function, IReadOnlyList<object?> arguments) =>
        CallMany(function, arguments, 1)[0];

    public IReadOnlyList<IScriptValue> CallMany(
        IScriptValue function,
        IReadOnlyList<object?> arguments,
        int outputCount)
    {
        MValue native = MatSharpValue.Native(function);
        if (native is not MFunc handle)
            throw new ArgumentException("The script value is not a function handle.", nameof(function));
        try
        {
            MValue[] result = engine.Interp.Call(handle, ConvertArguments(arguments), outputCount);
            return result.Select(value => (IScriptValue)new MatSharpValue(value)).ToArray();
        }
        catch (MatException exception)
        {
            string? path = handle.Name is not null && functionSources.TryGetValue(handle.Name, out string? owner) ? owner : null;
            throw Wrap(exception, path);
        }
        catch (MatTimeLimitException exception)
        {
            throw new ScriptEngineException(exception.Message, null, null, exception);
        }
    }

    public IScriptValue FromClr(object? value) => new MatSharpValue(ConvertValue(value));

    public void Dispose() { }

    private MValue[] ConvertArguments(IReadOnlyList<object?> arguments) =>
        arguments.Select(ConvertValue).ToArray();

    private static MValue ConvertValue(object? value) => value switch
    {
        null => Mat.Empty(),
        MatSharpValue wrapped => wrapped.Value,
        IScriptValue wrapped => MatSharpValue.Native(wrapped),
        bool boolean => new Mat(MClass.Logical, [1, 1], [boolean ? 1.0 : 0.0]),
        double[] numbers => new Mat(MClass.Double, [1, numbers.Length], (double[])numbers.Clone()),
        string text => Mat.Str(text),
        byte or sbyte or short or ushort or int or uint or long or ulong or float or double or decimal =>
            Mat.Scalar(Convert.ToDouble(value, System.Globalization.CultureInfo.InvariantCulture)),
        IReadOnlyDictionary<string, object?> dictionary => MStruct.Scalar(
            dictionary.Select(pair => (pair.Key, ConvertValue(pair.Value))).ToArray()),
        _ => throw new ArgumentException($"Cannot convert CLR value of type {value.GetType().Name} to MatSharp.", nameof(value)),
    };

    private static ScriptEngineException Wrap(MatException exception, string? path)
    {
        int? line = exception.Data["line"] switch
        {
            int number => number,
            long number => checked((int)number),
            _ => null,
        };
        return new ScriptEngineException(exception.Message, path, line, exception);
    }

    private sealed class MatSharpValue : IScriptValue
    {
        public MatSharpValue(MValue value) => Value = value;

        public MValue Value { get; }
        public bool IsEmpty => Value.Numel == 0;

        public IReadOnlyList<IScriptValue> Elements => Value switch
        {
            MCell cell => cell.Data.Select(item => (IScriptValue)new MatSharpValue(item)).ToArray(),
            MStruct structure when structure.Numel > 1 => Enumerable.Range(0, structure.Numel)
                .Select(index => (IScriptValue)new MatSharpValue(structure.Gather([index], [1, 1]))).ToArray(),
            _ => [],
        };

        public IScriptValue GetMember(string name) => Value is MStruct structure
            ? new MatSharpValue(structure.Get(name))
            : throw new InvalidOperationException($"A {Value.ClassName} value has no members.");

        public void SetMember(string name, IScriptValue member)
        {
            if (Value is not MStruct structure)
                throw new InvalidOperationException($"A {Value.ClassName} value has no members.");
            structure.Set(name, Native(member));
        }

        public object? ToClr()
        {
            if (Value is not Mat matrix) return Value;
            if (matrix.IsChar) return matrix.AsString();
            if (matrix.Numel == 0) return Array.Empty<double>();
            if (matrix.Numel == 1)
                return matrix.Class == MClass.Logical ? matrix.S != 0.0 : matrix.S;
            if (matrix.Class == MClass.Logical) return matrix.Re.Select(item => item != 0.0).ToArray();
            return matrix.Re.ToArray();
        }

        public static MValue Native(IScriptValue wrapped) => wrapped is MatSharpValue value
            ? value.Value
            : throw new ArgumentException("The value belongs to a different script engine.", nameof(wrapped));
    }
}
