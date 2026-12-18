% A 1 MWp photovoltaic plant at 45 degrees north with a 600 kW inverter, after scenario D of the MathemaSharp time
% series. One simulation second is timeScale plant seconds. Weather is a function of the date: every run is the same.
function component = solar_component()
    settings = struct('timeScale', 60.0, 'startYear', 2026.0, 'startMonth', 7.0, 'startDay', 27.0, ...
        'startDayOfYear', 208.0, 'peakKw', 1000.0, 'inverterKw', 600.0, 'soilingPerDay', 0.0009, ...
        'maxSubStepSeconds', 600.0);
    state = struct('settings', settings, 'seconds', 0.0, 'irradiance', 0.0, 'forecast', 0.0, 'airC', 17.0, ...
        'moduleC', 17.0, 'powerKw', 0.0, 'expectedKw', 0.0, 'energyKwh', 0.0, 'inverterOk', 1.0, 'soiling', 0.0, ...
        'limitKw', settings.inverterKw, 'timestamp', '', 'trip', '', 'inverterFault', logical(0), ...
        'stringLoss', 0.0, 'dirt', 0.0, 'lowMinutes', 0.0, 'activeFaults', '', 'activeAlarms', '');
    state.timestamp = solar_timestamp(settings, 0.0);
    state = solar_weather(state);
    tags = { ...
        solar_tag('Weather.Irradiance', 'double', 'W/m2', 'state.irradiance', 'Measured irradiance'), ...
        solar_tag('Weather.ForecastIrradiance', 'double', 'W/m2', 'state.forecast', 'Irradiance forecast the day before'), ...
        solar_tag('Weather.AirTemperature', 'double', 'degC', 'state.airC', 'Air temperature'), ...
        solar_tag('Plant.ModuleTemperature', 'double', 'degC', 'state.moduleC', 'Module temperature'), ...
        solar_tag('Plant.AcPower', 'double', 'kW', 'state.powerKw', 'Power to the grid'), ...
        solar_tag('Plant.ExpectedPower', 'double', 'kW', 'state.expectedKw', 'Power a clean, sound plant would give'), ...
        solar_tag('Plant.PowerLimit', 'double', 'kW', 'state.limitKw', 'Curtailment limit'), ...
        solar_tag('Plant.InverterState', 'double', '', 'state.inverterOk', '1 running, 0 stopped'), ...
        solar_tag('Energy.Total', 'double', 'kWh', 'state.energyKwh', 'Energy since the start'), ...
        solar_tag('Clock.Timestamp', 'char', '', 'state.timestamp', 'Plant time'), ...
        solar_tag('Machine.ActiveTrip', 'char', '', 'state.trip', 'Latched trip'), ...
        solar_tag('Faults.Active', 'char', '', 'state.activeFaults', 'Injected faults'), ...
        solar_tag('Alarms.Active', 'char', '', 'state.activeAlarms', 'Alarms that are active') ...
    };
    limitInput = {struct('name', 'kilowatts', 'dataType', 'double', 'min', 0.0, 'max', settings.inverterKw, ...
        'description', 'Largest power to the grid', 'unit', 'kW')};
    commands = { ...
        solar_command('SetPowerLimit', 'Curtail the plant', limitInput, @solar_set_limit), ...
        solar_command('Wash', 'Wash the modules', {}, @solar_wash), ...
        solar_command('FaultInverter', 'The inverter stops', {solar_severity()}, @solar_fault_inverter), ...
        solar_command('FaultStringLoss', 'Strings disconnected: up to a quarter of the array', ...
            {solar_severity()}, @solar_fault_strings), ...
        solar_command('FaultSoiling', 'Sudden dirt (sand, pollen): up to 20 percent', {solar_severity()}, @solar_fault_dirt), ...
        solar_command('ClearFaults', 'Remove every injected fault (a latched trip stays)', {}, @solar_clear_faults), ...
        solar_command('ResetFault', 'Restart the inverter', {}, @solar_reset) ...
    };
    alarms = { ...
        solar_alarm('Trip.InverterFault', 900.0, 'Inverter stopped on a fault'), ...
        solar_alarm('Underperformance', 500.0, 'Below 85 percent of the expected power for an hour'), ...
        solar_alarm('ModuleTemperatureHigh', 300.0, 'Modules above 60 degC') ...
    };
    record = { ...
        solar_column('timestamp', 'Clock.Timestamp', 0.0), ...
        solar_column('irraggiamento_w_m2', 'Weather.Irradiance', 1.0), ...
        solar_column('irraggiamento_previsto_w_m2', 'Weather.ForecastIrradiance', 1.0), ...
        solar_column('temp_aria_c', 'Weather.AirTemperature', 2.0), ...
        solar_column('temp_modulo_c', 'Plant.ModuleTemperature', 2.0), ...
        solar_column('potenza_ac_kw', 'Plant.AcPower', 1.0), ...
        solar_column('stato_inverter', 'Plant.InverterState', 0.0), ...
        solar_column('energia_kwh', 'Energy.Total', 1.0), ...
        solar_column('guasti', 'Faults.Active', 0.0), ...
        solar_column('blocco', 'Machine.ActiveTrip', 0.0) ...
    };
    component = struct('name', 'Solar', 'settings', settings, 'state', state, 'step', @solar_step, ...
        'tags', {tags}, 'commands', {commands}, 'alarms', {alarms}, 'record', {record});
end

function state = solar_step(state, dt)
    remaining = dt * state.settings.timeScale;
    while remaining > 1.0e-9
        h = min(remaining, state.settings.maxSubStepSeconds);
        state.seconds = state.seconds + h;
        state = solar_weather(state);
        state = solar_produce(state, h);
        remaining = remaining - h;
    end
    state.timestamp = solar_timestamp(state.settings, state.seconds);
end

function state = solar_weather(state)
    day = floor(state.seconds / 86400.0 + 1.0e-9);
    hour = state.seconds / 3600.0 - day * 24.0;
    dayOfYear = state.settings.startDayOfYear + day;
    declination = 23.44 * pi / 180.0 * sin(2.0 * pi * (dayOfYear - 81.0) / 365.0);
    latitude = 45.0 * pi / 180.0;
    % Solar noon at 13:30, summer time.
    hourAngle = 15.0 * pi / 180.0 * (hour - 13.5);
    elevation = sin(latitude) * sin(declination) + cos(latitude) * cos(declination) * cos(hourAngle);
    clearSky = 0.0;
    if elevation > 0.0, clearSky = 1000.0 * elevation ^ 1.15; end
    % Clear (45 percent of days), variable or overcast; the forecast knows the day with an error.
    draw = solar_noise(day, 1.0);
    clearness = 0.35;
    if draw < 0.8, clearness = 0.75; end
    if draw < 0.45, clearness = 0.97; end
    wave = 0.6 * sin(2.0 * pi * hour / 3.1 + 6.0 * solar_noise(day, 2.0)) + ...
        0.4 * sin(2.0 * pi * hour / 1.3 + 6.0 * solar_noise(day, 3.0));
    clouds = 0.28 * wave * (1.1 - clearness);
    state.irradiance = clearSky * min(1.0, max(0.08, clearness + clouds));
    guess = min(1.0, max(0.1, clearness + 0.3 * (solar_noise(day, 4.0) - 0.5)));
    state.forecast = clearSky * guess;
    state.airC = 22.0 + 7.0 * sin(2.0 * pi * (hour - 9.0) / 24.0) - 0.04 * day + ...
        1.6 * (solar_noise(floor(state.seconds / 3600.0), 5.0) - 0.5);
    state.moduleC = state.airC + 0.03 * state.irradiance;
end

function state = solar_produce(state, h)
    s = state.settings;
    state.soiling = min(0.3, state.soiling + s.soilingPerDay * h / 86400.0);
    ideal = s.peakKw * state.irradiance / 1000.0 * 0.88 * (1.0 - 0.004 * (state.moduleC - 25.0)) * 0.97;
    state.expectedKw = min(s.inverterKw, max(0.0, ideal));
    if state.inverterFault, state.trip = 'InverterFault'; end
    state.inverterOk = 1.0;
    if ~isempty(state.trip), state.inverterOk = 0.0; end
    available = ideal * (1.0 - state.soiling) * (1.0 - 0.2 * state.dirt) * (1.0 - 0.25 * state.stringLoss);
    state.powerKw = min(min(s.inverterKw, state.limitKw), max(0.0, available)) * state.inverterOk;
    state.energyKwh = state.energyKwh + state.powerKw * h / 3600.0;

    % Curtailment is wanted, so it is not underperformance.
    low = state.irradiance > 300.0 && state.inverterOk > 0.0 && ...
        state.powerKw < 0.85 * min(state.expectedKw, state.limitKw);
    if low
        state.lowMinutes = state.lowMinutes + h / 60.0;
    else
        state.lowMinutes = 0.0;
    end
    text = '';
    if ~isempty(state.trip), text = ['Trip.' state.trip ' ']; end
    if state.lowMinutes >= 60.0, text = [text 'Underperformance ']; end
    if state.moduleC > 60.0, text = [text 'ModuleTemperatureHigh ']; end
    state.activeAlarms = strtrim(text);
end

function value = solar_noise(n, stream)
    x = sin(n * 12.9898 + stream * 78.233 + 4.1) * 43758.5453;
    value = x - floor(x);
end

function text = solar_timestamp(settings, seconds)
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

function state = solar_set_limit(state, arguments)
    state.limitKw = arguments.kilowatts;
end

function state = solar_wash(state, arguments)
    state.soiling = 0.0;
    state.dirt = 0.0;
    state = solar_update_faults(state);
end

function state = solar_fault_inverter(state, arguments)
    state.inverterFault = arguments.severity > 0.0;
    state = solar_update_faults(state);
end

function state = solar_fault_strings(state, arguments)
    state.stringLoss = arguments.severity;
    state = solar_update_faults(state);
end

function state = solar_fault_dirt(state, arguments)
    state.dirt = arguments.severity;
    state = solar_update_faults(state);
end

function state = solar_clear_faults(state, arguments)
    state.inverterFault = logical(0);
    state.stringLoss = 0.0;
    state.dirt = 0.0;
    state = solar_update_faults(state);
end

function state = solar_reset(state, arguments)
    state.trip = '';
end

function state = solar_update_faults(state)
    text = '';
    if state.inverterFault, text = [text 'Inverter ']; end
    if state.stringLoss > 0.0, text = [text 'StringLoss ']; end
    if state.dirt > 0.0, text = [text 'Soiling ']; end
    state.activeFaults = strtrim(text);
end

function input = solar_severity()
    input = struct('name', 'severity', 'dataType', 'double', 'min', 0.0, 'max', 1.0, ...
        'description', 'From 0 (none) to 1 (full)', 'unit', '');
end

function descriptor = solar_tag(path, dataType, unit, source, description)
    descriptor = struct('path', path, 'dataType', dataType, 'unit', unit, 'min', [], 'max', [], ...
        'access', 'read', 'source', source, 'description', description);
end

function descriptor = solar_command(name, description, inputs, handler)
    descriptor = struct('name', name, 'description', description, 'inputs', {inputs}, 'outputs', {{}}, 'handler', handler);
end

function descriptor = solar_alarm(name, severity, message)
    descriptor = struct('name', name, 'severity', severity, 'message', message);
end

function descriptor = solar_column(column, tag, decimals)
    descriptor = struct('column', column, 'tag', tag, 'decimals', decimals);
end
