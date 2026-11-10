using System.Globalization;

namespace IndustrialSimLib;

public static class MachineCommandValidator
{
    public static MachineCommandResult Validate(
        MachineCommand command,
        IReadOnlyDictionary<string, object?> arguments)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(arguments);

        if (arguments.Count != command.Parameters.Count)
            return Invalid($"Command '{command.Name}' expects {command.Parameters.Count} argument(s), but received {arguments.Count}.");

        foreach (MachineCommandParameter parameter in command.Parameters)
        {
            if (!arguments.TryGetValue(parameter.Name, out object? value))
                return Invalid($"Argument '{parameter.Name}' is required for command '{command.Name}'.");
            if (value is null || !parameter.DataType.IsInstanceOfType(value))
                return Invalid($"Argument '{parameter.Name}' must be of type {parameter.DataType.Name}.");
            if (parameter.Minimum is null && parameter.Maximum is null) continue;
            if (parameter.Minimum > parameter.Maximum)
                return Invalid($"Argument '{parameter.Name}' has an invalid range definition.");

            double number;
            try { number = Convert.ToDouble(value, CultureInfo.InvariantCulture); }
            catch (Exception exception) when (exception is FormatException or InvalidCastException or OverflowException)
            {
                return Invalid($"Argument '{parameter.Name}' must be numeric when a range is declared.");
            }

            if (!double.IsFinite(number))
                return Invalid($"Argument '{parameter.Name}' must be finite.");
            if (parameter.Minimum is double minimum && number < minimum ||
                parameter.Maximum is double maximum && number > maximum)
                return new(CommandStatus.BadOutOfRange,
                    $"Argument '{parameter.Name}' must be between {parameter.Minimum?.ToString(CultureInfo.InvariantCulture) ?? "-infinity"} and {parameter.Maximum?.ToString(CultureInfo.InvariantCulture) ?? "infinity"}.");
        }

        return new(CommandStatus.Good);
    }

    private static MachineCommandResult Invalid(string message) =>
        new(CommandStatus.BadInvalidArgument, message);
}
