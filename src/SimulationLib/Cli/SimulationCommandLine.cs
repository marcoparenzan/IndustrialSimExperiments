using Spectre.Console.Cli;

namespace SimulationLib.Cli;

/// <summary>Shared simulation CLI entry point; the legacy launcher keeps its original application name.</summary>
public static class SimulationCommandLine
{
    public static Task<int> RunAsync(string[] arguments, string applicationName = "SimApp")
    {
        ArgumentNullException.ThrowIfNull(arguments);
        var app = new CommandApp<SimulationCommand>();
        app.Configure(config => config.SetApplicationName(applicationName));
        return app.RunAsync(SimCommandLine.Normalize(arguments));
    }
}
