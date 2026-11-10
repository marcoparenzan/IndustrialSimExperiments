using ForgeScriptingLib;
using IndustrialSimLib;

namespace ForgeHostLib;

public sealed record MachineRegistration(string Name, Func<IMachineModule> Factory);

public sealed class MachineRegistry
{
    private readonly Dictionary<string, Func<IMachineModule>> factories = new(StringComparer.OrdinalIgnoreCase);

    public MachineRegistry(
        string opsRoot,
        IEnumerable<MachineRegistration>? registeredMachines = null,
        Func<string, IMachineModule>? scriptedFactory = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(opsRoot);
        string root = Path.GetFullPath(opsRoot);
        string machinesRoot = Path.Combine(root, "machines");
        if (Directory.Exists(machinesRoot))
        {
            scriptedFactory ??= folder => new ScriptedMachine(root, folder);
            foreach (string path in Directory.GetDirectories(machinesRoot).Order(StringComparer.Ordinal))
            {
                if (!Directory.EnumerateFiles(path, "*.m", SearchOption.TopDirectoryOnly).Any()) continue;
                string folder = Path.GetFileName(path);
                string name = char.ToUpperInvariant(folder[0]) + folder[1..];
                factories.Add(name, () => scriptedFactory(folder));
            }
        }

        foreach (MachineRegistration registration in registeredMachines ?? [])
            factories.Add(registration.Name, registration.Factory);
        AvailableMachines = factories.Keys.Order(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public IReadOnlyList<string> AvailableMachines { get; }

    public IMachineModule Create(string name)
    {
        if (!factories.TryGetValue(name, out Func<IMachineModule>? factory))
            throw new InvalidOperationException($"Unknown machine '{name}'. Available machines: {string.Join(", ", AvailableMachines)}.");
        return factory();
    }

    public string CanonicalName(string name) =>
        factories.Keys.FirstOrDefault(candidate => candidate.Equals(name, StringComparison.OrdinalIgnoreCase))
        ?? throw new InvalidOperationException($"Unknown machine '{name}'.");
}
