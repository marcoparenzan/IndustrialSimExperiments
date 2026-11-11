function component = water_component()
    settings = struct('periodSeconds', 0.5, 'phasePerTick', 0.2, 'signalAmplitude', 0.015, ...
        'filterAmplitude', 0.3, 'totalizerPerTick', 30.4, 'clockToleranceSeconds', 1e-12);
    names = {'Influent', 'FilterLevel', 'Well1', 'Well2', 'Well4', 'GST1', 'GST2', 'GST3', ...
        'Pressure', 'LowPressure', 'Distribution', 'Totalizer', 'Filter1', 'Filter2', 'Filter3', 'Filter4', ...
        'Filter5', 'Filter6', 'Filter7', 'Filter8'};
    % Units are from the course HMI (the UA server has no water EUInformation).
    units = {'MGD', 'in', 'ft', 'ft', 'ft', 'ft', 'ft', 'ft', 'PSI', 'PSI', 'GPM', 'gal', ...
        'GPM', 'GPM', 'GPM', 'GPM', 'GPM', 'GPM', 'GPM', 'GPM'};
    state = struct('settings', settings, 'time', 0.0, 'nextTick', settings.periodSeconds, 'tick', 0.0, ...
        'running', logical(0), 'signals', struct());
    initial = [5.2 5.1 6.2 7.3 4.5 35.0 32.1 32.2 95.3 12.5 3650.0 0.0 540.8 535.7 537.4 536.9 525.3 526.6 530.4 528.6];
    state.names = names;
    tags = {};
    for index = 1:length(names)
        name = names{index};
        state.signals.(name) = initial(index);
        tags{end + 1} = struct('path', ['WaterPlant.' name], 'dataType', 'double', 'unit', units{index}, 'min', [], 'max', [], ...
            'access', 'read', 'source', ['state.signals.' name], 'description', 'Course demonstration signal; HMI units, range unspecified');
    end
    tags{end + 1} = struct('path', 'Reactor1.Running', 'dataType', 'logical', 'unit', '', 'min', [], 'max', [], ...
        'access', 'read', 'source', 'state.running', 'description', 'Mirror of shared course reactor run latch; synchronize Start/Stop');
    commands = { ...
        water_command('Start', @water_start, 'Mirror course reactor Start'), ...
        water_command('Stop', @water_stop, 'Mirror course reactor Stop') ...
    };
    component = struct('name', 'WaterPlant', 'settings', settings, 'state', state, 'inputs', struct(), 'outputs', struct(), ...
        'phases', {{'course.tick'}}, 'step', @water_step, 'tags', {tags}, 'commands', {commands});
end

function state = water_step(state, dt)
    if ~isfinite(dt) || dt < 0.0, error('delta time must be finite and nonnegative'); end
    state.time = state.time + dt;
    while state.time + state.settings.clockToleranceSeconds >= state.nextTick
        for index = 1:length(state.names)
            name = state.names{index};
            value = state.signals.(name);
            if strcmp(name, 'Totalizer')
                if state.running, value = value + state.settings.totalizerPerTick; end
            else
                amplitude = state.settings.signalAmplitude;
                if index >= 13, amplitude = state.settings.filterAmplitude; end
                value = value + sin(state.tick * state.settings.phasePerTick + index - 1.0) * amplitude;
            end
            state.signals.(name) = value;
        end
        state.tick = state.tick + 1.0;
        state.nextTick = state.nextTick + state.settings.periodSeconds;
    end
end

function state = water_start(state, arguments)
    state.running = logical(1);
end

function state = water_stop(state, arguments)
    state.running = logical(0);
end

function descriptor = water_command(name, handler, description)
    descriptor = struct('name', name, 'description', description, 'inputs', {{}}, 'outputs', {{}}, 'handler', handler);
end
