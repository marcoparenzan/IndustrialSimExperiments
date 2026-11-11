function component = supply_component()
    settings = struct( ...
        'nominalVoltageLL', 400.0, ...
        'nominalFrequencyHz', 50.0, ...
        'voltageSlewRateVPerSecond', 500.0, ...
        'frequencySlewRateHzPerSecond', 10.0, ...
        'underVoltagePU', 0.50, ...
        'overVoltagePU', 1.25, ...
        'frequencyDriftHz', 0.0);
    state = struct( ...
        'targetVoltageLL', settings.nominalVoltageLL, ...
        'targetFrequencyHz', settings.nominalFrequencyHz, ...
        'anomalies', struct('underVoltage', logical(0), 'overVoltage', logical(0), 'frequencyDrift', logical(0)));
    inputs = struct();
    outputs = struct('lineLineVoltage', settings.nominalVoltageLL, 'frequencyHz', settings.nominalFrequencyHz);
    phases = {struct('name', 'supply', 'handler', @supply_step_phase)};
    tags = { ...
        supply_tag('LineLineVoltage', 'double', 'V', 0.0, [], 'read', 'outputs.lineLineVoltage', 'RMS line-to-line voltage'), ...
        supply_tag('Frequency', 'double', 'Hz', 0.0, [], 'read', 'outputs.frequencyHz', 'Grid frequency') ...
    };
    component = struct('settings', settings, 'state', state, 'inputs', inputs, 'outputs', outputs, ...
        'phases', {phases}, 'tags', {tags}, 'commands', {{}});
end

function supply = supply_step_phase(supply, dt)
    settings = supply.settings;
    voltageTarget = supply.state.targetVoltageLL;
    frequencyTarget = supply.state.targetFrequencyHz;
    if voltageTarget <= 0.0, voltageTarget = settings.nominalVoltageLL; end
    if frequencyTarget <= 0.0, frequencyTarget = settings.nominalFrequencyHz; end
    if supply.state.anomalies.underVoltage
        voltageTarget = settings.nominalVoltageLL * settings.underVoltagePU;
    elseif supply.state.anomalies.overVoltage
        voltageTarget = settings.nominalVoltageLL * settings.overVoltagePU;
    end
    if supply.state.anomalies.frequencyDrift
        frequencyTarget = settings.nominalFrequencyHz + settings.frequencyDriftHz;
    end
    supply.outputs.lineLineVoltage = supply_slew( ...
        supply.outputs.lineLineVoltage, voltageTarget, settings.voltageSlewRateVPerSecond * dt);
    supply.outputs.frequencyHz = supply_slew( ...
        supply.outputs.frequencyHz, frequencyTarget, settings.frequencySlewRateHzPerSecond * dt);
end

function value = supply_slew(value, target, maximumStep)
    difference = target - value;
    if abs(difference) <= maximumStep
        value = target;
    else
        value = value + sign(difference) * maximumStep;
    end
end

function descriptor = supply_tag(path, dataType, unit, minimum, maximum, access, source, description)
    descriptor = struct('path', path, 'dataType', dataType, 'unit', unit, 'min', minimum, 'max', maximum, ...
        'access', access, 'source', source, 'description', description);
end
