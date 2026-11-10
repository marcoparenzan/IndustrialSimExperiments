using System.Buffers;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading.Channels;
using IndustrialSimLib;
using MQTTnet;
using MqttServerLib;

namespace ForgeProtocolTests;

public sealed class MqttProtocolAdapterTests
{
    [Fact]
    public async Task CommandTopicsAreOffByDefault()
    {
        int port = ReserveFreePort();
        await using var adapter = new MqttProtocolAdapter(port, "ForgeTest");
        await adapter.StartAsync(new FakeMachine());
        using IMqttClient client = await ConnectAsync(port);
        var messages = Channel.CreateUnbounded<MqttApplicationMessage>();
        client.ApplicationMessageReceivedAsync += args =>
        {
            messages.Writer.TryWrite(args.ApplicationMessage);
            return Task.CompletedTask;
        };
        await client.SubscribeAsync(new MqttClientSubscribeOptionsBuilder()
            .WithTopicFilter("ForgeTest/TestMachine/_cmd/SetTarget/result")
            .Build());

        await client.PublishAsync(CommandMessage(25));

        Task<MqttApplicationMessage> received = messages.Reader.ReadAsync().AsTask();
        Assert.NotSame(received, await Task.WhenAny(received, Task.Delay(500)));
        await client.DisconnectAsync();
    }

    [Fact]
    public async Task EnabledCommandTopicDispatchesJsonArgumentsAndPublishesNonRetainedResult()
    {
        int port = ReserveFreePort();
        var dispatcher = new FakeDispatcher();
        await using var adapter = new MqttProtocolAdapter(port, "ForgeTest");
        adapter.UseDispatcher(dispatcher, allowCommands: true);
        await adapter.StartAsync(new FakeMachine());
        using IMqttClient client = await ConnectAsync(port);
        var messages = Channel.CreateUnbounded<MqttApplicationMessage>();
        client.ApplicationMessageReceivedAsync += args =>
        {
            messages.Writer.TryWrite(args.ApplicationMessage);
            return Task.CompletedTask;
        };
        await client.SubscribeAsync(new MqttClientSubscribeOptionsBuilder()
            .WithTopicFilter("ForgeTest/TestMachine/_cmd/SetTarget/result")
            .Build());

        await client.PublishAsync(CommandMessage(25));
        MqttApplicationMessage success = await messages.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(success.Retain);
        using (JsonDocument json = JsonDocument.Parse(success.Payload.ToArray()))
        {
            Assert.Equal("Good", json.RootElement.GetProperty("status").GetString());
            Assert.Equal(25.0, json.RootElement.GetProperty("outputs")[0].GetDouble());
        }
        Assert.Equal(25.0, Assert.Single(dispatcher.Commands).Arguments["hertz"]);

        await client.PublishAsync(CommandMessage(75));
        MqttApplicationMessage rejected = await messages.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
        using (JsonDocument json = JsonDocument.Parse(rejected.Payload.ToArray()))
            Assert.Equal("BadOutOfRange", json.RootElement.GetProperty("status").GetString());
        Assert.Single(dispatcher.Commands);

        await client.PublishAsync(new MqttApplicationMessageBuilder()
            .WithTopic("ForgeTest/TestMachine/_cmd/SetTarget")
            .WithPayload(new byte[4097])
            .Build());
        MqttApplicationMessage oversized = await messages.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
        using (JsonDocument json = JsonDocument.Parse(oversized.Payload.ToArray()))
        {
            Assert.Equal("BadInvalidArgument", json.RootElement.GetProperty("status").GetString());
            Assert.Contains("4096", json.RootElement.GetProperty("message").GetString());
        }
        Assert.Single(dispatcher.Commands);
        await client.DisconnectAsync();
    }

    private static MqttApplicationMessage CommandMessage(double hertz) => new MqttApplicationMessageBuilder()
        .WithTopic("ForgeTest/TestMachine/_cmd/SetTarget")
        .WithPayload(JsonSerializer.Serialize(new[] { hertz }))
        .Build();

    private static int ReserveFreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private static async Task<IMqttClient> ConnectAsync(int port)
    {
        IMqttClient client = new MqttClientFactory().CreateMqttClient();
        await client.ConnectAsync(new MqttClientOptionsBuilder()
            .WithClientId($"ForgeProtocolTests-{Guid.NewGuid():N}")
            .WithTcpServer("localhost", port)
            .Build());
        return client;
    }

    private sealed class FakeMachine : ICommandableMachine
    {
        public string Name => "TestMachine";
        public double SimulationTime => 0;
        public IReadOnlyCollection<SimulationTag> Tags { get; } = [];
        public IReadOnlyCollection<MachineCommand> Commands { get; } =
        [
            new("SetTarget", [new("hertz", typeof(double), 0, 50)], outputParameters: [new("applied", typeof(double))]),
        ];
        public void Step(double deltaTimeSeconds) { }
        public MachineCommandResult ExecuteCommand(string name, IReadOnlyDictionary<string, object?> arguments) =>
            throw new NotSupportedException("The integration test uses its dispatcher.");
    }

    private sealed class FakeDispatcher : ICommandDispatcher
    {
        public List<(string Name, IReadOnlyDictionary<string, object?> Arguments)> Commands { get; } = [];
        public Task<MachineCommandResult> DispatchAsync(
            string commandName,
            IReadOnlyDictionary<string, object?> arguments,
            CancellationToken cancellationToken = default)
        {
            Commands.Add((commandName, arguments));
            return Task.FromResult(new MachineCommandResult(CommandStatus.Good, Outputs: [arguments["hertz"]]));
        }

        public Task<MachineCommandResult> WriteTagAsync(string tagPath, object? value, CancellationToken cancellationToken = default) =>
            Task.FromResult(new MachineCommandResult(CommandStatus.BadNotSupported));
    }
}
