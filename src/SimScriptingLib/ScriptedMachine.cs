using System.Collections.Concurrent;
using IndustrialSimLib;

namespace SimScriptingLib;

/// <summary>A column of exported data: the tag it comes from and the decimals of a number.</summary>
public sealed record RecordColumn(string Name, string Tag, int Decimals);

public enum ScriptedMachineStatus
{
    Running,
    Faulted,
}

public sealed class ScriptedMachine : ICommandableMachine, IAlarmingMachine, IDisposable
{
    private readonly IScriptEngine engine;
    private readonly ConcurrentQueue<Action> pendingMutations = new();
    private readonly Dictionary<string, (MachineCommand Descriptor, IScriptValue Handler)> commandHandlers;
    private readonly IScriptValue stepHandler;
    private readonly IScriptValue? writeTagHandler;
    private IScriptValue state;

    public string Name { get; }
    public double SimulationTime { get; private set; }
    public IReadOnlyCollection<SimulationTag> Tags { get; }
    public IReadOnlyCollection<MachineCommand> Commands { get; }
    public IReadOnlyCollection<MachineAlarm> Alarms { get; }

    /// <summary>The columns of a data export, as the machine declares them; empty if it declares none.</summary>
    public IReadOnlyList<RecordColumn> RecordColumns { get; }

    public IReadOnlySet<string> ActiveAlarms => Alarms.Count == 0
        ? System.Collections.Immutable.ImmutableHashSet<string>.Empty
        : (Convert.ToString(ReadSource("state.activeAlarms"), System.Globalization.CultureInfo.InvariantCulture) ?? "")
            .Split(' ', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
    public ScriptedMachineStatus Status { get; private set; } = ScriptedMachineStatus.Running;
    public string? Error { get; private set; }

    public ScriptedMachine(
        string opsRoot,
        string machineName,
        IReadOnlyDictionary<string, object?>? options = null,
        IScriptEngine? scriptEngine = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(opsRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(machineName);
        string root = Path.GetFullPath(opsRoot);
        string machineFolder = Path.Combine(root, "machines", machineName);
        if (!Directory.Exists(machineFolder))
            throw new DirectoryNotFoundException($"Machine folder '{machineFolder}' does not exist.");

        string[] files = EnumerateScripts(root, machineFolder);
        engine = scriptEngine ?? ScriptEngineFactory.Create(Path.GetExtension(files[0]));
        engine.LoadFiles(files);

        IScriptValue component = engine.Call(
            $"{machineName}_component",
            options is null ? [] : [options]);
        Name = ReadString(component, "name", machineName);
        state = component.GetMember("state");
        stepHandler = component.GetMember("step");
        writeTagHandler = TryMember(component, "writeTag");

        Tags = BuildTags(component.GetMember("tags"));
        commandHandlers = BuildCommands(component.GetMember("commands"));
        Commands = commandHandlers.Values.Select(value => value.Descriptor).ToArray();
        // Optional: a machine without alarms declares none.
        Alarms = TryMember(component, "alarms")?.Elements.Select(alarm => new MachineAlarm(
            RequiredString(alarm, "name"),
            (ushort)Math.Clamp(OptionalDouble(alarm, "severity") ?? 500, 1, 1000),
            RequiredString(alarm, "message"))).ToArray() ?? [];
        RecordColumns = TryMember(component, "record")?.Elements.Select(column => new RecordColumn(
            RequiredString(column, "column"), RequiredString(column, "tag"),
            (int)(OptionalDouble(column, "decimals") ?? 2))).ToArray() ?? [];
    }

    public MachineCommandResult ExecuteCommand(
        string name,
        IReadOnlyDictionary<string, object?> arguments)
    {
        if (Status == ScriptedMachineStatus.Faulted)
            return new(CommandStatus.BadInvalidState, Error);
        if (!commandHandlers.TryGetValue(name, out var registration))
            return new(CommandStatus.BadNotSupported, $"Command '{name}' is not supported.");

        MachineCommandResult validation = MachineCommandValidator.Validate(registration.Descriptor, arguments);
        if (!validation.IsGood) return validation;
        var captured = new Dictionary<string, object?>(arguments, StringComparer.Ordinal);
        pendingMutations.Enqueue(() => state = engine.Call(registration.Handler, [state, captured]));
        return new(CommandStatus.Good);
    }

    public void Step(double deltaTimeSeconds)
    {
        if (Status == ScriptedMachineStatus.Faulted) return;
        try
        {
            while (pendingMutations.TryDequeue(out Action? mutation)) mutation();
            state = engine.Call(stepHandler, [state, deltaTimeSeconds]);
            SimulationTime += deltaTimeSeconds;
        }
        catch (Exception exception)
        {
            Status = ScriptedMachineStatus.Faulted;
            Error = exception.Message;
        }
    }

    public void Dispose() => engine.Dispose();

    private IReadOnlyCollection<SimulationTag> BuildTags(IScriptValue descriptors) =>
        descriptors.Elements.Select(descriptor =>
        {
            string path = RequiredString(descriptor, "path");
            Type type = DataType(RequiredString(descriptor, "dataType"));
            string source = RequiredString(descriptor, "source");
            string access = RequiredString(descriptor, "access");
            Action<object?>? writer = access.Equals("readwrite", StringComparison.OrdinalIgnoreCase)
                ? value => pendingMutations.Enqueue(() => ApplyWrite(path, source, value))
                : null;
            return new SimulationTag(path, type, () => ReadTagValue(source, type), writer!)
            {
                Unit = OptionalString(descriptor, "unit"),
                Minimum = OptionalDouble(descriptor, "min"),
                Maximum = OptionalDouble(descriptor, "max"),
                Description = OptionalString(descriptor, "description"),
                Write = writer,
            };
        }).ToArray();

    private Dictionary<string, (MachineCommand Descriptor, IScriptValue Handler)> BuildCommands(IScriptValue descriptors)
    {
        var result = new Dictionary<string, (MachineCommand, IScriptValue)>(StringComparer.Ordinal);
        foreach (IScriptValue descriptor in descriptors.Elements)
        {
            string name = RequiredString(descriptor, "name");
            MachineCommandParameter[] inputs = ReadParameters(descriptor, "inputs");
            MachineCommandParameter[] outputs = ReadParameters(descriptor, "outputs");
            var command = new MachineCommand(name, inputs, OptionalString(descriptor, "description"), outputs);
            result.Add(name, (command, descriptor.GetMember("handler")));
        }
        return result;
    }

    private MachineCommandParameter[] ReadParameters(IScriptValue descriptor, string member)
    {
        IScriptValue? value = TryMember(descriptor, member);
        if (value is null) return [];
        return value.Elements.Select(parameter => new MachineCommandParameter(
            RequiredString(parameter, "name"),
            DataType(RequiredString(parameter, "dataType")),
            OptionalDouble(parameter, "min"),
            OptionalDouble(parameter, "max"),
            OptionalString(parameter, "description"),
            OptionalString(parameter, "unit"))).ToArray();
    }

    private void ApplyWrite(string path, string source, object? value)
    {
        if (writeTagHandler is not null)
        {
            state = engine.Call(writeTagHandler, [state, path, value]);
            return;
        }

        string[] parts = source.Split('.', StringSplitOptions.RemoveEmptyEntries);
        int start = parts.Length > 0 && parts[0] == "state" ? 1 : 0;
        IScriptValue target = state;
        for (int index = start; index < parts.Length - 1; index++) target = ReadPathPart(target, parts[index]);
        target.SetMember(parts[^1], engine.FromClr(value));
    }

    private object? ReadSource(string source)
    {
        string[] parts = source.Split('.', StringSplitOptions.RemoveEmptyEntries);
        int start = parts.Length > 0 && parts[0] == "state" ? 1 : 0;
        IScriptValue value = state;
        for (int index = start; index < parts.Length; index++) value = ReadPathPart(value, parts[index]);
        return value.ToClr();
    }

    private object? ReadTagValue(string source, Type dataType)
    {
        object? value = ReadSource(source);
        if (dataType != typeof(double[])) return value;
        return value switch
        {
            double[] array => array,
            double scalar => new[] { scalar },
            _ => throw new InvalidOperationException($"Source '{source}' is not a numeric array."),
        };
    }

    private static IScriptValue ReadPathPart(IScriptValue value, string part)
    {
        int brace = part.IndexOf('{');
        if (brace < 0) return value.GetMember(part);
        if (!part.EndsWith('}') || !int.TryParse(part.AsSpan(brace + 1, part.Length - brace - 2), out int oneBased))
            throw new InvalidOperationException($"Invalid indexed source path part '{part}'.");
        IScriptValue collection = value.GetMember(part[..brace]);
        if (oneBased <= 0 || oneBased > collection.Elements.Count)
            throw new IndexOutOfRangeException($"Source path index {oneBased} is outside '{part[..brace]}'.");
        return collection.Elements[oneBased - 1];
    }

    private static string[] EnumerateScripts(string root, string machineFolder)
    {
        var files = new List<string>();
        string components = Path.Combine(root, "components");
        if (Directory.Exists(components))
            files.AddRange(Directory.GetFiles(components, "*.m", SearchOption.AllDirectories));
        files.AddRange(Directory.GetFiles(machineFolder, "*.m", SearchOption.TopDirectoryOnly));
        if (files.Count == 0) throw new InvalidOperationException($"No scripts were found under '{root}'.");
        return files.OrderBy(path => path, StringComparer.Ordinal).ToArray();
    }

    private static Type DataType(string name) => name.ToLowerInvariant() switch
    {
        "double" => typeof(double),
        "double[]" => typeof(double[]),
        "logical" => typeof(bool),
        "char" => typeof(string),
        _ => throw new InvalidOperationException($"Unsupported script data type '{name}'."),
    };

    private static IScriptValue? TryMember(IScriptValue value, string name)
    {
        try { return value.GetMember(name); }
        catch (KeyNotFoundException) { return null; }
    }

    private static string RequiredString(IScriptValue value, string member) =>
        Convert.ToString(value.GetMember(member).ToClr(), System.Globalization.CultureInfo.InvariantCulture)
        ?? throw new InvalidOperationException($"Descriptor member '{member}' is required.");

    private static string ReadString(IScriptValue value, string member, string fallback) =>
        OptionalString(value, member) ?? fallback;

    private static string? OptionalString(IScriptValue value, string member)
    {
        IScriptValue? item = TryMember(value, member);
        return item is null || item.IsEmpty ? null : Convert.ToString(item.ToClr(), System.Globalization.CultureInfo.InvariantCulture);
    }

    private static double? OptionalDouble(IScriptValue value, string member)
    {
        IScriptValue? item = TryMember(value, member);
        return item is null || item.IsEmpty ? null : Convert.ToDouble(item.ToClr(), System.Globalization.CultureInfo.InvariantCulture);
    }
}
