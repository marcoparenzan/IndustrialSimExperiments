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
            if (IsNonFinite(value))
                return Invalid($"Argument '{parameter.Name}' must be finite.");

            MachineCommandResult range = ValidateRange(
                $"Argument '{parameter.Name}'", value, parameter.Minimum, parameter.Maximum);
            if (!range.IsGood) return range;
        }

        return new(CommandStatus.Good);
    }

    public static MachineCommandResult ValidateResult(MachineCommand command, MachineCommandResult result)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(result);
        if (!result.IsGood) return result;

        if (result.Outputs.Count != command.OutputParameters.Count)
            return Invalid($"Command '{command.Name}' declares {command.OutputParameters.Count} output(s), but returned {result.Outputs.Count}.");

        for (int index = 0; index < command.OutputParameters.Count; index++)
        {
            MachineCommandParameter descriptor = command.OutputParameters[index];
            object? value = result.Outputs[index];
            if (value is null || !descriptor.DataType.IsInstanceOfType(value))
                return Invalid($"Output '{descriptor.Name}' must be of type {descriptor.DataType.Name}.");
        }

        return result;
    }

    public static MachineCommandResult ValidateWrite(SimulationTag tag, object? value) =>
        ValidateWrite(tag, value, out _);

    public static MachineCommandResult ValidateWrite(SimulationTag tag, object? value, out object? coerced)
    {
        ArgumentNullException.ThrowIfNull(tag);

        MachineCommandResult coercion = Coerce(tag.DataType, value, out coerced);
        if (!coercion.IsGood)
            return Invalid($"Tag '{tag.Path}' must be of type {tag.DataType.Name}.");
        if (IsNonFinite(coerced))
            return Invalid($"Tag '{tag.Path}' must be finite.");

        return ValidateRange($"Tag '{tag.Path}'", coerced!, tag.Minimum, tag.Maximum);
    }

    public static MachineCommandResult Coerce(Type targetType, object? value, out object? coerced)
    {
        ArgumentNullException.ThrowIfNull(targetType);
        coerced = null;
        if (value is null) return Invalid($"Value must be of type {targetType.Name}.");
        if (targetType.IsInstanceOfType(value))
        {
            coerced = value;
            return new(CommandStatus.Good);
        }

        Type sourceType = value.GetType();
        if (!IsImplicitNumericWidening(sourceType, targetType))
            return Invalid($"Value must be of type {targetType.Name}.");

        try
        {
            object converted = Convert.ChangeType(value, targetType, CultureInfo.InvariantCulture);
            if (!PreservesNumericValue(value, converted))
                return Invalid($"Value cannot be converted to {targetType.Name} without losing information.");
            coerced = converted;
            return new(CommandStatus.Good);
        }
        catch (Exception exception) when (exception is InvalidCastException or FormatException or OverflowException)
        {
            return Invalid($"Value cannot be converted to {targetType.Name} without losing information.");
        }
    }

    private static MachineCommandResult ValidateRange(
        string subject,
        object value,
        double? minimum,
        double? maximum)
    {
        if (minimum is null && maximum is null) return new(CommandStatus.Good);
        if (minimum > maximum) return Invalid($"{subject} has an invalid range definition.");

        double number;
        try { number = Convert.ToDouble(value, CultureInfo.InvariantCulture); }
        catch (Exception exception) when (exception is FormatException or InvalidCastException or OverflowException)
        {
            return Invalid($"{subject} must be numeric when a range is declared.");
        }

        if (!double.IsFinite(number)) return Invalid($"{subject} must be finite.");
        if (minimum is double lower && number < lower || maximum is double upper && number > upper)
            return new(CommandStatus.BadOutOfRange,
                $"{subject} must be between {minimum?.ToString(CultureInfo.InvariantCulture) ?? "-infinity"} and {maximum?.ToString(CultureInfo.InvariantCulture) ?? "infinity"}.");
        return new(CommandStatus.Good);
    }

    private static bool IsNonFinite(object? value) =>
        value is double doubleValue && !double.IsFinite(doubleValue) ||
        value is float floatValue && !float.IsFinite(floatValue);

    private static bool PreservesNumericValue(object source, object converted)
    {
        if (source is float && converted is double) return true;
        if (source is float or double || converted is float or double)
        {
            try
            {
                return Convert.ToDecimal(source, CultureInfo.InvariantCulture) ==
                    Convert.ToDecimal(converted, CultureInfo.InvariantCulture);
            }
            catch (OverflowException)
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsImplicitNumericWidening(Type source, Type target) =>
        (Type.GetTypeCode(source), Type.GetTypeCode(target)) switch
        {
            (TypeCode.SByte, TypeCode.Int16 or TypeCode.Int32 or TypeCode.Int64 or TypeCode.Single or TypeCode.Double or TypeCode.Decimal) => true,
            (TypeCode.Byte, TypeCode.Int16 or TypeCode.UInt16 or TypeCode.Int32 or TypeCode.UInt32 or TypeCode.Int64 or TypeCode.UInt64 or TypeCode.Single or TypeCode.Double or TypeCode.Decimal) => true,
            (TypeCode.Int16, TypeCode.Int32 or TypeCode.Int64 or TypeCode.Single or TypeCode.Double or TypeCode.Decimal) => true,
            (TypeCode.UInt16, TypeCode.Int32 or TypeCode.UInt32 or TypeCode.Int64 or TypeCode.UInt64 or TypeCode.Single or TypeCode.Double or TypeCode.Decimal) => true,
            (TypeCode.Int32, TypeCode.Int64 or TypeCode.Single or TypeCode.Double or TypeCode.Decimal) => true,
            (TypeCode.UInt32, TypeCode.Int64 or TypeCode.UInt64 or TypeCode.Single or TypeCode.Double or TypeCode.Decimal) => true,
            (TypeCode.Int64, TypeCode.Single or TypeCode.Double or TypeCode.Decimal) => true,
            (TypeCode.UInt64, TypeCode.Single or TypeCode.Double or TypeCode.Decimal) => true,
            (TypeCode.Char, TypeCode.UInt16 or TypeCode.Int32 or TypeCode.UInt32 or TypeCode.Int64 or TypeCode.UInt64 or TypeCode.Single or TypeCode.Double or TypeCode.Decimal) => true,
            (TypeCode.Single, TypeCode.Double) => true,
            _ => false,
        };

    private static MachineCommandResult Invalid(string message) =>
        new(CommandStatus.BadInvalidArgument, message);
}
