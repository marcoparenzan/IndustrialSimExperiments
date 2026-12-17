using System.Buffers;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Extensions.Configuration;
using MQTTnet;
using Opc.Ua;
using Opc.Ua.Client;
using SimHostLib;
using SimulationLib;
using static SimProtocolTests.OpcUaProtocolAdapterTests;

namespace SimProtocolTests;

/// <summary>Faults injected by real clients into the real conveyor, and the alarms that follow.</summary>
public sealed class FaultsOverTheWireTests
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    private sealed record Alarm(NodeId Condition, byte[] EventId, string Name, bool Active, bool Acked, ushort Severity);

    private static SimulationHost Host(string protocol, int port)
    {
        var settings = new Dictionary<string, string?>
        {
            ["Ops:Root"] = FindOpsRoot(),
            ["Commands:Enabled"] = "true",
            ["Protocols:OpcUa:Endpoint"] = $"opc.tcp://localhost:{port}/Faults",
            ["Protocols:Mqtt:Port"] = port.ToString(System.Globalization.CultureInfo.InvariantCulture),
        };
        return SimRuntime.Create(new ConfigurationBuilder().AddInMemoryCollection(settings).Build(), [protocol]);
    }

    [Fact]
    public async Task AnOpcUaClientInjectsAFaultAndAcknowledgesTheAlarm()
    {
        int port = ReserveFreePort();
        await using SimulationHost host = Host("OpcUa", port);
        await host.StartAsync();
        using Session session = await ConnectAsync($"opc.tcp://localhost:{port}/Faults");
        ushort ns = (ushort)session.NamespaceUris.GetIndex("urn:IndustrialSim:Conveyor");
        NodeId machine = Child(session, ObjectIds.ObjectsFolder, ns, "Conveyor");
        NodeId commands = Child(session, machine, ns, "Commands");
        Channel<Alarm> alarms = await SubscribeAlarmsAsync(session);

        session.Call(commands, Child(session, commands, ns, "FaultGroundFault"), 0.0, 1.0);
        Alarm raised = await NextAsync(alarms, a => a.Name == "Trip.GroundFault" && a.Active);
        Assert.False(raised.Acked);
        Assert.Equal(900, raised.Severity);

        session.Call(raised.Condition, MethodIds.AcknowledgeableConditionType_Acknowledge,
            raised.EventId, new LocalizedText("seen"));
        Alarm acknowledged = await NextAsync(alarms, a => a.Name == "Trip.GroundFault" && a.Acked);
        Assert.True(acknowledged.Active);
        Assert.True(host.Alarms!.Find("Trip.GroundFault")!.Acknowledged); // the studio sees it too

        session.Call(commands, Child(session, commands, ns, "ClearFaults"));
        session.Call(commands, Child(session, commands, ns, "ResetFault"));
        Alarm cleared = await NextAsync(alarms, a => a.Name == "Trip.GroundFault" && !a.Active);
        Assert.True(cleared.Acked);
        await host.StopAsync();
    }

    /// <summary>A write holds the server's lock while it waits for the simulation thread, which must therefore never
    /// wait for that lock: with alarms being published at every step this used to deadlock until the timeout.</summary>
    [Fact]
    public async Task WritesGoThroughWhileAlarmsArePublished()
    {
        int port = ReserveFreePort();
        await using SimulationHost host = Host("OpcUa", port);
        await host.StartAsync();
        using Session session = await ConnectAsync($"opc.tcp://localhost:{port}/Faults");
        ushort ns = (ushort)session.NamespaceUris.GetIndex("urn:IndustrialSim:Conveyor");
        NodeId node = Child(session, ObjectIds.ObjectsFolder, ns, "Conveyor");
        foreach (string name in new[] { "Segments", "Segment0", "Vfd", "TargetFrequency" }) node = Child(session, node, ns, name);

        for (int i = 0; i < 200; i++)
        {
            var writes = new WriteValueCollection
            {
                new() { NodeId = node, AttributeId = Attributes.Value, Value = new DataValue(new Variant(20.0 + i % 10)) },
            };
            session.Write(null, writes, out StatusCodeCollection results, out _);
            Assert.Equal(StatusCodes.Good, results[0]);
        }
        await host.StopAsync();
    }

    [Fact]
    public async Task AnAcknowledgementInTheStudioReachesTheOpcUaClient()
    {
        int port = ReserveFreePort();
        await using SimulationHost host = Host("OpcUa", port);
        await host.StartAsync();
        using Session session = await ConnectAsync($"opc.tcp://localhost:{port}/Faults");
        ushort ns = (ushort)session.NamespaceUris.GetIndex("urn:IndustrialSim:Conveyor");
        NodeId commands = Child(session, Child(session, ObjectIds.ObjectsFolder, ns, "Conveyor"), ns, "Commands");
        Channel<Alarm> alarms = await SubscribeAlarmsAsync(session);
        session.Call(commands, Child(session, commands, ns, "FaultGroundFault"), 0.0, 1.0);
        await NextAsync(alarms, a => a.Name == "Trip.GroundFault" && a.Active);

        Assert.True(host.Alarms!.Acknowledge("Trip.GroundFault", "studio"));

        Alarm acknowledged = await NextAsync(alarms, a => a.Name == "Trip.GroundFault" && a.Acked);
        Assert.True(acknowledged.Active);
        await host.StopAsync();
    }

    [Fact]
    public async Task AnOpcUaClientCannotSendASeverityOutOfRange()
    {
        int port = ReserveFreePort();
        await using SimulationHost host = Host("OpcUa", port);
        await host.StartAsync();
        using Session session = await ConnectAsync($"opc.tcp://localhost:{port}/Faults");
        ushort ns = (ushort)session.NamespaceUris.GetIndex("urn:IndustrialSim:Conveyor");
        NodeId commands = Child(session, Child(session, ObjectIds.ObjectsFolder, ns, "Conveyor"), ns, "Commands");
        NodeId jam = Child(session, commands, ns, "FaultLoadJam");

        var error = Assert.Throws<ServiceResultException>(() => session.Call(commands, jam, 0.0, 2.0));
        Assert.Equal(StatusCodes.BadOutOfRange, error.StatusCode);
        await host.StopAsync();
    }

    [Fact]
    public async Task AnMqttClientInjectsAFaultAndSeesFaultAndAlarm()
    {
        int port = ReserveFreePort();
        await using SimulationHost host = Host("Mqtt", port);
        await host.StartAsync();
        using IMqttClient client = new MqttClientFactory().CreateMqttClient();
        await client.ConnectAsync(new MqttClientOptionsBuilder().WithTcpServer("localhost", port).Build());
        var messages = Channel.CreateUnbounded<(string Topic, string Payload)>();
        client.ApplicationMessageReceivedAsync += args =>
        {
            messages.Writer.TryWrite((args.ApplicationMessage.Topic,
                System.Text.Encoding.UTF8.GetString(args.ApplicationMessage.Payload.ToArray())));
            return Task.CompletedTask;
        };
        const string root = "Sim/Conveyor/";
        await client.SubscribeAsync(new MqttClientSubscribeOptionsBuilder()
            .WithTopicFilter(root + "_cmd/FaultGroundFault/result")
            .WithTopicFilter(root + "Faults/Active")
            .WithTopicFilter(root + "Alarms/Active")
            .Build());

        await client.PublishAsync(new MqttApplicationMessageBuilder()
            .WithTopic(root + "_cmd/FaultGroundFault").WithPayload("[0,1]").Build());

        bool answered = false, fault = false, alarm = false;
        using var timeout = new CancellationTokenSource(Patience);
        while (!(answered && fault && alarm))
        {
            var (topic, payload) = await messages.Reader.ReadAsync(timeout.Token);
            if (topic.EndsWith("/result", StringComparison.Ordinal))
                answered = JsonDocument.Parse(payload).RootElement.GetProperty("status").GetString() == "Good";
            else if (topic.EndsWith("Faults/Active", StringComparison.Ordinal)) fault |= payload.Contains("GroundFault@0");
            else alarm |= payload.Contains("Trip.GroundFault");
        }
        await client.DisconnectAsync();
        await host.StopAsync();
    }

    private static async Task<Channel<Alarm>> SubscribeAlarmsAsync(Session session)
    {
        var filter = new EventFilter();
        void Select(NodeId type, params string[] path) => filter.SelectClauses.Add(new SimpleAttributeOperand
        {
            TypeDefinitionId = type,
            BrowsePath = [.. path.Select(name => new QualifiedName(name))],
            AttributeId = path.Length == 0 ? Attributes.NodeId : Attributes.Value,
        });
        Select(ObjectTypeIds.ConditionType);
        Select(ObjectTypeIds.BaseEventType, "EventId");
        Select(ObjectTypeIds.ConditionType, "ConditionName");
        Select(ObjectTypeIds.AlarmConditionType, "ActiveState", "Id");
        Select(ObjectTypeIds.AcknowledgeableConditionType, "AckedState", "Id");
        Select(ObjectTypeIds.BaseEventType, "Severity");

        var alarms = Channel.CreateUnbounded<Alarm>();
        var subscription = new Subscription(session.DefaultSubscription) { PublishingInterval = 100 };
        var item = new MonitoredItem(subscription.DefaultItem)
        {
            StartNodeId = ObjectIds.Server,
            AttributeId = Attributes.EventNotifier,
            Filter = filter,
            QueueSize = 100,
        };
        item.Notification += (_, args) =>
        {
            if (args.NotificationValue is not EventFieldList { EventFields: var f }) return;
            if (f[0].Value is NodeId condition && f[1].Value is byte[] id && f[2].Value is string name
                && f[3].Value is bool active && f[4].Value is bool acked && f[5].Value is ushort severity)
                alarms.Writer.TryWrite(new(condition, id, name, active, acked, severity));
        };
        subscription.AddItem(item);
        session.AddSubscription(subscription);
        await subscription.CreateAsync();
        return alarms;
    }

    private static async Task<Alarm> NextAsync(Channel<Alarm> alarms, Func<Alarm, bool> wanted)
    {
        using var timeout = new CancellationTokenSource(Patience);
        while (true)
        {
            Alarm alarm = await alarms.Reader.ReadAsync(timeout.Token);
            if (wanted(alarm)) return alarm;
        }
    }
}
