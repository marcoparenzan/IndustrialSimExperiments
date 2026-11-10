namespace IndustrialSimLib;

public sealed record SimulationTag(string Path, Type DataType, Func<object?> Read)
{
    public Action<object?>? Write { get; init; }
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
}
