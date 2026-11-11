using Spectre.Console.Cli;

namespace ForgeSimulationLib.Cli;

/// <summary>Shared simulation CLI entry point; the legacy launcher keeps its original application name.</summary>
public static class SimulationCommandLine
{
    public static Task<int> RunAsync(string[] arguments, string applicationName = "ForgeSimApp")
    {
        ArgumentNullException.ThrowIfNull(arguments);
        var app = new CommandApp<SimulationCommand>();
        app.Configure(config => config.SetApplicationName(applicationName));
        return app.RunAsync(ForgeSimCommandLine.Normalize(arguments));
    }
}
