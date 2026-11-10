using System.Net;
using System.Net.Sockets;
using IndustrialSimLib;
using Opc.Ua;
using Opc.Ua.Client;
using OpcUaServerLib;

namespace ForgeProtocolTests;

public sealed class OpcUaProtocolAdapterTests
{
    [Fact]
    public async Task ReadOnlyModePublishesOneBrowsableReferenceAndRejectsWrites()
    {
        int port = ReserveFreePort();
        string endpointUrl = $"opc.tcp://localhost:{port}/ForgeProtocolTests";
        var machine = new FakeMachine();
        await using var adapter = new OpcUaProtocolAdapter(endpointUrl);
        await adapter.StartAsync(machine);

        using Session session = await ConnectAsync(endpointUrl);
        ushort ns = (ushort)session.NamespaceUris.GetIndex("urn:IndustrialSim:TestMachine");
        Assert.NotEqual(ushort.MaxValue, ns);

        ReferenceDescription machineReference = Assert.Single(
            Browse(session, ObjectIds.ObjectsFolder), reference => reference.BrowseName == new QualifiedName("TestMachine", ns));
        NodeId machineId = ExpandedNodeId.ToNodeId(machineReference.NodeId, session.NamespaceUris);
        ReferenceDescription lineReference = Assert.Single(
            Browse(session, machineId), reference => reference.BrowseName == new QualifiedName("Line", ns));
        NodeId lineId = ExpandedNodeId.ToNodeId(lineReference.NodeId, session.NamespaceUris);
        ReferenceDescription speedReference = Assert.Single(
            Browse(session, lineId), reference => reference.BrowseName == new QualifiedName("Speed", ns));
        NodeId speedId = ExpandedNodeId.ToNodeId(speedReference.NodeId, session.NamespaceUris);

        DataValue read = session.ReadValue(speedId);
        Assert.True(StatusCode.IsGood(read.StatusCode));
        Assert.Equal(12.5, Assert.IsType<double>(read.Value));

        StatusCode write = Write(session, speedId, 20.0);
        Assert.Equal(StatusCodes.BadNotWritable, write);
    }

    private static int ReserveFreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private static async Task<Session> ConnectAsync(string endpointUrl)
    {
        string pki = Path.Combine(AppContext.BaseDirectory, "pki", "client");
        var configuration = new ApplicationConfiguration
        {
            ApplicationName = "ForgeProtocolTests.Client",
            ApplicationUri = $"urn:{Utils.GetHostName()}:ForgeProtocolTests:Client",
            ApplicationType = ApplicationType.Client,
            SecurityConfiguration = new SecurityConfiguration
            {
                ApplicationCertificate = new CertificateIdentifier
                {
                    StoreType = "Directory",
                    StorePath = Path.Combine(pki, "own"),
                    SubjectName = "CN=ForgeProtocolTests.Client",
                },
                TrustedPeerCertificates = new CertificateTrustList { StoreType = "Directory", StorePath = Path.Combine(pki, "trusted") },
                TrustedIssuerCertificates = new CertificateTrustList { StoreType = "Directory", StorePath = Path.Combine(pki, "issuers") },
                RejectedCertificateStore = new CertificateTrustList { StoreType = "Directory", StorePath = Path.Combine(pki, "rejected") },
                AutoAcceptUntrustedCertificates = true,
            },
            TransportQuotas = new TransportQuotas { OperationTimeout = 15_000 },
            ClientConfiguration = new ClientConfiguration { DefaultSessionTimeout = 30_000 },
        };
        await configuration.Validate(ApplicationType.Client);
        EndpointDescription description = CoreClientUtils.SelectEndpoint(configuration, endpointUrl, false, 15_000);
        var endpoint = new ConfiguredEndpoint(null, description, EndpointConfiguration.Create(configuration));
        return await Session.Create(configuration, endpoint, false, "ForgeProtocolTests", 30_000,
            new UserIdentity(new AnonymousIdentityToken()), null);
    }

    private static ReferenceDescriptionCollection Browse(Session session, NodeId nodeId)
    {
        session.Browse(null, null, nodeId, 0, BrowseDirection.Forward,
            ReferenceTypeIds.HierarchicalReferences, true, 0, out _, out ReferenceDescriptionCollection references);
        return references;
    }

    private static StatusCode Write(Session session, NodeId nodeId, object value)
    {
        var writes = new WriteValueCollection
        {
            new() { NodeId = nodeId, AttributeId = Attributes.Value, Value = new DataValue(new Variant(value)) }
        };
        session.Write(null, writes, out StatusCodeCollection results, out _);
        return results[0];
    }

    private sealed class FakeMachine : IMachineModule
    {
        public string Name => "TestMachine";
        public double SimulationTime => 0;
        public IReadOnlyCollection<SimulationTag> Tags { get; } =
        [
            SimulationTag.Create("Line.Speed", () => 12.5),
            SimulationTag.Create("Running", () => true),
        ];
        public void Step(double deltaTimeSeconds) { }
    }
}
