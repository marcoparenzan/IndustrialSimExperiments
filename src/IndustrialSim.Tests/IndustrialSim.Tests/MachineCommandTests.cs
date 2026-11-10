using IndustrialSimLib;

namespace IndustrialSim.Tests;

public sealed class MachineCommandTests
{
    private static readonly MachineCommand SetTarget = new(
        "SetTargetFrequency",
        [new MachineCommandParameter("hertz", typeof(double), 0, 50)]);

    [Fact]
    public void Validator_AcceptsArgumentsThatMatchTheContract()
    {
        MachineCommandResult result = MachineCommandValidator.Validate(
            SetTarget,
            new Dictionary<string, object?> { ["hertz"] = 25.0 });

        Assert.Equal(CommandStatus.Good, result.Status);
        Assert.True(result.IsGood);
    }

    [Theory]
    [InlineData(-0.01)]
    [InlineData(50.01)]
    public void Validator_RejectsValuesOutsideTheRange(double value)
    {
        MachineCommandResult result = MachineCommandValidator.Validate(
            SetTarget,
            new Dictionary<string, object?> { ["hertz"] = value });

        Assert.Equal(CommandStatus.BadOutOfRange, result.Status);
        Assert.Contains("hertz", result.Message);
    }

    [Fact]
    public void Validator_RejectsWrongCountNameTypeAndNonFiniteNumber()
    {
        Assert.Equal(CommandStatus.BadInvalidArgument, Validate([]).Status);
        Assert.Equal(CommandStatus.BadInvalidArgument, Validate(new() { ["rpm"] = 20.0 }).Status);
        Assert.Equal(CommandStatus.BadInvalidArgument, Validate(new() { ["hertz"] = 20 }).Status);
        Assert.Equal(CommandStatus.BadInvalidArgument, Validate(new() { ["hertz"] = double.NaN }).Status);
    }

    [Fact]
    public void FakeMachine_UsesTheSharedValidatorBeforeApplyingACommand()
    {
        var machine = new FakeMachine();

        MachineCommandResult bad = machine.ExecuteCommand("SetTargetFrequency", new Dictionary<string, object?> { ["hertz"] = 60.0 });
        Assert.Equal(CommandStatus.BadOutOfRange, bad.Status);
        Assert.Equal(0, machine.TargetFrequency);

        MachineCommandResult good = machine.ExecuteCommand("SetTargetFrequency", new Dictionary<string, object?> { ["hertz"] = 35.0 });
        MachineCommandResult unknown = machine.ExecuteCommand("Missing", new Dictionary<string, object?>());

        Assert.Equal(CommandStatus.Good, good.Status);
        Assert.Equal(35, machine.TargetFrequency);
        Assert.Equal(CommandStatus.BadNotSupported, unknown.Status);
    }

    [Fact]
    public void CommandStatuses_IncludeEveryWireLevelOutcome()
    {
        CommandStatus[] expected =
        [
            CommandStatus.Good,
            CommandStatus.BadInvalidState,
            CommandStatus.BadOutOfRange,
            CommandStatus.BadInvalidArgument,
            CommandStatus.BadTimeout,
            CommandStatus.BadNotSupported,
        ];

        Assert.Equal(expected, Enum.GetValues<CommandStatus>());
    }

    private static MachineCommandResult Validate(Dictionary<string, object?> arguments) =>
        MachineCommandValidator.Validate(SetTarget, arguments);

    private sealed class FakeMachine : ICommandableMachine
    {
        public string Name => "Fake";
        public double SimulationTime => 0;
        public IReadOnlyCollection<SimulationTag> Tags => [];
        public IReadOnlyCollection<MachineCommand> Commands => [SetTarget];
        public double TargetFrequency { get; private set; }
        public void Step(double deltaTimeSeconds) { }

        public MachineCommandResult ExecuteCommand(string name, IReadOnlyDictionary<string, object?> arguments)
        {
            MachineCommand? command = Commands.SingleOrDefault(candidate => candidate.Name == name);
            if (command is null) return new(CommandStatus.BadNotSupported, $"Command '{name}' is not supported.");
            MachineCommandResult validation = MachineCommandValidator.Validate(command, arguments);
            if (!validation.IsGood) return validation;
            TargetFrequency = (double)arguments["hertz"]!;
            return new(CommandStatus.Good);
        }
    }
}
