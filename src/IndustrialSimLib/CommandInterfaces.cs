namespace IndustrialSimLib;

public interface ICommandDispatcher
{
    Task<MachineCommandResult> DispatchAsync(
        string commandName,
        IReadOnlyDictionary<string, object?> arguments,
        CancellationToken cancellationToken = default);

    Task<MachineCommandResult> WriteTagAsync(
        string tagPath,
        object? value,
        CancellationToken cancellationToken = default);
}

public interface ICommandAwareAdapter
{
    void UseDispatcher(ICommandDispatcher dispatcher, bool allowCommands);
}
