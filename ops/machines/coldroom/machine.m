% A cold store at +2 degC with a two-point controlled compressor. Rates are per plant minute and follow scenario A of
% the MathemaSharp time series, so that its analyses run on these data. One simulation second is timeScale plant
% seconds. Noise is a function of the plant minute: every run gives the same data.
function component = coldroom_component()
    settings = struct('timeScale', 60.0, 'startYear', 2026.0, 'startMonth', 9.0, 'startDay', 14.0, ...
        'hysteresisC', 0.5, 'leakPerMinute', 0.03, 'coolingPerMinute', 0.12, 'doorPerMinute', 0.06, ...
        'defrostPerMinute', 0.02, 'defrostMinutes', 25.0, 'maxSubStepSeconds', 20.0);
    state = struct('settings', settings, 'seconds', 0.0, 'airC', 2.0, 'setpointC', 2.0, 'on', logical(0), ...
        'doorOpen', logical(0), 'defrost', logical(0), 'manualDefrostUntil', 0.0, 'outsideC', 19.0, ...
        'temperatureC', 2.0, 'currentA', 1.8, 'pressureBar', 2.4, 'vibration', 0.4, 'energyKwh', 0.0, ...
        'timestamp', '', 'trip', '', 'wear', 0.0, 'leak', 0.0, 'doorFault', 0.0, 'overloadMinutes', 0.0, ...
        'hotMinutes', 0.0, 'doorMinutes', 0.0, 'lowPressureMinutes', 0.0, 'vibrationMinutes', 0.0, ...
        'activeFaults', '', 'activeAlarms', '');
    state.timestamp = coldroom_timestamp(settings, 0.0);
    tags = { ...
        coldroom_tag('Room.Temperature', 'double', 'degC', 'state.temperatureC', 'Measured chamber temperature'), ...
        coldroom_tag('Room.Setpoint', 'double', 'degC', 'state.setpointC', 'Temperature setpoint'), ...
        coldroom_tag('Room.DoorOpen', 'logical', '', 'state.doorOpen', 'Door contact'), ...
        coldroom_tag('Room.Defrost', 'logical', '', 'state.defrost', 'Defrost running'), ...
        coldroom_tag('Room.OutsideTemperature', 'double', 'degC', 'state.outsideC', 'Outside temperature'), ...
        coldroom_tag('Compressor.Running', 'logical', '', 'state.on', 'Compressor contactor'), ...
        coldroom_tag('Compressor.Current', 'double', 'A', 'state.currentA', 'Compressor current'), ...
        coldroom_tag('Compressor.SuctionPressure', 'double', 'bar', 'state.pressureBar', 'Suction pressure'), ...
        coldroom_tag('Compressor.Vibration', 'double', 'mm/s', 'state.vibration', 'Vibration velocity'), ...
        coldroom_tag('Energy.Total', 'double', 'kWh', 'state.energyKwh', 'Energy since the start'), ...
        coldroom_tag('Clock.Timestamp', 'char', '', 'state.timestamp', 'Plant time'), ...
        coldroom_tag('Machine.ActiveTrip', 'char', '', 'state.trip', 'Latched trip'), ...
        coldroom_tag('Faults.Active', 'char', '', 'state.activeFaults', 'Injected faults'), ...
        coldroom_tag('Alarms.Active', 'char', '', 'state.activeAlarms', 'Alarms that are active') ...
    };
    setpointInput = {struct('name', 'celsius', 'dataType', 'double', 'min', -5.0, 'max', 8.0, ...
        'description', 'Chamber setpoint', 'unit', 'degC')};
    commands = { ...
        coldroom_command('SetSetpoint', 'Change the setpoint', setpointInput, @coldroom_set_setpoint), ...
        coldroom_command('Defrost', 'Start a defrost now', {}, @coldroom_start_defrost), ...
        coldroom_command('FaultDoorLeftOpen', 'The door stays open', {coldroom_severity()}, @coldroom_fault_door), ...
        coldroom_command('FaultCompressorWear', 'Bearing wear: more vibration and current, less cooling', ...
            {coldroom_severity()}, @coldroom_fault_wear), ...
        coldroom_command('FaultRefrigerantLeak', 'Low charge: low suction pressure and little cooling', ...
            {coldroom_severity()}, @coldroom_fault_leak), ...
        coldroom_command('ClearFaults', 'Remove every injected fault (a latched trip stays)', {}, @coldroom_clear_faults), ...
        coldroom_command('ResetFault', 'Clear the latched trip', {}, @coldroom_reset) ...
    };
    alarms = { ...
        coldroom_alarm('Trip.CompressorOverload', 900.0, 'Compressor stopped by its overload protection'), ...
        coldroom_alarm('TemperatureHigh', 800.0, 'Chamber above 4 degC for 10 minutes'), ...
        coldroom_alarm('SuctionPressureLow', 500.0, 'Low suction pressure with the compressor running'), ...
        coldroom_alarm('DoorOpenLong', 400.0, 'Door open for more than 8 minutes'), ...
        coldroom_alarm('VibrationHigh', 300.0, 'Compressor vibration above 3.5 mm/s') ...
    };
    record = { ...
        coldroom_column('timestamp', 'Clock.Timestamp', 0.0), ...
        coldroom_column('temp_cella_c', 'Room.Temperature', 2.0), ...
        coldroom_column('setpoint_c', 'Room.Setpoint', 1.0), ...
        coldroom_column('porta_aperta', 'Room.DoorOpen', 0.0), ...
        coldroom_column('sbrinamento', 'Room.Defrost', 0.0), ...
        coldroom_column('corrente_compressore_a', 'Compressor.Current', 2.0), ...
        coldroom_column('pressione_aspirazione_bar', 'Compressor.SuctionPressure', 3.0), ...
        coldroom_column('vibrazione_mm_s', 'Compressor.Vibration', 3.0), ...
        coldroom_column('temp_esterna_c', 'Room.OutsideTemperature', 2.0), ...
        coldroom_column('energia_kwh', 'Energy.Total', 2.0), ...
        coldroom_column('guasti', 'Faults.Active', 0.0), ...
        coldroom_column('blocco', 'Machine.ActiveTrip', 0.0) ...
    };
    component = struct('name', 'ColdRoom', 'settings', settings, 'state', state, 'step', @coldroom_step, ...
        'tags', {tags}, 'commands', {commands}, 'alarms', {alarms}, 'record', {record});
end

function state = coldroom_step(state, dt)
    remaining = dt * state.settings.timeScale;
    while remaining > 1.0e-9
        h = min(remaining, state.settings.maxSubStepSeconds);
        state = coldroom_advance(state, h);
        remaining = remaining - h;
    end
    state.timestamp = coldroom_timestamp(state.settings, state.seconds);
end

function state = coldroom_advance(state, h)
    s = state.settings;
    state.seconds = state.seconds + h;
    minutes = h / 60.0;
    minute = floor(state.seconds / 60.0 + 1.0e-9);
    minuteOfDay = mod(minute, 1440.0);
    hourOfDay = minuteOfDay / 60.0;
    state.outsideC = 22.0 + 6.0 * sin(2.0 * pi * (hourOfDay - 9.0) / 24.0);

    % Defrost three times a day, or on command. Loading hours 8-18: a door opening in some 35 minute slots.
    state.defrost = (minuteOfDay >= 180.0 && minuteOfDay < 205.0) || (minuteOfDay >= 660.0 && minuteOfDay < 685.0) || ...
        (minuteOfDay >= 1140.0 && minuteOfDay < 1165.0) || state.seconds <= state.manualDefrostUntil;
    slot = floor(minute / 35.0);
    inSlot = minute - slot * 35.0;
    opening = hourOfDay >= 8.0 && hourOfDay < 18.0 && coldroom_noise(slot, 1.0) < 0.5 && ...
        inSlot < 3.0 + floor(4.0 * coldroom_noise(slot, 2.0));
    state.doorOpen = opening || state.doorFault > 0.0;

    if state.defrost || ~isempty(state.trip)
        state.on = logical(0);
    elseif state.airC > state.setpointC + s.hysteresisC
        state.on = logical(1);
    elseif state.airC < state.setpointC - s.hysteresisC
        state.on = logical(0);
    end

    rate = s.leakPerMinute * (state.outsideC - state.airC) / 20.0;
    if opening, rate = rate + s.doorPerMinute; end
    rate = rate + 0.22 * state.doorFault;
    if state.defrost, rate = rate + s.defrostPerMinute; end
    if state.on, rate = rate - s.coolingPerMinute * (1.0 - 0.5 * state.wear) * (1.0 - 0.85 * state.leak); end
    state.airC = state.airC + rate * minutes;

    state.temperatureC = state.airC + 0.16 * (coldroom_noise(minute, 3.0) - 0.5);
    if state.on
        state.currentA = 17.5 + 0.8 * (coldroom_noise(minute, 4.0) - 0.5) + 3.0 * state.wear - 4.0 * state.leak;
        state.pressureBar = 1.6 + 0.1 * (coldroom_noise(minute, 5.0) - 0.5) - 0.9 * state.leak;
        state.vibration = 2.6 + 0.3 * (1.0 + 3.0 * state.wear) * (coldroom_noise(minute, 6.0) - 0.5) + 1.5 * state.wear;
    else
        state.currentA = 1.8 + 0.3 * (coldroom_noise(minute, 4.0) - 0.5);
        state.pressureBar = 2.4 + 0.1 * (coldroom_noise(minute, 5.0) - 0.5);
        state.vibration = 0.4 + 0.1 * (coldroom_noise(minute, 6.0) - 0.5);
    end
    % Three-phase 400 V at a power factor of 0.85, plus 1 kW of fans.
    state.energyKwh = state.energyKwh + (1.0 + 0.589 * state.currentA) * h / 3600.0;

    state.overloadMinutes = coldroom_lasting(state.overloadMinutes, state.on && state.currentA > 19.8, minutes);
    if state.overloadMinutes >= 10.0, state.trip = 'CompressorOverload'; end
    state.hotMinutes = coldroom_lasting(state.hotMinutes, state.temperatureC > 4.0, minutes);
    state.doorMinutes = coldroom_lasting(state.doorMinutes, state.doorOpen, minutes);
    state.lowPressureMinutes = coldroom_lasting(state.lowPressureMinutes, state.on && state.pressureBar < 1.2, minutes);
    state.vibrationMinutes = coldroom_lasting(state.vibrationMinutes, state.vibration > 3.5, minutes);
    text = '';
    if ~isempty(state.trip), text = ['Trip.' state.trip ' ']; end
    if state.hotMinutes >= 10.0, text = [text 'TemperatureHigh ']; end
    if state.lowPressureMinutes >= 5.0, text = [text 'SuctionPressureLow ']; end
    if state.doorMinutes > 8.0, text = [text 'DoorOpenLong ']; end
    if state.vibrationMinutes >= 3.0, text = [text 'VibrationHigh ']; end
    state.activeAlarms = strtrim(text);
end

function total = coldroom_lasting(total, condition, minutes)
    if condition
        total = total + minutes;
    else
        total = 0.0;
    end
end

% A repeatable value in [0, 1) for an integer and a stream.
function value = coldroom_noise(n, stream)
    x = sin(n * 12.9898 + stream * 78.233) * 43758.5453;
    value = x - floor(x);
end

function text = coldroom_timestamp(settings, seconds)
    total = floor(seconds + 0.5);
    day = settings.startDay + floor(total / 86400.0);
    month = settings.startMonth;
    year = settings.startYear;
    lengths = [31 28 31 30 31 30 31 31 30 31 30 31];
    while day > lengths(month)
        day = day - lengths(month);
        month = month + 1;
        if month > 12, month = 1; year = year + 1; end
    end
    rest = mod(total, 86400.0);
    text = sprintf('%04d-%02d-%02dT%02d:%02d:%02d', year, month, day, floor(rest / 3600.0), ...
        floor(mod(rest, 3600.0) / 60.0), mod(rest, 60.0));
end

function state = coldroom_set_setpoint(state, arguments)
    state.setpointC = arguments.celsius;
end

function state = coldroom_start_defrost(state, arguments)
    state.manualDefrostUntil = state.seconds + state.settings.defrostMinutes * 60.0;
end

function state = coldroom_fault_door(state, arguments)
    state.doorFault = arguments.severity;
    state = coldroom_update_faults(state);
end

function state = coldroom_fault_wear(state, arguments)
    state.wear = arguments.severity;
    state = coldroom_update_faults(state);
end

function state = coldroom_fault_leak(state, arguments)
    state.leak = arguments.severity;
    state = coldroom_update_faults(state);
end

function state = coldroom_clear_faults(state, arguments)
    state.doorFault = 0.0;
    state.wear = 0.0;
    state.leak = 0.0;
    state = coldroom_update_faults(state);
end

function state = coldroom_reset(state, arguments)
    state.trip = '';
    state.overloadMinutes = 0.0;
end

function state = coldroom_update_faults(state)
    text = '';
    if state.doorFault > 0.0, text = [text 'DoorLeftOpen ']; end
    if state.wear > 0.0, text = [text 'CompressorWear ']; end
    if state.leak > 0.0, text = [text 'RefrigerantLeak ']; end
    state.activeFaults = strtrim(text);
end

function input = coldroom_severity()
    input = struct('name', 'severity', 'dataType', 'double', 'min', 0.0, 'max', 1.0, ...
        'description', 'From 0 (none) to 1 (full)', 'unit', '');
end

function descriptor = coldroom_tag(path, dataType, unit, source, description)
    descriptor = struct('path', path, 'dataType', dataType, 'unit', unit, 'min', [], 'max', [], ...
        'access', 'read', 'source', source, 'description', description);
end

function descriptor = coldroom_command(name, description, inputs, handler)
    descriptor = struct('name', name, 'description', description, 'inputs', {inputs}, 'outputs', {{}}, 'handler', handler);
end

function descriptor = coldroom_alarm(name, severity, message)
    descriptor = struct('name', name, 'severity', severity, 'message', message);
end

function descriptor = coldroom_column(column, tag, decimals)
    descriptor = struct('column', column, 'tag', tag, 'decimals', decimals);
end
