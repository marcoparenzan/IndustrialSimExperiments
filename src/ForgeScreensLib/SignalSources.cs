using ForgeHostLib;
using Opc.Ua;

namespace ForgeScreensLib;

public record SignalValue(object? Value, StatusCode Quality, DateTime SourceTimestamp);

/// <summary>Read side of a connection: what a synoptic needs to draw its labels.</summary>
public interface ISignalSource
{
    string Name { get; }
    bool Connected { get; }
    string Status { get; }
    SignalValue? Get(string node);
}

/// <summary>Picks the named connection that feeds a screen.</summary>
public sealed class SignalSources(IEnumerable<ISignalSource> sources)
{
    private readonly IReadOnlyDictionary<string, ISignalSource> byName = sources.ToDictionary(source => source.Name, StringComparer.OrdinalIgnoreCase);

    public ISignalSource For(ScreenDefinition screen) => byName.TryGetValue(screen.Source, out ISignalSource? source)
        ? source
        : throw new InvalidOperationException($"Signal source '{screen.Source}' is not registered.");
}

public sealed class LocalSignalSource(SimulationHost host) : ISignalSource
{
    public string Name => ScreenSources.Local;
    public bool Connected => host.State == SimulationHostState.Running;
    public string Status => Connected ? $"Running · {host.Snapshot.SimulationTime:F2} s" : host.State.ToString();

    public SignalValue? Get(string node) => host.Snapshot.Values.TryGetValue(node, out object? value)
        ? new SignalValue(value, StatusCodes.Good, DateTime.UtcNow)
        : null;
}
