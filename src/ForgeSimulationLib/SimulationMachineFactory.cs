using ConveyorSimLib;
using ForgeHostLib;
using ForgeScriptingLib;
using IndustrialSimLib;

namespace ForgeSimulationLib;

public static class SimulationMachineFactory
{
    public static IMachineModule Create(string name, string opsRoot, ConveyorOptions options)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(opsRoot);
        ArgumentNullException.ThrowIfNull(options);

        if (name.Equals("Conveyor", StringComparison.OrdinalIgnoreCase))
            return new ScriptedMachine(opsRoot, "conveyor", ScriptOptions(options));
        if (name.Equals("ConveyorCs", StringComparison.OrdinalIgnoreCase))
            return new ConveyorMachine(options);
        throw new InvalidOperationException($"Unknown machine module '{name}'.");
    }

    private static IReadOnlyDictionary<string, object?> ScriptOptions(ConveyorOptions options) =>
        new Dictionary<string, object?>
        {
            ["segmentCount"] = options.SegmentCount,
            ["lengthMeters"] = options.LengthMeters,
            ["targetFrequencyHz"] = options.TargetFrequencyHz,
            ["packageSpawnPeriodSeconds"] = options.PackageSpawnPeriodSeconds,
            ["packageMassKg"] = options.PackageMassKg,
            ["pulleyRadiusMeters"] = options.PulleyRadiusMeters,
            ["gearRatio"] = options.GearRatio,
            ["mechanicalEfficiency"] = options.MechanicalEfficiency,
            ["rollingCoefficient"] = options.RollingCoefficient,
            ["vfdDecelHzPerSecond"] = options.VfdDecelHzPerSecond,
            ["vfdBrakingResistorOhms"] = options.VfdBrakingResistorOhms,
        };
}
