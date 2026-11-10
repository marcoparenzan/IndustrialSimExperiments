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

    [Fact]
    public void CommandDescriptorAndResult_DeclareAndValidateTypedOutputs()
    {
        var command = new MachineCommand(
            "ApplyRecipe",
            [new MachineCommandParameter("target", typeof(double))],
            "Applies a target recipe.",
            [new MachineCommandParameter("acceptedTarget", typeof(double))]);

        Assert.Equal("Applies a target recipe.", command.Description);
        Assert.Equal("acceptedTarget", Assert.Single(command.OutputParameters).Name);

        Assert.Equal(CommandStatus.Good,
            MachineCommandValidator.ValidateResult(command, new(CommandStatus.Good, Outputs: [25.0])).Status);
        Assert.Equal(CommandStatus.BadInvalidArgument,
            MachineCommandValidator.ValidateResult(command, new(CommandStatus.Good, Outputs: [])).Status);
        Assert.Equal(CommandStatus.BadInvalidArgument,
            MachineCommandValidator.ValidateResult(command, new(CommandStatus.Good, Outputs: [25])).Status);
        Assert.Equal(CommandStatus.BadTimeout,
            MachineCommandValidator.ValidateResult(command, new(CommandStatus.BadTimeout)).Status);
    }

    [Fact]
    public void Validator_RejectsNonFiniteFloatingPointWithoutARange()
    {
        var doubleCommand = new MachineCommand("SetDouble", [new MachineCommandParameter("value", typeof(double))]);
        var floatCommand = new MachineCommand("SetFloat", [new MachineCommandParameter("value", typeof(float))]);

        Assert.Equal(CommandStatus.BadInvalidArgument,
            MachineCommandValidator.Validate(doubleCommand, new Dictionary<string, object?> { ["value"] = double.NaN }).Status);
        Assert.Equal(CommandStatus.BadInvalidArgument,
            MachineCommandValidator.Validate(floatCommand, new Dictionary<string, object?> { ["value"] = float.NegativeInfinity }).Status);
    }

    [Fact]
    public void Coerce_AllowsOnlyLosslessNumericWidening()
    {
        Assert.Equal(CommandStatus.Good, MachineCommandValidator.Coerce(typeof(double), 25, out object? widened).Status);
        Assert.Equal(25.0, widened);
        Assert.Equal(CommandStatus.Good, MachineCommandValidator.Coerce(typeof(long), 25, out object? integral).Status);
        Assert.Equal(25L, integral);
        Assert.Equal(CommandStatus.BadInvalidArgument,
            MachineCommandValidator.Coerce(typeof(double), long.MaxValue, out _).Status);
        Assert.Equal(CommandStatus.BadInvalidArgument,
            MachineCommandValidator.Coerce(typeof(double), "25", out _).Status);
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
