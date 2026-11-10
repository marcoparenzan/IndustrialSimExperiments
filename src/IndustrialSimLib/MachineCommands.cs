namespace IndustrialSimLib;

public sealed record MachineCommandParameter(
    string Name,
    Type DataType,
    double? Minimum = null,
    double? Maximum = null);

public sealed record MachineCommand
{
    public string Name { get; }
    public IReadOnlyList<MachineCommandParameter> Parameters { get; }

    public MachineCommand(string name, IEnumerable<MachineCommandParameter> parameters)
    {
        Name = name;
        Parameters = parameters.ToArray();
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

public sealed record MachineCommandResult(CommandStatus Status, string? Message = null)
{
    public bool IsGood => Status == CommandStatus.Good;
}

public interface ICommandableMachine : IMachineModule
{
    IReadOnlyCollection<MachineCommand> Commands { get; }
    MachineCommandResult ExecuteCommand(string name, IReadOnlyDictionary<string, object?> arguments);
}
