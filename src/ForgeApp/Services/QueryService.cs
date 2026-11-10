using ForgeDataGatewayCore.Config;
using ForgeDataGatewayCore.OpcUa;
using ForgeDataGatewayCore.Sampling;
using ForgeHostLib;

namespace ForgeApp.Services;

/// <summary>Read-only network queries against Studio's own OPC UA server, never the local snapshot.</summary>
public sealed class QueryService(StudioRuntime runtime)
{
    public const string OffMessage = "OPC UA is off. Start the runtime with OPC UA enabled to browse and read tags.";

    public bool IsAvailable => runtime.OpcUa && runtime.Host.State == SimulationHostState.Running
        && runtime.Host.EnabledProtocols.Contains("OpcUa", StringComparer.OrdinalIgnoreCase);

    public string Endpoint => runtime.Endpoint;

    public Task<IReadOnlyList<BrowseNode>> BrowseAsync(string? nodeId, CancellationToken cancellationToken = default)
        => ExecuteAsync(client => client.BrowseAsync(nodeId, cancellationToken), cancellationToken);

    public Task<SampledValue> ReadAsync(string nodeId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(nodeId);
        return ExecuteAsync(client => client.ReadAsync(new TagDefinition { NodeId = nodeId }, cancellationToken), cancellationToken);
    }

    private async Task<T> ExecuteAsync<T>(Func<OpcUaSourceClient, Task<T>> action, CancellationToken cancellationToken)
    {
        EnsureAvailable();
        var host = runtime.Host;
        var endpoint = Endpoint;
        // A short-lived session avoids retaining a connection to a stopped/replaced host.
        // The existing client discovers the endpoint and uses an anonymous, insecure local-demo session.
        await using var client = new OpcUaSourceClient();
        cancellationToken.ThrowIfCancellationRequested();
        await client.ConnectAsync(new SourceDefinition { Name = "Forge Studio Query", Endpoint = endpoint }, cancellationToken);
        EnsureAvailable();
        if (!ReferenceEquals(host, runtime.Host) || endpoint != Endpoint)
            throw new InvalidOperationException("The runtime changed. Refresh the query.");
        cancellationToken.ThrowIfCancellationRequested();
        var result = await action(client);
        EnsureAvailable();
        if (!ReferenceEquals(host, runtime.Host) || endpoint != Endpoint)
            throw new InvalidOperationException("The runtime changed. Refresh the query.");
        return result;
    }

    private void EnsureAvailable()
    {
        if (!IsAvailable) throw new InvalidOperationException(OffMessage);
    }
}
