using ForgeDataGatewayCore.Config;
using ForgeDataGatewayCore.Mqtt;
using ForgeDataGatewayCore.Sampling;
using ForgeGatewayLib.Services;
using Microsoft.Extensions.Logging;
using Spectre.Console;

namespace ForgeGatewayLib.Cli;

/// <summary>Call from a host's gateway dispatch before building its web application. Does not start a web server.</summary>
public static class GatewayCommandRunner
{
    public const string HelpText = "forge gateway [-c|--config PATH] [--mqtt-host HOST] [--mqtt-port PORT] [-d|--duration SECONDS] [--dashboard]\n0 seconds runs until Ctrl+C. MQTT overrides are not persisted. Without --config, the host's external default path is used.";

    public static async Task<int> RunAsync(string[] args, string defaultConfigPath, CancellationToken cancellationToken = default)
    {
        GatewayCommandOptions options;
        try { options = GatewayCommandOptions.Parse(args); }
        catch (ArgumentException ex) { Console.Error.WriteLine(ex.Message); return 2; }
        if (options.Help) { Console.WriteLine(HelpText); return 0; }
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        ConsoleCancelEventHandler cancel = (_, e) => { e.Cancel = true; stop.Cancel(); };
        Console.CancelKeyPress += cancel;
        using var logs = LoggerFactory.Create(builder => builder.AddSimpleConsole());
        try
        {
            var config = await new JsonFileGatewayConfigStore(options.ConfigPath ?? defaultConfigPath).LoadAsync(stop.Token);
            if (options.MqttHost is not null) config.Mqtt.Host = options.MqttHost;
            if (options.MqttPort is { } port) config.Mqtt.Port = port;
            await using var engine = new SamplingEngine(GatewayService.ResolveClient, logs.CreateLogger<SamplingEngine>());
            await using var publisher = new MqttUnsPublisher(engine.Buffer, config, logs.CreateLogger<MqttUnsPublisher>());
            Task dashboard = Task.CompletedTask;
            try
            {
                await engine.StartAsync(config, stop.Token);
                await publisher.StartAsync(stop.Token);
                if (options.Dashboard) dashboard = RenderDashboardAsync(engine, config, stop.Token);
                if (options.DurationSeconds > 0)
                    await Task.Delay(TimeSpan.FromSeconds(options.DurationSeconds), stop.Token);
                else
                    await Task.Delay(Timeout.InfiniteTimeSpan, stop.Token);
            }
            finally
            {
                await stop.CancelAsync();
                // Preserve the legacy sampler-before-publisher shutdown order.
                try { await engine.StopAsync(); }
                finally { await publisher.StopAsync(); }
                try { await dashboard; } catch (OperationCanceledException) { }
            }
            return 0;
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { return 0; }
        catch (Exception ex) { logs.CreateLogger("GatewayCommandRunner").LogError(ex, "Gateway failed."); return 1; }
        finally { Console.CancelKeyPress -= cancel; }
    }

    private static async Task RenderDashboardAsync(SamplingEngine engine, GatewayConfig config, CancellationToken token)
    {
        if (Console.IsOutputRedirected || !AnsiConsole.Profile.Capabilities.Interactive) return;
        var table = new Table().Border(TableBorder.Rounded).Title("Forge gateway");
        table.AddColumns("Source", "Tag", "Value", "Quality", "Timestamp");
        await AnsiConsole.Live(table).StartAsync(async context =>
        {
            while (!token.IsCancellationRequested)
            {
                table.Rows.Clear();
                foreach (var tag in config.Tags)
                {
                    engine.LatestValues.TryGetValue(tag.Id, out var sample);
                    table.AddRow(Markup.Escape(config.Sources.FirstOrDefault(s => s.Id == tag.SourceId)?.Name ?? "?"),
                        Markup.Escape(tag.Alias), Markup.Escape(sample?.Value?.ToString() ?? "-"),
                        sample?.Quality.ToString() ?? "-", sample?.Timestamp.ToString("HH:mm:ss.fff") ?? "-");
                }
                context.Refresh();
                await Task.Delay(500, token);
            }
        });
    }
}
