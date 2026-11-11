using ForgeHostLib;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ForgeSimulationLib;

internal sealed class SimulationWorker(
    SimulationHost host,
    IConfiguration configuration,
    IHostApplicationLifetime lifetime,
    ILogger<SimulationWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        double durationSeconds = configuration.GetValue("Simulation:DurationSeconds", 0.0);
        bool commandsEnabled = configuration.GetValue("Commands:Enabled", false);
        logger.LogInformation("Starting {Machine} with protocols [{Protocols}]", host.SelectedMachine, string.Join(", ", host.EnabledProtocols));
        if (commandsEnabled)
            logger.LogWarning("REMOTE COMMANDS ENABLED: OPC UA and unauthenticated MQTT commands are restricted to loopback demo endpoints.");
        await host.StartAsync(stoppingToken);
        try
        {
            while (!stoppingToken.IsCancellationRequested && host.State == SimulationHostState.Running)
            {
                if (durationSeconds > 0 && host.Snapshot.SimulationTime >= durationSeconds)
                {
                    lifetime.StopApplication();
                    break;
                }
                await Task.Delay(20, stoppingToken);
            }
            if (host.State == SimulationHostState.Faulted)
            {
                logger.LogError("Simulation faulted: {Error}", host.LastError);
                lifetime.StopApplication();
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        finally
        {
            await host.StopAsync();
            logger.LogInformation("Stopped {Machine} at simulation time {Time:F2}s", host.SelectedMachine, host.Snapshot.SimulationTime);
        }
    }
}
