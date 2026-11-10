using System.Collections.Frozen;
using IndustrialSimLib;

namespace ForgeHostLib;

public sealed record TagSnapshot(double SimulationTime, IReadOnlyDictionary<string, object?> Values)
{
    public static TagSnapshot Empty { get; } = new(0, FrozenDictionary<string, object?>.Empty);

    internal static TagSnapshot Capture(IMachineModule machine) => new(
        machine.SimulationTime,
        machine.Tags.ToFrozenDictionary(tag => tag.Path, tag => Copy(tag.Value), StringComparer.Ordinal));

    private static object? Copy(object? value) => value is Array array ? array.Clone() : value;
}
