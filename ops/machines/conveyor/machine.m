function component = conveyor_component(options)
    settings = options;
    settings.gravityMetersPerSecondSquared = 9.81;
    settings.baseLoadTorqueNm = 3.0;
    settings.defaultAccelerationHzPerSecond = 10.0;
    settings.radiansPerSecondPerRpm = 2.0 * pi / 60.0;
    settings.controlSource = 'setpoint';
    settings.analogInputMode = 'voltage0to10';
    if settings.segmentCount <= 0.0, error('Conveyor segmentCount must be positive.'); end
    if settings.lengthMeters <= 0.0, error('Conveyor lengthMeters must be positive.'); end
    if settings.packageSpawnPeriodSeconds <= 0.0, error('Conveyor packageSpawnPeriodSeconds must be positive.'); end

    state = conveyor_initial_state(settings);
    phases = {'spawn', 'supply', 'vfd.control', 'motor', 'vfd.protection', 'move'};
    tags = conveyor_tags(settings);
    commands = conveyor_commands(settings);
    alarms = conveyor_alarms(settings);
    component = struct( ...
        'name', 'Conveyor', ...
        'settings', settings, ...
        'state', state, ...
        'inputs', struct(), ...
        'outputs', struct(), ...
        'phases', {phases}, ...
        'step', @conveyor_step, ...
        'tags', {tags}, ...
        'commands', {commands}, ...
        'writeTag', @conveyor_write_tag, ...
        'alarms', {alarms});
end

function state = conveyor_initial_state(settings)
    state = struct();
    state.settings = settings;
    state.sim = struct('time', 0.0, 'running', logical(1), 'activeTrip', '');
    state.nextPackageSpawnTime = 0.0;
    state.supply = supply_component();
    state.packages = {};
    state.packageCount = 0.0;
    state.packagePositions = zeros(1, 0);
    state.packageMasses = zeros(1, 0);
    state.activeFaults = '';
    state.activeAlarms = '';
    state.segments = cell(1, settings.segmentCount);
    segmentLengthMeters = settings.lengthMeters / settings.segmentCount;
    for segmentIndex = 1:settings.segmentCount
        vfd = vfd_component();
        vfd.settings.accelerationHzPerSecond = settings.defaultAccelerationHzPerSecond;
        vfd.settings.decelerationHzPerSecond = settings.vfdDecelHzPerSecond;
        vfd.settings.brakingResistorOhms = settings.vfdBrakingResistorOhms;
        vfd.settings.controlSource = settings.controlSource;
        vfd.settings.analogInputMode = settings.analogInputMode;
        if isfield(settings, 'standstillHoldSeconds')
            vfd.settings.standstillHoldSeconds = settings.standstillHoldSeconds;
        end
        vfd.state.targetFrequencyHz = settings.targetFrequencyHz;
        motor = motor_component();
        motor.settings.constantLoadTorqueNm = settings.baseLoadTorqueNm;
        segment = struct( ...
            'index', segmentIndex - 1.0, ...
            'startMeters', (segmentIndex - 1.0) * segmentLengthMeters, ...
            'endMeters', segmentIndex * segmentLengthMeters, ...
            'baseLoadTorqueNm', settings.baseLoadTorqueNm, ...
            'lastBeltSpeedMetersPerSecond', 0.0, ...
            'stalledSeconds', 0.0, ...
            'currentHighSeconds', 0.0, ...
            'vfd', vfd, ...
            'motor', motor);
        state.segments{segmentIndex} = segment;
    end
end

function state = conveyor_step(state, dt)
    state.sim.time = state.sim.time + dt;
    state = conveyor_spawn_packages(state);
    state.supply = supply_step_phase(state.supply, dt);

    for segmentIndex = 1:state.settings.segmentCount
        segment = state.segments{segmentIndex};
        segment.vfd.inputs.supplyVoltageLL = state.supply.outputs.lineLineVoltage;
        segment.vfd.inputs.supplyFrequencyHz = state.supply.outputs.frequencyHz;
        [segment.vfd, state.sim, tripRequest] = vfd_control_phase(segment.vfd, state.sim, dt);
        state.sim = conveyor_latch_trip(state.sim, tripRequest);

        segment.motor.inputs.driveFrequencyHz = segment.vfd.outputs.outputFrequencyHz;
        segment.motor.inputs.driveVoltageLL = segment.vfd.outputs.outputVoltageLL;
        beltSpeed = conveyor_belt_speed(state.settings, segment.motor.state.speedRpm);
        beltAcceleration = (beltSpeed - segment.lastBeltSpeedMetersPerSecond) / dt;
        segment.lastBeltSpeedMetersPerSecond = beltSpeed;
        packageMassKg = conveyor_package_mass_in_segment(state.packages, segment.startMeters, segment.endMeters);
        packageForceN = packageMassKg * state.settings.gravityMetersPerSecondSquared * ...
            state.settings.rollingCoefficient + packageMassKg * beltAcceleration;
        packageTorqueNm = packageForceN * state.settings.pulleyRadiusMeters / ...
            (state.settings.gearRatio * state.settings.mechanicalEfficiency);
        segment.motor.settings.constantLoadTorqueNm = segment.baseLoadTorqueNm + packageTorqueNm;

        segment.motor = motor_step_phase(segment.motor, dt);
        segment.vfd.inputs.motorCurrentFeedbackA = segment.motor.outputs.phaseCurrentA;
        segment.vfd.inputs.motorPowerFeedbackW = segment.motor.outputs.shaftPowerW;
        [segment.vfd, tripRequest] = vfd_protection_phase(segment.vfd, state.sim, dt);
        state.sim = conveyor_latch_trip(state.sim, tripRequest);
        state.segments{segmentIndex} = segment;
    end

    state = conveyor_move_packages(state, dt);
    state = conveyor_update_package_outputs(state);
    state = conveyor_update_alarms(state, dt);
end

function state = conveyor_spawn_packages(state)
    while state.sim.time >= state.nextPackageSpawnTime
        state.packages{end + 1} = package_component(state.settings.packageMassKg);
        state.nextPackageSpawnTime = state.nextPackageSpawnTime + state.settings.packageSpawnPeriodSeconds;
    end
end

function massKg = conveyor_package_mass_in_segment(packages, startMeters, endMeters)
    massKg = 0.0;
    for packageIndex = 1:numel(packages)
        package = packages{packageIndex};
        if package.state.positionM >= startMeters && package.state.positionM < endMeters
            massKg = massKg + package.state.massKg;
        end
    end
end

function state = conveyor_move_packages(state, dt)
    segmentLengthMeters = state.settings.lengthMeters / state.settings.segmentCount;
    packageIndex = numel(state.packages);
    while packageIndex >= 1
        package = state.packages{packageIndex};
        segmentIndex = min(state.settings.segmentCount, ...
            max(1.0, floor(package.state.positionM / segmentLengthMeters) + 1.0));
        segment = state.segments{segmentIndex};
        package.inputs.beltSpeedMetersPerSecond = ...
            conveyor_belt_speed(state.settings, segment.motor.state.speedRpm);
        package = package_move_phase(package, dt);
        if package.state.positionM >= state.settings.lengthMeters
            state.packages(packageIndex) = [];
        else
            state.packages{packageIndex} = package;
        end
        packageIndex = packageIndex - 1;
    end
end

function state = conveyor_update_package_outputs(state)
    state.packageCount = numel(state.packages);
    state.packagePositions = zeros(1, state.packageCount);
    state.packageMasses = zeros(1, state.packageCount);
    for packageIndex = 1:state.packageCount
        package = state.packages{packageIndex};
        state.packagePositions(packageIndex) = package.state.positionM;
        state.packageMasses(packageIndex) = package.state.massKg;
    end
end

function speedMetersPerSecond = conveyor_belt_speed(settings, speedRpm)
    speedMetersPerSecond = settings.radiansPerSecondPerRpm * speedRpm * ...
        settings.pulleyRadiusMeters / settings.gearRatio;
end

function sim = conveyor_latch_trip(sim, tripRequest)
    if isempty(sim.activeTrip) && ~isempty(tripRequest)
        sim.activeTrip = tripRequest;
        sim.running = logical(0);
    end
end

function state = conveyor_start(state, arguments)
    if isempty(state.sim.activeTrip)
        state.sim.running = logical(1);
        state = conveyor_set_all_targets(state, state.settings.targetFrequencyHz);
    end
end

function state = conveyor_stop(state, arguments)
    state = conveyor_set_all_targets(state, 0.0);
end

function state = conveyor_set_target_frequency(state, arguments)
    state = conveyor_set_all_targets(state, arguments.hertz);
end

function state = conveyor_reset_fault(state, arguments)
    state.sim.activeTrip = '';
    state.sim.running = logical(1);
    for segmentIndex = 1:state.settings.segmentCount
        segment = state.segments{segmentIndex};
        segment.vfd.state.faultResetWasHigh = logical(0);
        state.segments{segmentIndex} = segment;
    end
end

function state = conveyor_set_all_targets(state, frequencyHz)
    for segmentIndex = 1:state.settings.segmentCount
        segment = state.segments{segmentIndex};
        segment.vfd.state.targetFrequencyHz = frequencyHz;
        state.segments{segmentIndex} = segment;
    end
end

function state = conveyor_write_tag(state, path, value)
    for segmentIndex = 1:state.settings.segmentCount
        targetPath = sprintf('Segments.Segment%d.Vfd.TargetFrequency', segmentIndex - 1);
        if strcmp(path, targetPath)
            segment = state.segments{segmentIndex};
            segment.vfd.state.targetFrequencyHz = value;
            state.segments{segmentIndex} = segment;
            return;
        end
    end
    error('Tag is not writable: %s', path);
end

function tags = conveyor_tags(settings)
    tags = { ...
        conveyor_tag('Supply.LineLineVoltage', 'double', 'V', 0.0, [], 'read', 'state.supply.outputs.lineLineVoltage', 'RMS line voltage'), ...
        conveyor_tag('Supply.Frequency', 'double', 'Hz', 0.0, [], 'read', 'state.supply.outputs.frequencyHz', 'Supply frequency'), ...
        conveyor_tag('Packages.Count', 'double', '', 0.0, [], 'read', 'state.packageCount', 'Packages on the conveyor'), ...
        conveyor_tag('Packages.Positions', 'double[]', 'm', 0.0, settings.lengthMeters, 'read', 'state.packagePositions', 'Package positions'), ...
        conveyor_tag('Packages.Masses', 'double[]', 'kg', 0.5, 20.0, 'read', 'state.packageMasses', 'Package masses'), ...
        conveyor_tag('Machine.Running', 'logical', '', [], [], 'read', 'state.sim.running', 'Machine run latch'), ...
        conveyor_tag('Machine.ActiveTrip', 'char', '', [], [], 'read', 'state.sim.activeTrip', 'First latched trip'), ...
        conveyor_tag('Faults.Active', 'char', '', [], [], 'read', 'state.activeFaults', 'Injected faults'), ...
        conveyor_tag('Alarms.Active', 'char', '', [], [], 'read', 'state.activeAlarms', 'Alarms that are active') ...
    };
    for segmentIndex = 1:settings.segmentCount
        pathRoot = sprintf('Segments.Segment%d', segmentIndex - 1);
        sourceRoot = sprintf('state.segments{%d}', segmentIndex);
        tags{end + 1} = conveyor_tag([pathRoot '.Vfd.TargetFrequency'], 'double', 'Hz', 0.0, 50.0, 'readwrite', ...
            [sourceRoot '.vfd.state.targetFrequencyHz'], 'Requested drive frequency');
        tags{end + 1} = conveyor_tag([pathRoot '.Vfd.OutputFrequency'], 'double', 'Hz', 0.0, 50.0, 'read', ...
            [sourceRoot '.vfd.outputs.outputFrequencyHz'], 'Actual drive frequency');
        tags{end + 1} = conveyor_tag([pathRoot '.Vfd.OutputVoltage'], 'double', 'V', 0.0, 400.0, 'read', ...
            [sourceRoot '.vfd.outputs.outputVoltageLL'], 'Drive output voltage');
        tags{end + 1} = conveyor_tag([pathRoot '.Vfd.BusVoltage'], 'double', 'V', 0.0, [], 'read', ...
            [sourceRoot '.vfd.state.busVoltageV'], 'DC-link voltage');
        tags{end + 1} = conveyor_tag([pathRoot '.Vfd.BusVoltageNominal'], 'double', 'V', 0.0, [], 'read', ...
            [sourceRoot '.vfd.state.nominalBusVoltageV'], 'Nominal DC-link voltage');
        tags{end + 1} = conveyor_tag([pathRoot '.Vfd.BrakeChopperActive'], 'logical', '', [], [], 'read', ...
            [sourceRoot '.vfd.state.brakeChopperActive'], 'Brake chopper state');
        tags{end + 1} = conveyor_tag([pathRoot '.Vfd.BrakingPowerW'], 'double', 'W', 0.0, [], 'read', ...
            [sourceRoot '.vfd.state.brakingPowerW'], 'Brake resistor power');
        tags{end + 1} = conveyor_tag([pathRoot '.Vfd.FaultRelay'], 'logical', '', [], [], 'read', ...
            [sourceRoot '.vfd.outputs.faultRelay'], 'Fault relay');
        tags{end + 1} = conveyor_tag([pathRoot '.Vfd.RunningRelay'], 'logical', '', [], [], 'read', ...
            [sourceRoot '.vfd.outputs.runningRelay'], 'Running relay');
        tags{end + 1} = conveyor_tag([pathRoot '.Vfd.AnalogOutFrequency'], 'double', 'V', 0.0, 10.0, 'read', ...
            [sourceRoot '.vfd.outputs.analogOutputFrequencyV'], 'Frequency analog output');
        tags{end + 1} = conveyor_tag([pathRoot '.Vfd.HeatsinkTemp'], 'double', 'degC', [], [], 'read', ...
            [sourceRoot '.vfd.state.heatsinkTemperatureC'], 'Drive heatsink temperature');
        tags{end + 1} = conveyor_tag([pathRoot '.Motor.SpeedRpm'], 'double', 'rpm', 0.0, [], 'read', ...
            [sourceRoot '.motor.state.speedRpm'], 'Motor speed');
        tags{end + 1} = conveyor_tag([pathRoot '.Motor.PhaseCurrent'], 'double', 'A', 0.0, [], 'read', ...
            [sourceRoot '.motor.outputs.phaseCurrentA'], 'Motor phase current');
    end
end

function commands = conveyor_commands(settings)
    setTargetInputs = {conveyor_argument('hertz', 'double', 0.0, 50.0, 'Target frequency for every drive', 'Hz')};
    commands = { ...
        conveyor_command('Start', 'Start with the configured target frequency', {}, @conveyor_start), ...
        conveyor_command('Stop', 'Ramp every drive to zero', {}, @conveyor_stop), ...
        conveyor_command('SetTargetFrequency', 'Set every drive target frequency', setTargetInputs, @conveyor_set_target_frequency), ...
        conveyor_command('ResetFault', 'Clear the machine trip latch', {}, @conveyor_reset_fault), ...
        conveyor_command('FaultUnderVoltage', 'Supply voltage drops: 0.5 is a sag, 1 trips the drives', ...
            {conveyor_severity()}, @conveyor_fault_under_voltage), ...
        conveyor_command('FaultOverVoltage', 'Supply voltage rises', {conveyor_severity()}, @conveyor_fault_over_voltage), ...
        conveyor_command('FaultFrequencyDrift', 'Grid frequency falls by up to 2 Hz', ...
            {conveyor_severity()}, @conveyor_fault_frequency_drift), ...
        conveyor_command('FaultGroundFault', 'Ground fault on one drive', ...
            {conveyor_segment(settings), conveyor_severity()}, @conveyor_fault_ground), ...
        conveyor_command('FaultPhaseLoss', 'One motor phase is lost', ...
            {conveyor_segment(settings), conveyor_severity()}, @conveyor_fault_phase_loss), ...
        conveyor_command('FaultLoadJam', 'Something blocks one belt segment', ...
            {conveyor_segment(settings), conveyor_severity()}, @conveyor_fault_load_jam), ...
        conveyor_command('FaultBearingWear', 'Extra friction in one motor', ...
            {conveyor_segment(settings), conveyor_severity()}, @conveyor_fault_bearing_wear), ...
        conveyor_command('ClearFaults', 'Remove every injected fault (a latched trip stays)', {}, @conveyor_clear_faults) ...
    };
end

% Faults. A severity of 0 removes the fault.
function input = conveyor_severity()
    input = conveyor_argument('severity', 'double', 0.0, 1.0, 'From 0 (none) to 1 (full)', '');
end

function input = conveyor_segment(settings)
    input = conveyor_argument('segment', 'double', 0.0, settings.segmentCount - 1.0, 'Belt segment, from 0', '');
end

function state = conveyor_fault_under_voltage(state, arguments)
    state.supply.settings.underVoltagePU = 1.0 - 0.5 * arguments.severity;
    state.supply.state.anomalies.underVoltage = arguments.severity > 0.0;
    state = conveyor_update_faults(state);
end

function state = conveyor_fault_over_voltage(state, arguments)
    state.supply.settings.overVoltagePU = 1.0 + 0.25 * arguments.severity;
    state.supply.state.anomalies.overVoltage = arguments.severity > 0.0;
    state = conveyor_update_faults(state);
end

function state = conveyor_fault_frequency_drift(state, arguments)
    state.supply.settings.frequencyDriftHz = -2.0 * arguments.severity;
    state.supply.state.anomalies.frequencyDrift = arguments.severity > 0.0;
    state = conveyor_update_faults(state);
end

function state = conveyor_fault_ground(state, arguments)
    index = floor(arguments.segment) + 1.0;
    segment = state.segments{index};
    segment.vfd.state.anomalies.groundFault = arguments.severity > 0.0;
    state.segments{index} = segment;
    state = conveyor_update_faults(state);
end

function state = conveyor_fault_phase_loss(state, arguments)
    index = floor(arguments.segment) + 1.0;
    segment = state.segments{index};
    segment.vfd.state.anomalies.phaseLoss = arguments.severity > 0.0;
    segment.motor.state.anomalies.phaseLoss = arguments.severity > 0.0;
    state.segments{index} = segment;
    state = conveyor_update_faults(state);
end

function state = conveyor_fault_load_jam(state, arguments)
    index = floor(arguments.segment) + 1.0;
    segment = state.segments{index};
    segment.motor.settings.jamExtraTorqueNm = 80.0 * arguments.severity;
    segment.motor.state.anomalies.loadJam = arguments.severity > 0.0;
    state.segments{index} = segment;
    state = conveyor_update_faults(state);
end

function state = conveyor_fault_bearing_wear(state, arguments)
    index = floor(arguments.segment) + 1.0;
    segment = state.segments{index};
    segment.motor.settings.bearingExtraTorqueNm = 5.0 * arguments.severity;
    segment.motor.state.anomalies.bearingWear = arguments.severity > 0.0;
    state.segments{index} = segment;
    state = conveyor_update_faults(state);
end

function state = conveyor_clear_faults(state, arguments)
    state.supply.state.anomalies.underVoltage = logical(0);
    state.supply.state.anomalies.overVoltage = logical(0);
    state.supply.state.anomalies.frequencyDrift = logical(0);
    for index = 1:state.settings.segmentCount
        segment = state.segments{index};
        segment.vfd.state.anomalies.groundFault = logical(0);
        segment.vfd.state.anomalies.phaseLoss = logical(0);
        segment.motor.state.anomalies.phaseLoss = logical(0);
        segment.motor.state.anomalies.loadJam = logical(0);
        segment.motor.state.anomalies.bearingWear = logical(0);
        state.segments{index} = segment;
    end
    state = conveyor_update_faults(state);
end

function state = conveyor_update_faults(state)
    text = '';
    if state.supply.state.anomalies.underVoltage, text = [text 'UnderVoltage ']; end
    if state.supply.state.anomalies.overVoltage, text = [text 'OverVoltage ']; end
    if state.supply.state.anomalies.frequencyDrift, text = [text 'FrequencyDrift ']; end
    for index = 1:state.settings.segmentCount
        segment = state.segments{index};
        suffix = sprintf('@%d ', index - 1);
        if segment.vfd.state.anomalies.groundFault, text = [text 'GroundFault' suffix]; end
        if segment.vfd.state.anomalies.phaseLoss, text = [text 'PhaseLoss' suffix]; end
        if segment.motor.state.anomalies.loadJam, text = [text 'LoadJam' suffix]; end
        if segment.motor.state.anomalies.bearingWear, text = [text 'BearingWear' suffix]; end
    end
    state.activeFaults = strtrim(text);
end

% Alarms come from trips and from what is measured, not from the name of an injected fault.
function alarms = conveyor_alarms(settings)
    alarms = { ...
        conveyor_alarm('Trip.UnderVoltage', 900.0, 'Drive tripped: DC link under voltage'), ...
        conveyor_alarm('Trip.OverVoltage', 900.0, 'Drive tripped: DC link over voltage'), ...
        conveyor_alarm('Trip.OverCurrent', 900.0, 'Drive tripped: over current'), ...
        conveyor_alarm('Trip.OverTemp', 900.0, 'Drive tripped: heatsink over temperature'), ...
        conveyor_alarm('Trip.PhaseLoss', 900.0, 'Drive tripped: motor phase lost'), ...
        conveyor_alarm('Trip.GroundFault', 900.0, 'Drive tripped: ground fault'), ...
        conveyor_alarm('SupplyVoltageLow', 500.0, 'Supply voltage below 90 percent'), ...
        conveyor_alarm('SupplyVoltageHigh', 500.0, 'Supply voltage above 110 percent'), ...
        conveyor_alarm('SupplyFrequencyLow', 300.0, 'Supply frequency below 49 Hz') ...
    };
    for segmentIndex = 0:settings.segmentCount - 1
        alarms{end + 1} = conveyor_alarm(sprintf('MotorStalled.Segment%d', segmentIndex), 700.0, ...
            sprintf('Motor stalled in segment %d', segmentIndex));
        alarms{end + 1} = conveyor_alarm(sprintf('MotorCurrentHigh.Segment%d', segmentIndex), 300.0, ...
            sprintf('Motor current high at constant speed in segment %d', segmentIndex));
    end
end

function descriptor = conveyor_alarm(name, severity, message)
    descriptor = struct('name', name, 'severity', severity, 'message', message);
end

% A measured symptom must last before it is an alarm: starting a drive is not a fault.
function state = conveyor_update_alarms(state, dt)
    text = '';
    if ~isempty(state.sim.activeTrip), text = ['Trip.' state.sim.activeTrip ' ']; end
    volts = state.supply.outputs.lineLineVoltage / state.supply.settings.nominalVoltageLL;
    if volts < 0.9, text = [text 'SupplyVoltageLow ']; end
    if volts > 1.1, text = [text 'SupplyVoltageHigh ']; end
    if state.supply.outputs.frequencyHz < 49.0, text = [text 'SupplyFrequencyLow ']; end
    for segmentIndex = 1:state.settings.segmentCount
        segment = state.segments{segmentIndex};
        frequency = segment.vfd.outputs.outputFrequencyHz;
        target = segment.vfd.state.targetFrequencyHz;
        steady = segment.vfd.outputs.outputVoltageLL > 0.0 && abs(target - frequency) < 0.1 && target > 5.0;
        synchronousRpm = 60.0 * frequency / segment.motor.settings.polePairs;
        if steady && segment.motor.state.speedRpm < 0.2 * synchronousRpm
            segment.stalledSeconds = segment.stalledSeconds + dt;
        else
            segment.stalledSeconds = 0.0;
        end
        if steady && segment.motor.outputs.phaseCurrentA > 2.5
            segment.currentHighSeconds = segment.currentHighSeconds + dt;
        else
            segment.currentHighSeconds = 0.0;
        end
        state.segments{segmentIndex} = segment;
        if segment.stalledSeconds > 1.0, text = [text sprintf('MotorStalled.Segment%d ', segmentIndex - 1)]; end
        if segment.currentHighSeconds > 2.0, text = [text sprintf('MotorCurrentHigh.Segment%d ', segmentIndex - 1)]; end
    end
    state.activeAlarms = strtrim(text);
end

function descriptor = conveyor_tag(path, dataType, unit, minimum, maximum, access, source, description)
    descriptor = struct('path', path, 'dataType', dataType, 'unit', unit, 'min', minimum, 'max', maximum, ...
        'access', access, 'source', source, 'description', description);
end

function descriptor = conveyor_argument(name, dataType, minimum, maximum, description, unit)
    descriptor = struct('name', name, 'dataType', dataType, 'min', minimum, 'max', maximum, ...
        'description', description, 'unit', unit);
end

function descriptor = conveyor_command(name, description, inputs, handler)
    outputs = {};
    descriptor = struct('name', name, 'description', description, 'inputs', {inputs}, 'outputs', {outputs}, 'handler', handler);
end
