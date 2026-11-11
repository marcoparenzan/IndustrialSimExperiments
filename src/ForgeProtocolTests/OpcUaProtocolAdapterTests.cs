using System.Net;
using System.Net.Sockets;
using ForgeSimulationLib;
using IndustrialSimLib;
using Microsoft.Extensions.Configuration;
using Opc.Ua;
using Opc.Ua.Client;
using OpcUaServerLib;

namespace ForgeProtocolTests;

public sealed class OpcUaProtocolAdapterTests
{
    [Theory]
    [InlineData("true")]
    [InlineData("false")]
    public void ForgeSimCommandLinePreservesTheDocumentedCommandSwitch(string value)
    {
        string[] normalized = ForgeSimCommandLine.Normalize(["--protocols", "OpcUa", $"--Commands:Enabled={value}"]);

        Assert.Equal(["--protocols", "OpcUa", "--commands-enabled", value], normalized);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task ForgeSimRuntimeCommandSwitchIsExplicitAndDefaultsOff(bool enabled, bool writeAccepted)
    {
        int port = ReserveFreePort();
        var settings = new Dictionary<string, string?>
        {
            ["Simulation:Machine"] = "Conveyor",
            ["Simulation:StepSeconds"] = "0.01",
            ["Simulation:SpeedFactor"] = "10",
            ["Ops:Root"] = FindOpsRoot(),
            ["Protocols:OpcUa:Endpoint"] = $"opc.tcp://localhost:{port}/ForgeProtocolTests",
        };
        if (enabled) settings["Commands:Enabled"] = "true";
        IConfiguration configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        await using var host = ForgeSimRuntime.Create(configuration, ["OpcUa"]);
        await host.StartAsync();
        using Session session = await ConnectAsync($"opc.tcp://localhost:{port}/ForgeProtocolTests");
        ushort ns = (ushort)session.NamespaceUris.GetIndex("urn:IndustrialSim:Conveyor");
        NodeId machineId = Child(session, ObjectIds.ObjectsFolder, ns, "Conveyor");
        NodeId targetId = Child(session,
            Child(session, Child(session, Child(session, machineId, ns, "Segments"), ns, "Segment0"), ns, "Vfd"),
            ns, "TargetFrequency");

        StatusCode status = Write(session, targetId, 25.0);
        Assert.Equal(writeAccepted ? StatusCodes.Good : StatusCodes.BadNotWritable, status);
        await host.StopAsync();
    }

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
        NodeId targetId = Child(session, lineId, ns, "Target");

        Assert.DoesNotContain(Browse(session, machineId), reference => reference.BrowseName == new QualifiedName("Commands", ns));
        Assert.Equal(AccessLevels.CurrentRead, Assert.IsType<VariableNode>(session.ReadNode(targetId)).UserAccessLevel);

        DataValue read = session.ReadValue(speedId);
        Assert.True(StatusCode.IsGood(read.StatusCode));
        Assert.Equal(12.5, Assert.IsType<double>(read.Value));

        StatusCode write = Write(session, speedId, 20.0);
        Assert.Equal(StatusCodes.BadNotWritable, write);
        Assert.Equal(StatusCodes.BadNotWritable, Write(session, targetId, 20.0));
    }

    [Fact]
    public async Task CommandModeExposesWritableTagsAndTypedMethodsWithWireStatusMapping()
    {
        int port = ReserveFreePort();
        string endpointUrl = $"opc.tcp://localhost:{port}/ForgeProtocolTests";
        var machine = new FakeMachine();
        var dispatcher = new FakeDispatcher();
        await using var adapter = new OpcUaProtocolAdapter(endpointUrl);
        adapter.UseDispatcher(dispatcher, allowCommands: true);
        await adapter.StartAsync(machine);

        using Session session = await ConnectAsync(endpointUrl);
        ushort ns = (ushort)session.NamespaceUris.GetIndex("urn:IndustrialSim:TestMachine");
        NodeId machineId = Child(session, ObjectIds.ObjectsFolder, ns, "TestMachine");
        NodeId lineId = Child(session, machineId, ns, "Line");
        NodeId targetId = Child(session, lineId, ns, "Target");
        NodeId commandsId = Child(session, machineId, ns, "Commands");
        NodeId setTargetId = Child(session, commandsId, ns, "SetTarget");

        Node variable = session.ReadNode(targetId);
        Assert.Equal(AccessLevels.CurrentReadOrWrite, Assert.IsType<VariableNode>(variable).UserAccessLevel);
        Assert.Equal(StatusCodes.Good, Write(session, targetId, 25.0));
        Assert.Equal(("Line.Target", 25.0), Assert.Single(dispatcher.Writes));

        ReferenceDescription inputReference = Assert.Single(Browse(session, setTargetId),
            reference => reference.BrowseName.Name == BrowseNames.InputArguments);
        ReferenceDescription outputReference = Assert.Single(Browse(session, setTargetId),
            reference => reference.BrowseName.Name == BrowseNames.OutputArguments);
        Argument[] inputs = DecodeArguments(session.ReadValue(
            ExpandedNodeId.ToNodeId(inputReference.NodeId, session.NamespaceUris)).Value);
        Argument[] outputs = DecodeArguments(session.ReadValue(
            ExpandedNodeId.ToNodeId(outputReference.NodeId, session.NamespaceUris)).Value);
        Assert.Collection(inputs, argument =>
        {
            Assert.Equal("hertz", argument.Name);
            Assert.Equal(DataTypeIds.Double, argument.DataType);
            Assert.Equal("Requested drive frequency (Hz)", argument.Description.Text);
        });
        Assert.Collection(outputs, argument =>
        {
            Assert.Equal("applied", argument.Name);
            Assert.Equal(DataTypeIds.Double, argument.DataType);
            Assert.Equal("Applied drive frequency (Hz)", argument.Description.Text);
        });

        IList<object> callOutputs = session.Call(commandsId, setTargetId, 30.0);
        Assert.Equal(30.0, Assert.Single(callOutputs));
        Assert.Equal(30.0, dispatcher.Commands.Single(command => command.Name == "SetTarget").Arguments["hertz"]);

        Assert.Equal(StatusCodes.BadOutOfRange, Write(session, targetId, 60.0));
        AssertCallStatus(session, commandsId, setTargetId, StatusCodes.BadOutOfRange, 60.0);
        Assert.Single(dispatcher.Writes);
        Assert.Single(dispatcher.Commands, command => command.Name == "SetTarget");
        AssertCallStatus(session, commandsId, Child(session, commandsId, ns, "RejectState"), StatusCodes.BadInvalidState);
        AssertCallStatus(session, commandsId, Child(session, commandsId, ns, "RejectArgument"), StatusCodes.BadInvalidArgument);
        AssertCallStatus(session, commandsId, Child(session, commandsId, ns, "Unsupported"), StatusCodes.BadNotSupported);
        AssertCallStatus(session, commandsId, Child(session, commandsId, ns, "Hang"), StatusCodes.BadTimeout);
    }

    private static int ReserveFreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private static string FindOpsRoot([System.Runtime.CompilerServices.CallerFilePath] string sourcePath = "")
    {
        string current = Path.GetDirectoryName(sourcePath)!;
        while (Directory.GetParent(current) is DirectoryInfo parent)
        {
            string candidate = Path.Combine(current, "ops");
            if (Directory.Exists(candidate)) return candidate;
            current = parent.FullName;
        }
        throw new DirectoryNotFoundException("Could not locate the repository ops folder.");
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

    private static NodeId Child(Session session, NodeId parent, ushort ns, string name)
    {
        ReferenceDescription reference = Assert.Single(Browse(session, parent),
            candidate => candidate.BrowseName == new QualifiedName(name, ns));
        return ExpandedNodeId.ToNodeId(reference.NodeId, session.NamespaceUris);
    }

    private static void AssertCallStatus(Session session, NodeId objectId, NodeId methodId, StatusCode expected, params object[] arguments)
    {
        ServiceResultException error = Assert.Throws<ServiceResultException>(() => session.Call(objectId, methodId, arguments));
        Assert.Equal(expected, error.StatusCode);
    }

    private static Argument[] DecodeArguments(object value) => Assert.IsType<ExtensionObject[]>(value)
        .Select(extension => Assert.IsType<Argument>(extension.Body))
        .ToArray();

    private static StatusCode Write(Session session, NodeId nodeId, object value)
    {
        var writes = new WriteValueCollection
        {
            new() { NodeId = nodeId, AttributeId = Attributes.Value, Value = new DataValue(new Variant(value)) }
        };
        session.Write(null, writes, out StatusCodeCollection results, out _);
        return results[0];
    }

    private sealed class FakeMachine : ICommandableMachine
    {
        private double target = 10;
        public string Name => "TestMachine";
        public double SimulationTime => 0;
        public IReadOnlyCollection<SimulationTag> Tags =>
        [
            SimulationTag.Create("Line.Speed", () => 12.5),
            SimulationTag.Create("Line.Target", () => target, value => target = value) with
            {
                Minimum = 0,
                Maximum = 50,
                Unit = "Hz",
                Description = "Requested line frequency",
            },
            SimulationTag.Create("Running", () => true),
        ];
        public IReadOnlyCollection<MachineCommand> Commands { get; } =
        [
            new("SetTarget",
                [new("hertz", typeof(double), 0, 50, "Requested drive frequency", "Hz")],
                "Set target",
                [new("applied", typeof(double), Description: "Applied drive frequency", Unit: "Hz")]),
            new("RejectState", []),
            new("RejectArgument", []),
            new("Unsupported", []),
            new("Hang", []),
        ];
        public void Step(double deltaTimeSeconds) { }
        public MachineCommandResult ExecuteCommand(string name, IReadOnlyDictionary<string, object?> arguments) =>
            throw new NotSupportedException("The integration test uses its dispatcher.");
    }

    private sealed class FakeDispatcher : ICommandDispatcher
    {
        public List<(string Path, object? Value)> Writes { get; } = [];
        public List<(string Name, IReadOnlyDictionary<string, object?> Arguments)> Commands { get; } = [];

        public Task<MachineCommandResult> WriteTagAsync(string tagPath, object? value, CancellationToken cancellationToken = default)
        {
            Writes.Add((tagPath, value));
            return Task.FromResult(new MachineCommandResult(CommandStatus.Good));
        }

        public Task<MachineCommandResult> DispatchAsync(
            string commandName,
            IReadOnlyDictionary<string, object?> arguments,
            CancellationToken cancellationToken = default)
        {
            Commands.Add((commandName, arguments));
            return commandName switch
            {
                "SetTarget" => Task.FromResult(new MachineCommandResult(CommandStatus.Good, Outputs: [arguments["hertz"]])),
                "RejectState" => Task.FromResult(new MachineCommandResult(CommandStatus.BadInvalidState)),
                "RejectArgument" => Task.FromResult(new MachineCommandResult(CommandStatus.BadInvalidArgument)),
                "Unsupported" => Task.FromResult(new MachineCommandResult(CommandStatus.BadNotSupported)),
                "Hang" => new TaskCompletionSource<MachineCommandResult>(TaskCreationOptions.RunContinuationsAsynchronously).Task,
                _ => Task.FromResult(new MachineCommandResult(CommandStatus.BadNotSupported)),
            };
        }
    }
}
