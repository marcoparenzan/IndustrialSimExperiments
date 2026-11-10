using ForgeDataGatewayCore.Config;
using ForgeDataGatewayCore.Mqtt;
using ForgeDataGatewayCore.OpcUa;
using ForgeDataGatewayCore.Sampling;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ForgeGatewayLib.Services;

/// <summary>UI-free, process-wide gateway state. Lifecycle operations are serialized across circuits.</summary>
public sealed class GatewayService(
    IGatewayConfigStore store,
    ILoggerFactory loggerFactory,
    ILogger<GatewayService> logger,
    IOptions<GatewayOptions> options) : IAsyncDisposable
{
    private readonly SemaphoreSlim lifecycle = new(1, 1);
    private SamplingEngine? engine;
    private MqttUnsPublisher? publisher;
    private bool initialized;
    public GatewayConfig Config { get; private set; } = new();
    public Func<string>? StudioEndpointProvider { get; set; }
    public bool IsRunning => engine is not null;
    public string? LastError { get; private set; }
    public event Action? Changed;
    public IReadOnlyDictionary<Guid, SampledValue> LatestValues => engine?.LatestValues ?? new Dictionary<Guid, SampledValue>();

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        await lifecycle.WaitAsync(cancellationToken);
        try
        {
            if (initialized) return;
            Config = await store.LoadAsync(cancellationToken);
            initialized = true;
            if (options.Value.AutoStart && Config.Sources.Any(s => s.Enabled))
            {
                try { await StartCoreAsync(cancellationToken); }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    LastError = ex.Message;
                    logger.LogError(ex, "Failed to auto-start gateway; retry from Overview.");
                }
            }
        }
        finally { lifecycle.Release(); }
        Changed?.Invoke();
    }

    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        await lifecycle.WaitAsync(cancellationToken);
        try { await StartCoreAsync(cancellationToken); }
        finally { lifecycle.Release(); }
        Changed?.Invoke();
    }

    private async Task StartCoreAsync(CancellationToken cancellationToken)
    {
        if (engine is not null) return;
        var nextEngine = new SamplingEngine(ResolveClient, loggerFactory.CreateLogger<SamplingEngine>());
        MqttUnsPublisher? nextPublisher = null;
        try
        {
            nextPublisher = new(nextEngine.Buffer, Config, loggerFactory.CreateLogger<MqttUnsPublisher>());
            await nextEngine.StartAsync(Config, cancellationToken);
            await nextPublisher.StartAsync(cancellationToken);
            engine = nextEngine;
            publisher = nextPublisher;
            LastError = null;
            logger.LogInformation("Gateway started with {Sources} sources and {Tags} tags.", Config.Sources.Count, Config.Tags.Count);
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            try { await nextEngine.DisposeAsync(); }
            finally { if (nextPublisher is not null) await nextPublisher.DisposeAsync(); }
            throw;
        }
    }

    public async Task StopAsync()
    {
        await lifecycle.WaitAsync();
        try { await StopCoreAsync(); }
        finally { lifecycle.Release(); }
        Changed?.Invoke();
    }

    private async Task StopCoreAsync()
    {
        var oldEngine = engine;
        var oldPublisher = publisher;
        engine = null;
        publisher = null;
        try { if (oldEngine is not null) await oldEngine.DisposeAsync(); }
        finally { if (oldPublisher is not null) await oldPublisher.DisposeAsync(); }
        logger.LogInformation("Gateway stopped.");
    }

    /// <summary>Preserves the explicit stopped state when applying edits.</summary>
    public async Task SaveAndReloadAsync()
    {
        await lifecycle.WaitAsync();
        try { await SaveCoreAsync(); }
        finally { lifecycle.Release(); }
        Changed?.Invoke();
    }

    private async Task SaveCoreAsync()
    {
        var wasRunning = IsRunning;
        await StopCoreAsync();
        await store.SaveAsync(Config);
        if (wasRunning) await StartCoreAsync(CancellationToken.None);
    }

    public async Task<SourceDefinition> EnsureLocalStudioSourceAsync()
    {
        SourceDefinition source;
        await lifecycle.WaitAsync();
        try
        {
            if (StudioEndpointProvider is not null) options.Value.LocalStudioEndpoint = StudioEndpointProvider();
            source = LocalStudioSource.Ensure(Config, options.Value);
            await SaveCoreAsync();
        }
        finally { lifecycle.Release(); }
        Changed?.Invoke();
        return source;
    }

    public async Task<IReadOnlyList<BrowseNode>> BrowseAsync(Guid sourceId, string? nodeId, CancellationToken cancellationToken = default)
    {
        var source = Config.Sources.FirstOrDefault(s => s.Id == sourceId)
            ?? throw new InvalidOperationException($"Unknown source '{sourceId}'.");
        await using var client = ResolveClient(source.Protocol);
        await client.ConnectAsync(source, cancellationToken);
        try { return await client.BrowseAsync(nodeId, cancellationToken); }
        finally { await client.DisconnectAsync(CancellationToken.None); }
    }

    internal static ISourceClient ResolveClient(string protocol) => protocol.ToLowerInvariant() switch
    {
        "opcua" => new OpcUaSourceClient(),
        _ => throw new NotSupportedException($"No ISourceClient registered for protocol '{protocol}'.")
    };

    public async ValueTask DisposeAsync() => await StopAsync();
}
