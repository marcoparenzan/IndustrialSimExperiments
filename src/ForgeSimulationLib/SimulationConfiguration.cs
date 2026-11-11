using Microsoft.Extensions.Configuration;

namespace ForgeSimulationLib;

/// <summary>Loads the simulation's embedded defaults below all host configuration providers.</summary>
public static class SimulationConfiguration
{
    public static ConfigurationManager AddDefaults(ConfigurationManager configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        using var stream = typeof(SimulationConfiguration).Assembly.GetManifestResourceStream(
            "ForgeSimulationLib.simulation.defaults.json")
            ?? throw new InvalidOperationException("Embedded simulation defaults were not found.");
        var defaults = new ConfigurationBuilder().AddJsonStream(stream).Build();
        configuration.Sources.Insert(0, new ChainedConfigurationSource
        {
            Configuration = defaults,
            ShouldDisposeConfiguration = true
        });
        return configuration;
    }
}
