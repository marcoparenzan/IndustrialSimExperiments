using SimulationLib;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Spectre.Console.Cli;
using System.Globalization;

namespace SimulationLib.Cli;

public sealed class SimulationCommand : AsyncCommand<SimulationSettings>
{
    protected override async Task<int> ExecuteAsync(CommandContext context, SimulationSettings settings, CancellationToken cancellationToken)
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
        {
            ContentRootPath = AppContext.BaseDirectory
        });
        SimulationConfiguration.AddDefaults(builder.Configuration);
        builder.Configuration.AddJsonFile("appsettings.json", optional: true, reloadOnChange: false)
                             .AddEnvironmentVariables(prefix: "SIM_")
                             .AddInMemoryCollection(BuildOverrides(settings));

        // Array config values merge by index across providers rather than being replaced outright,
        // so a --protocols override shorter than appsettings.json's list would leak trailing entries
        // through. Resolve the effective list here instead of routing it through IConfiguration.
        string[] enabledProtocols = settings.Protocols is { Length: > 0 }
            ? settings.Protocols
            : builder.Configuration.GetSection("Simulation:Protocols").Get<string[]>() ?? ["OpcUa"];
        builder.Services.AddSingleton<IReadOnlyList<string>>(enabledProtocols);

        builder.Services.AddSingleton(_ => SimRuntime.Create(builder.Configuration, enabledProtocols));
        builder.Services.AddHostedService<SimulationWorker>();

        await builder.Build().RunAsync();
        return 0;
    }

    private static Dictionary<string, string?> BuildOverrides(SimulationSettings settings)
    {
        var overrides = new Dictionary<string, string?>();

        if (settings.Machine is not null) overrides["Simulation:Machine"] = settings.Machine;
        if (settings.Scenario is not null) overrides["Simulation:Scenario"] = settings.Scenario;
        if (settings.StepSeconds is { } stepSeconds) overrides["Simulation:StepSeconds"] = stepSeconds.ToString(CultureInfo.InvariantCulture);
        if (settings.SpeedFactor is { } speedFactor) overrides["Simulation:SpeedFactor"] = speedFactor.ToString(CultureInfo.InvariantCulture);
        if (settings.DurationSeconds is { } durationSeconds) overrides["Simulation:DurationSeconds"] = durationSeconds.ToString(CultureInfo.InvariantCulture);
        if (settings.OpcUaEndpoint is not null) overrides["Protocols:OpcUa:Endpoint"] = settings.OpcUaEndpoint;
        if (settings.MqttPort is { } mqttPort) overrides["Protocols:Mqtt:Port"] = mqttPort.ToString(CultureInfo.InvariantCulture);
        if (settings.MqttTopicRoot is not null) overrides["Protocols:Mqtt:TopicRoot"] = settings.MqttTopicRoot;
        if (settings.ConsoleRefreshMilliseconds is { } consoleRefreshMs) overrides["Protocols:Console:RefreshIntervalMs"] = consoleRefreshMs.ToString(CultureInfo.InvariantCulture);
        if (settings.CommandsEnabled is { } commandsEnabled)
            overrides["Commands:Enabled"] = bool.Parse(commandsEnabled).ToString(CultureInfo.InvariantCulture);

        return overrides;
    }
}
