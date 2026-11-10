using System.Buffers;
using System.Text.Json;
using IndustrialSimLib;
using MQTTnet;
using MQTTnet.Server;

namespace MqttServerLib;

public sealed class MqttProtocolAdapter(int port, string topicRoot = "IndustrialSim") : IProtocolAdapter, ICommandAwareAdapter
{
    private const int MaxCommandPayloadBytes = 4096;
    private static readonly TimeSpan DispatchTimeout = TimeSpan.FromSeconds(2);
    private readonly MqttServerFactory factory = new();
    private readonly Dictionary<string, string> topics = new(StringComparer.Ordinal);
    private readonly Dictionary<string, MachineCommand> commandTopics = new(StringComparer.Ordinal);
    private MqttServer? server;
    private IMachineModule? machine;
    private ICommandDispatcher? dispatcher;
    private bool allowCommands;

    public string Name => "Mqtt";

    public void UseDispatcher(ICommandDispatcher dispatcher, bool allowCommands)
    {
        ArgumentNullException.ThrowIfNull(dispatcher);
        if (server is not null) throw new InvalidOperationException("Command mode must be configured before the MQTT adapter starts.");
        this.dispatcher = dispatcher;
        this.allowCommands = allowCommands;
    }

    public async Task StartAsync(IMachineModule machine, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(machine);
        if (server is not null) throw new InvalidOperationException("The MQTT adapter is already running.");
        if (allowCommands && dispatcher is null)
            throw new InvalidOperationException("A command dispatcher is required when MQTT commands are enabled.");
        this.machine = machine;

        var optionsBuilder = factory.CreateServerOptionsBuilder()
            .WithDefaultEndpoint()
            .WithDefaultEndpointPort(port);
        if (allowCommands)
        {
            optionsBuilder
                .WithDefaultEndpointBoundIPAddress(System.Net.IPAddress.Loopback)
                .WithDefaultEndpointBoundIPV6Address(System.Net.IPAddress.IPv6Loopback);
        }
        var options = optionsBuilder.Build();
        server = factory.CreateMqttServer(options);

        topics.Clear();
        foreach (var tag in machine.Tags)
            topics[tag.Path] = $"{topicRoot}/{machine.Name}/{tag.Path.Replace('.', '/')}";

        commandTopics.Clear();
        if (allowCommands && machine is ICommandableMachine commandable)
        {
            foreach (MachineCommand command in commandable.Commands)
                commandTopics[$"{topicRoot}/{machine.Name}/_cmd/{command.Name}"] = command;
            server.InterceptingPublishAsync += HandleCommandAsync;
        }

        await server.StartAsync();
    }

    public async Task PublishAsync(CancellationToken cancellationToken = default)
    {
        if (server is null || machine is null)
            throw new InvalidOperationException("The MQTT adapter has not been started.");

        foreach (var tag in machine.Tags)
        {
            if (!topics.TryGetValue(tag.Path, out var topic)) continue;
            var message = new MqttApplicationMessageBuilder()
                .WithTopic(topic)
                .WithPayload(JsonSerializer.Serialize(tag.Value, tag.DataType))
                .WithRetainFlag()
                .Build();
            await server.InjectApplicationMessage(new InjectedMqttApplicationMessage(message));
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        if (server is null) return;
        await server.StopAsync();
        server.Dispose();
        server = null;
        machine = null;
        topics.Clear();
        commandTopics.Clear();
    }

    public async ValueTask DisposeAsync() => await StopAsync();

    private async Task HandleCommandAsync(InterceptingPublishEventArgs eventArgs)
    {
        if (!commandTopics.TryGetValue(eventArgs.ApplicationMessage.Topic, out MachineCommand? command)) return;

        MachineCommandResult result;
        if (eventArgs.ApplicationMessage.Payload.Length > MaxCommandPayloadBytes)
        {
            result = new(CommandStatus.BadInvalidArgument,
                $"Command payload exceeds the {MaxCommandPayloadBytes} byte limit.");
        }
        else try
        {
            using JsonDocument document = JsonDocument.Parse(eventArgs.ApplicationMessage.Payload.ToArray());
            if (document.RootElement.ValueKind != JsonValueKind.Array)
            {
                result = new(CommandStatus.BadInvalidArgument, "The command payload must be a JSON array.");
            }
            else
            {
                JsonElement.ArrayEnumerator values = document.RootElement.EnumerateArray();
                JsonElement[] supplied = values.ToArray();
                if (supplied.Length != command.Parameters.Count)
                {
                    result = new(CommandStatus.BadInvalidArgument,
                        $"Command '{command.Name}' expects {command.Parameters.Count} argument(s), but received {supplied.Length}.");
                }
                else
                {
                    result = await DispatchAsync(command, supplied, eventArgs.CancellationToken);
                }
            }
        }
        catch (JsonException exception)
        {
            result = new(CommandStatus.BadInvalidArgument, $"Invalid JSON command payload: {exception.Message}");
        }

        string resultTopic = $"{eventArgs.ApplicationMessage.Topic}/result";
        byte[] payload = JsonSerializer.SerializeToUtf8Bytes(new
        {
            status = result.Status.ToString(),
            message = result.Message,
            outputs = result.Outputs,
        });
        var message = new MqttApplicationMessageBuilder()
            .WithTopic(resultTopic)
            .WithPayload(payload)
            .Build();
        await server!.InjectApplicationMessage(new InjectedMqttApplicationMessage(message), eventArgs.CancellationToken);
    }

    private async Task<MachineCommandResult> DispatchAsync(
        MachineCommand command,
        IReadOnlyList<JsonElement> supplied,
        CancellationToken cancellationToken)
    {
        var arguments = new Dictionary<string, object?>(StringComparer.Ordinal);
        for (int index = 0; index < command.Parameters.Count; index++)
        {
            MachineCommandParameter parameter = command.Parameters[index];
            object? value;
            try
            {
                value = supplied[index].Deserialize(parameter.DataType);
            }
            catch (JsonException)
            {
                return new(CommandStatus.BadInvalidArgument,
                    $"Argument '{parameter.Name}' must be of type {parameter.DataType.Name}.");
            }

            MachineCommandResult coercion = MachineCommandValidator.Coerce(parameter.DataType, value, out object? coerced);
            if (!coercion.IsGood)
                return new(CommandStatus.BadInvalidArgument,
                    $"Argument '{parameter.Name}' must be of type {parameter.DataType.Name}.");
            arguments.Add(parameter.Name, coerced);
        }

        MachineCommandResult validation = MachineCommandValidator.Validate(command, arguments);
        if (!validation.IsGood) return validation;

        MachineCommandResult result;
        try
        {
            result = await dispatcher!.DispatchAsync(command.Name, arguments, cancellationToken)
                .WaitAsync(DispatchTimeout, cancellationToken);
        }
        catch (TimeoutException)
        {
            return new(CommandStatus.BadTimeout,
                $"The command dispatcher did not respond within {DispatchTimeout.TotalSeconds:0} seconds.");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new(CommandStatus.BadTimeout, "The command dispatch was cancelled.");
        }

        return MachineCommandValidator.ValidateResult(command, result);
    }
}
