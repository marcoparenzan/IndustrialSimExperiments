using Opc.Ua;
using Opc.Ua.Server;

namespace OpcUaServerLib;

/// <summary>Explicit, readable SDK model construction. Namespace identity is a URI, never an index.</summary>
public interface IOpcUaModelProvider
{
    string NamespaceUri { get; }
    CustomNodeManager2 CreateNodeManager(IServerInternal server, ApplicationConfiguration configuration);
}

public sealed class DelegateModelProvider(string namespaceUri, Func<IServerInternal, ApplicationConfiguration, CustomNodeManager2> factory) : IOpcUaModelProvider
{
    public string NamespaceUri { get; } = namespaceUri;
    public CustomNodeManager2 CreateNodeManager(IServerInternal server, ApplicationConfiguration configuration) => factory(server, configuration);
}

/// <summary>Model sharing does not imply shared security policies. Each instance has its own application configuration.</summary>
public class ModelProviderServer : StandardServer
{
    private readonly IOpcUaModelProvider[] providers;
    private readonly ServerProperties? properties;
    public ModelProviderServer(IEnumerable<IOpcUaModelProvider> providers, ServerProperties? properties = null)
    {
        this.providers = providers.ToArray(); this.properties = properties;
        if (this.providers.Length == 0 || this.providers.Any(p => string.IsNullOrWhiteSpace(p.NamespaceUri)) || this.providers.Select(p => p.NamespaceUri).Distinct(StringComparer.Ordinal).Count() != this.providers.Length)
            throw new ArgumentException("Model providers must have nonempty distinct namespace URIs.", nameof(providers));
    }
    protected override MasterNodeManager CreateMasterNodeManager(IServerInternal server, ApplicationConfiguration configuration)
        => new(server, configuration, null, providers.Select(p => p.CreateNodeManager(server, configuration)).ToArray());
    protected override ServerProperties LoadServerProperties() => properties ?? base.LoadServerProperties();
}
