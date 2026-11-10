namespace IndustrialSimLib;

public sealed record MachineCommandParameter(
    string Name,
    Type DataType,
    double? Minimum = null,
    double? Maximum = null,
    string? Description = null,
    string? Unit = null);

public sealed record MachineCommand
{
    public string Name { get; }
    public IReadOnlyList<MachineCommandParameter> Parameters { get; }
    public string? Description { get; }
    public IReadOnlyList<MachineCommandParameter> OutputParameters { get; }

    public MachineCommand(
        string name,
        IEnumerable<MachineCommandParameter> parameters,
        string? description = null,
        IEnumerable<MachineCommandParameter>? outputParameters = null)
    {
        Name = name;
        Parameters = parameters.ToArray();
        Description = description;
        OutputParameters = outputParameters?.ToArray() ?? [];
    }
}

public enum CommandStatus
{
    Good,
    BadInvalidState,
    BadOutOfRange,
    BadInvalidArgument,
    BadTimeout,
    BadNotSupported,
}

public sealed record MachineCommandResult
{
    public CommandStatus Status { get; }
    public string? Message { get; }
    public IReadOnlyList<object?> Outputs { get; }
    public bool IsGood => Status == CommandStatus.Good;

    public MachineCommandResult(
        CommandStatus Status,
        string? Message = null,
        IReadOnlyList<object?>? Outputs = null)
    {
        this.Status = Status;
        this.Message = Message;
        this.Outputs = Outputs ?? [];
    }
}

public interface ICommandableMachine : IMachineModule
{
    IReadOnlyCollection<MachineCommand> Commands { get; }
    MachineCommandResult ExecuteCommand(string name, IReadOnlyDictionary<string, object?> arguments);
}
