namespace IndustrialSimLib;

/// <summary>An alarm a machine can raise. Severity goes from 1 to 1000, as in OPC UA.</summary>
public sealed record MachineAlarm(string Name, ushort Severity, string Message);

public interface IAlarmingMachine : IMachineModule
{
    IReadOnlyCollection<MachineAlarm> Alarms { get; }

    /// <summary>The names of the alarms that are active now.</summary>
    IReadOnlySet<string> ActiveAlarms { get; }
}
