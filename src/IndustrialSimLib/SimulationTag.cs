namespace IndustrialSimLib;

public sealed record SimulationTag(string Path, Type DataType, Func<object?> Read)
{
    public Action<object?>? Write { get; init; }
    public string? Unit { get; init; }
    public double? Minimum { get; init; }
    public double? Maximum { get; init; }
    public string? Description { get; init; }
    public bool IsWritable => Write is not null;
    public object? Value => Read();

    public SimulationTag(string path, Type dataType, Func<object?> read, Action<object?> write)
        : this(path, dataType, read)
    {
        Write = write;
    }

    public static SimulationTag Create<T>(string path, Func<T> read) =>
        new(path, typeof(T), () => read());

    public static SimulationTag Create<T>(string path, Func<T> read, Action<T> write) =>
        new(path, typeof(T), () => read(), value => write((T)value!));

    public MachineCommandResult TryWrite(object? value)
    {
        if (Write is null)
            return new(CommandStatus.BadNotSupported, $"Tag '{Path}' is not writable.");

        MachineCommandResult validation = MachineCommandValidator.ValidateWrite(this, value, out object? coerced);
        if (!validation.IsGood) return validation;

        Write(coerced);
        return new(CommandStatus.Good);
    }
}
