using IndustrialSimLib;
using Opc.Ua;
using Opc.Ua.Server;

namespace OpcUaServerLib;

public sealed class OpcUaProtocolAdapter(string endpointUrl) : IProtocolAdapter, ICommandAwareAdapter, IAlarmAwareAdapter
{
    private static readonly TimeSpan DispatchTimeout = TimeSpan.FromSeconds(2);
    private readonly Dictionary<string, BaseDataVariableState> nodes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (MachineAlarm Alarm, AlarmConditionState Condition)> alarms = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (bool Active, bool Acked)> reported = new(StringComparer.Ordinal);
    private MyOpcUaServerHost? host;
    private AlarmBook? book;
    private bool ownBook; // without a host, the adapter keeps the alarm state itself
    private MyNodeManager? manager;
    private IMachineModule? machine;
    private ICommandDispatcher? dispatcher;
    private bool allowCommands;

    public string Name => "OpcUa";

    public void UseDispatcher(ICommandDispatcher dispatcher, bool allowCommands)
    {
        ArgumentNullException.ThrowIfNull(dispatcher);
        if (host is not null) throw new InvalidOperationException("Command mode must be configured before the OPC UA adapter starts.");
        this.dispatcher = dispatcher;
        this.allowCommands = allowCommands;
    }

    public void UseAlarms(AlarmBook? alarms)
    {
        if (host is not null) throw new InvalidOperationException("Alarms must be configured before the OPC UA adapter starts.");
        book = alarms;
        ownBook = false;
    }

    public async Task StartAsync(IMachineModule machine, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(machine);
        if (host is not null) throw new InvalidOperationException("The OPC UA adapter is already running.");
        if (allowCommands && dispatcher is null)
            throw new InvalidOperationException("A command dispatcher is required when OPC UA commands are enabled.");
        this.machine = machine;
        if ((book is null || ownBook) && machine is IAlarmingMachine alarming)
        {
            book = new AlarmBook(alarming.Alarms);
            ownBook = true;
        }

        string effectiveEndpoint = allowCommands ? LoopbackEndpoint(endpointUrl) : endpointUrl;
        host = await MyOpcUaServerHost.StartAsync(machine.Name, effectiveEndpoint, (server, configuration) =>
        {
            manager = new MyNodeManager(server, configuration, machine.Name,
                $"urn:IndustrialSim:{machine.Name}", BuildAddressSpace);
            manager.SystemContext.NodeIdFactory = manager;
            return manager;
        });
    }

    public Task PublishAsync(CancellationToken cancellationToken = default)
    {
        if (machine is null || manager is null)
            throw new InvalidOperationException("The OPC UA adapter has not been started.");

        foreach (var tag in machine.Tags)
        {
            if (!nodes.TryGetValue(tag.Path, out var node)) continue;
            node.Value = tag.Value;
            node.Timestamp = DateTime.UtcNow;
            node.ClearChangeMasks(manager.SystemContext, false);
        }
        PublishAlarms();
        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        if (host is null) return;
        await host.StopAsync();
        host = null;
        manager = null;
        machine = null;
        nodes.Clear();
        alarms.Clear();
        reported.Clear();
    }

    public async ValueTask DisposeAsync() => await StopAsync();

    private void BuildAddressSpace(NodeState root)
    {
        if (machine is null) return;
        var folders = new Dictionary<string, NodeState>(StringComparer.Ordinal) { [string.Empty] = root };
        foreach (var tag in machine.Tags)
        {
            string[] parts = tag.Path.Split('.', StringSplitOptions.RemoveEmptyEntries);
            NodeState parent = root;
            string folderPath = string.Empty;
            for (int index = 0; index < parts.Length - 1; index++)
            {
                folderPath = string.IsNullOrEmpty(folderPath) ? parts[index] : $"{folderPath}.{parts[index]}";
                if (!folders.TryGetValue(folderPath, out var folder))
                {
                    folder = parent.AddFolder(parts[index]);
                    folders.Add(folderPath, folder);
                }
                parent = folder;
            }
            nodes.Add(tag.Path, CreateVariable(parent, parts[^1], tag));
        }

        if (allowCommands && machine is ICommandableMachine commandable && commandable.Commands.Count > 0)
            CreateCommands(root, commandable.Commands);

        if (machine is IAlarmingMachine alarming && alarming.Alarms.Count > 0)
            CreateAlarms(root, alarming.Alarms);
    }

    private void CreateAlarms(NodeState root, IReadOnlyCollection<MachineAlarm> declared)
    {
        ServerSystemContext context = manager!.SystemContext;
        ((BaseObjectState)root).EventNotifier = EventNotifiers.SubscribeToEvents;
        NodeState folder = root.AddFolder("Alarms");
        foreach (MachineAlarm alarm in declared)
        {
            var condition = new AlarmConditionState(folder)
            {
                SymbolicName = alarm.Name,
                ReferenceTypeId = ReferenceTypeIds.HasComponent,
            };
            condition.Create(context,
                new NodeId($"{folder.NodeId.Identifier}.{alarm.Name}", folder.NodeId.NamespaceIndex),
                new QualifiedName(alarm.Name, folder.BrowseName.NamespaceIndex), alarm.Name, true);
            condition.EventType.Value = condition.TypeDefinitionId;
            condition.SourceNode.Value = root.NodeId;
            condition.SourceName.Value = root.BrowseName.Name;
            condition.ConditionName.Value = alarm.Name;
            condition.ConditionClassId.Value = ObjectTypeIds.ProcessConditionClassType;
            condition.ConditionClassName.Value = "Process";
            condition.BranchId.Value = NodeId.Null;
            condition.SetEnableState(context, true);
            condition.SetActiveState(context, false);
            condition.SetAcknowledgedState(context, true);
            condition.SetSeverity(context, (EventSeverity)alarm.Severity);
            condition.Message.Value = alarm.Message;
            condition.Quality.Value = StatusCodes.Good;
            condition.Retain.Value = false;
            // Acknowledging changes the alarm only, never the machine, so it is allowed without commands.
            condition.OnAcknowledge = (_, state, _, _) =>
            {
                book?.Acknowledge(alarm.Name, "OPC UA");
                var acknowledged = (AlarmConditionState)state;
                acknowledged.Retain.Value = acknowledged.ActiveState.Id.Value;
                return ServiceResult.Good;
            };
            folder.AddChild(condition);
            alarms.Add(alarm.Name, (alarm, condition));
        }
    }

    private void PublishAlarms()
    {
        if (alarms.Count == 0 || book is null || machine is not IAlarmingMachine alarming) return;
        if (ownBook) book.Update(alarming.ActiveAlarms, machine.SimulationTime);
        ServerSystemContext context = manager!.SystemContext;
        // Never wait for the lock: a client's write holds it while it waits for this thread. What has changed is still
        // different from what was reported, so it goes out at the next step.
        if (!Monitor.TryEnter(manager.Lock)) return;
        try
        {
            foreach ((MachineAlarm alarm, AlarmConditionState condition) in alarms.Values)
            {
                if (book.Find(alarm.Name) is not { } state) continue;
                bool isActive = state.Active;
                if (isActive != condition.ActiveState.Id.Value) condition.SetActiveState(context, isActive);
                if (state.Acknowledged != condition.AckedState.Id.Value)
                    condition.SetAcknowledgedState(context, state.Acknowledged);
                // An acknowledgement, from here or from the studio, is a change to notify too.
                var now = (isActive, state.Acknowledged);
                if (now == reported.GetValueOrDefault(alarm.Name, (false, true))) continue;
                reported[alarm.Name] = now;
                condition.Retain.Value = isActive || !condition.AckedState.Id.Value;
                condition.EventId.Value = Guid.NewGuid().ToByteArray();
                condition.Time.Value = DateTime.UtcNow;
                condition.ReceiveTime.Value = condition.Time.Value;
                condition.Message.Value = alarm.Message;
                condition.ClearChangeMasks(context, true);
                var snapshot = new InstanceStateSnapshot();
                snapshot.Initialize(context, condition);
                condition.ReportEvent(context, snapshot);
            }
        }
        finally { Monitor.Exit(manager.Lock); }
    }

    private BaseDataVariableState CreateVariable(NodeState parent, string name, SimulationTag tag)
    {
        bool isArray = tag.DataType.IsArray;
        Type elementType = isArray ? tag.DataType.GetElementType()! : tag.DataType;
        bool writable = allowCommands && tag.IsWritable;
        var node = new BaseDataVariableState(parent)
        {
            SymbolicName = name,
            ReferenceTypeId = ReferenceTypeIds.Organizes,
            TypeDefinitionId = VariableTypeIds.BaseDataVariableType,
            NodeId = new NodeId($"{parent.NodeId.Identifier}.{name}", parent.NodeId.NamespaceIndex),
            BrowseName = new QualifiedName(name, parent.BrowseName.NamespaceIndex),
            DisplayName = name,
            DataType = OpcDataType(elementType),
            ValueRank = isArray ? ValueRanks.OneDimension : ValueRanks.Scalar,
            AccessLevel = writable ? AccessLevels.CurrentReadOrWrite : AccessLevels.CurrentRead,
            UserAccessLevel = writable ? AccessLevels.CurrentReadOrWrite : AccessLevels.CurrentRead,
            Value = tag.Value
        };
        if (writable)
        {
            node.OnWriteValue = (ISystemContext context, NodeState state, NumericRange range, QualifiedName encoding,
                ref object value, ref StatusCode status, ref DateTime timestamp) =>
            {
                if (range != NumericRange.Empty) return StatusCodes.BadIndexRangeInvalid;
                MachineCommandResult validation = MachineCommandValidator.ValidateWrite(tag, value, out object? coerced);
                if (!validation.IsGood) return OpcStatus(validation.Status);

                MachineCommandResult result = AwaitDispatch(() => dispatcher!.WriteTagAsync(tag.Path, coerced));
                if (result.IsGood)
                {
                    value = coerced!;
                    timestamp = DateTime.UtcNow;
                }
                return OpcStatus(result.Status);
            };
        }
        parent.AddChild(node);   // the aggregated child already yields the Organizes reference (an explicit AddReference would list it twice)
        return node;
    }

    private void CreateCommands(NodeState root, IReadOnlyCollection<MachineCommand> commands)
    {
        NodeState folder = root.AddFolder("Commands");
        foreach (MachineCommand command in commands)
        {
            var method = new MethodState(folder)
            {
                SymbolicName = command.Name,
                NodeId = new NodeId($"{folder.NodeId.Identifier}.{command.Name}", folder.NodeId.NamespaceIndex),
                BrowseName = new QualifiedName(command.Name, folder.BrowseName.NamespaceIndex),
                DisplayName = command.Name,
                Description = command.Description,
                ReferenceTypeId = ReferenceTypeIds.HasComponent,
                Executable = true,
                UserExecutable = true,
            };
            method.InputArguments = CreateArguments(method, BrowseNames.InputArguments, command.Parameters);
            method.OutputArguments = CreateArguments(method, BrowseNames.OutputArguments, command.OutputParameters);
            method.OnCallMethod = (ISystemContext context, MethodState state, IList<object> input, IList<object> output) =>
                Call(command, input, output);
            folder.AddChild(method);
        }
    }

    private ServiceResult Call(MachineCommand command, IList<object> input, IList<object> output)
    {
        if (input.Count != command.Parameters.Count) return StatusCodes.BadInvalidArgument;

        var arguments = new Dictionary<string, object?>(StringComparer.Ordinal);
        for (int index = 0; index < command.Parameters.Count; index++)
        {
            MachineCommandParameter parameter = command.Parameters[index];
            MachineCommandResult coercion = MachineCommandValidator.Coerce(parameter.DataType, input[index], out object? coerced);
            if (!coercion.IsGood) return OpcStatus(coercion.Status);
            arguments.Add(parameter.Name, coerced);
        }

        MachineCommandResult validation = MachineCommandValidator.Validate(command, arguments);
        if (!validation.IsGood) return OpcStatus(validation.Status);

        MachineCommandResult result = AwaitDispatch(() => dispatcher!.DispatchAsync(command.Name, arguments));
        result = MachineCommandValidator.ValidateResult(command, result);
        if (!result.IsGood) return OpcStatus(result.Status);

        for (int index = 0; index < result.Outputs.Count; index++) output[index] = result.Outputs[index]!;
        return ServiceResult.Good;
    }

    private static PropertyState<Argument[]> CreateArguments(
        MethodState method,
        string name,
        IReadOnlyList<MachineCommandParameter> parameters) => new(method)
    {
        SymbolicName = name,
        NodeId = new NodeId($"{method.NodeId.Identifier}.{name}", method.NodeId.NamespaceIndex),
        BrowseName = new QualifiedName(name),
        DisplayName = name,
        ReferenceTypeId = ReferenceTypeIds.HasProperty,
        TypeDefinitionId = VariableTypeIds.PropertyType,
        DataType = DataTypeIds.Argument,
        ValueRank = ValueRanks.OneDimension,
        AccessLevel = AccessLevels.CurrentRead,
        UserAccessLevel = AccessLevels.CurrentRead,
        Value = parameters.Select(parameter => new Argument
        {
            Name = parameter.Name,
            DataType = OpcDataType(parameter.DataType),
            ValueRank = ValueRanks.Scalar,
            Description = ArgumentDescription(parameter),
        }).ToArray(),
    };

    private static string ArgumentDescription(MachineCommandParameter parameter)
    {
        string description = parameter.Description ?? parameter.Name;
        return string.IsNullOrWhiteSpace(parameter.Unit) ? description : $"{description} ({parameter.Unit})";
    }

    private static string LoopbackEndpoint(string endpoint)
    {
        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out Uri? uri) || uri.Scheme != "opc.tcp")
            throw new InvalidOperationException($"Invalid OPC UA endpoint '{endpoint}'.");
        bool loopback = uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
            System.Net.IPAddress.TryParse(uri.Host, out System.Net.IPAddress? address) && System.Net.IPAddress.IsLoopback(address);
        if (!loopback)
            throw new InvalidOperationException("OPC UA commands require a loopback endpoint (localhost, 127.0.0.1 or ::1).");
        return new UriBuilder(uri) { Host = "127.0.0.1" }.Uri.AbsoluteUri;
    }

    private static MachineCommandResult AwaitDispatch(Func<Task<MachineCommandResult>> dispatch)
    {
        try
        {
            return dispatch().WaitAsync(DispatchTimeout).GetAwaiter().GetResult();
        }
        catch (TimeoutException)
        {
            return new(CommandStatus.BadTimeout, $"The command dispatcher did not respond within {DispatchTimeout.TotalSeconds:0} seconds.");
        }
        catch (OperationCanceledException)
        {
            return new(CommandStatus.BadTimeout, "The command dispatch was cancelled.");
        }
    }

    internal static StatusCode OpcStatus(CommandStatus status) => status switch
    {
        CommandStatus.Good => StatusCodes.Good,
        CommandStatus.BadInvalidState => StatusCodes.BadInvalidState,
        CommandStatus.BadOutOfRange => StatusCodes.BadOutOfRange,
        CommandStatus.BadInvalidArgument => StatusCodes.BadInvalidArgument,
        CommandStatus.BadTimeout => StatusCodes.BadTimeout,
        CommandStatus.BadNotSupported => StatusCodes.BadNotSupported,
        _ => StatusCodes.BadUnexpectedError,
    };

    private static NodeId OpcDataType(Type type) => type == typeof(bool) ? DataTypeIds.Boolean
        : type == typeof(int) ? DataTypeIds.Int32
        : type == typeof(long) ? DataTypeIds.Int64
        : type == typeof(float) ? DataTypeIds.Float
        : type == typeof(double) ? DataTypeIds.Double
        : type == typeof(string) ? DataTypeIds.String
        : throw new NotSupportedException($"OPC UA type not supported: {type.FullName}");
}
