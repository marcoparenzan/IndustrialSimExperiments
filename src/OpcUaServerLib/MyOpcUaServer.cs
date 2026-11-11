using Opc.Ua;
using Opc.Ua.Server;

namespace OpcUaServerLib;

/// <summary>Compatibility server wrapper; node construction uses the same provider host as the course.</summary>
public class MyOpcUaServer(Func<IServerInternal, ApplicationConfiguration, CustomNodeManager2> createNodeManager, string namespaceUri = "urn:IndustrialSim:generic")
    : ModelProviderServer([new DelegateModelProvider(namespaceUri, createNodeManager)]);
