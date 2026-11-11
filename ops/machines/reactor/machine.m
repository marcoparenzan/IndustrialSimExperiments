function component = reactor_component()
    settings = struct('periodSeconds', 0.5, 'ambientC', 20.0, 'gainPerTick', 0.08, 'clockToleranceSeconds', 1e-12);
    state = struct('settings', settings, 'time', 0.0, 'nextTick', settings.periodSeconds, ...
        'temperature', 20.0, 'setpoint', 60.0, 'running', logical(0), 'profile', [20.0 40.0 60.0], 'recipeName', 'Standard', 'recipeRevision', 1.0, 'recipeSteps', [20.0 40.0 60.0]);
    tags = { ...
        reactor_tag('Reactor1.Temperature', 'double', 'degC', [], [], 'read', 'state.temperature', 'Course reactor temperature'), ...
        reactor_tag('Reactor1.Setpoint', 'double', 'degC', 20.0, 90.0, 'readwrite', 'state.setpoint', 'Requested target'), ...
        reactor_tag('Reactor1.Running', 'logical', '', [], [], 'read', 'state.running', 'Shared course run latch'), ...
        reactor_tag('Reactor1.Profile', 'double[]', 'degC', [], [], 'readwrite', 'state.profile', 'Course demonstration profile; not sequenced') ...
    };
    target = struct('name', 'Target', 'dataType', 'double', 'unit', 'degC', 'min', 20.0, 'max', 90.0, 'description', 'Course recipe target');
    commands = { ...
        reactor_command('Start', {}, @reactor_start, 'Set run latch; repeated calls are idempotent'), ...
        reactor_command('Stop', {}, @reactor_stop, 'Clear run latch; cooling continues'), ...
        reactor_command('ApplyRecipe', {target}, @reactor_apply_recipe, 'Set target without changing run latch'), ...
        reactor_command('LoadRecipe', { ...
            struct('name', 'Name', 'dataType', 'char'), ...
            struct('name', 'Revision', 'dataType', 'double'), target, ...
            struct('name', 'Steps', 'dataType', 'double[]')}, @reactor_load_recipe, 'Course coordinator validates the complete recipe before enqueue') ...
    };
    component = struct('name', 'Reactor1', 'settings', settings, 'state', state, 'inputs', struct(), 'outputs', struct(), ...
        'phases', {{'course.tick'}}, 'step', @reactor_step, 'tags', {tags}, 'commands', {commands}, 'writeTag', @reactor_write_tag);
end

function state = reactor_step(state, dt)
    if ~isfinite(dt) || dt < 0.0, error('delta time must be finite and nonnegative'); end
    state.time = state.time + dt;
    while state.time + state.settings.clockToleranceSeconds >= state.nextTick
        target = state.settings.ambientC;
        if state.running, target = state.setpoint; end
        state.temperature = state.temperature + (target - state.temperature) * state.settings.gainPerTick;
        state.nextTick = state.nextTick + state.settings.periodSeconds;
    end
end

function state = reactor_start(state, arguments)
    state.running = logical(1);
end

function state = reactor_stop(state, arguments)
    state.running = logical(0);
end

function state = reactor_apply_recipe(state, arguments)
    state.setpoint = arguments.Target;
end

function state = reactor_load_recipe(state, arguments)
    state.recipeName = arguments.Name;
    state.recipeRevision = arguments.Revision;
    state.recipeSteps = arguments.Steps;
    state.setpoint = arguments.Target;
end

function state = reactor_write_tag(state, path, value)
    if strcmp(path, 'Reactor1.Profile')
        state.profile = value;
        return;
    end
    if strcmp(path, 'Reactor1.Setpoint')
        state.setpoint = value;
        return;
    end
    error('Tag is not writable: %s', path);
end

function descriptor = reactor_tag(path, dataType, unit, minimum, maximum, access, source, description)
    descriptor = struct('path', path, 'dataType', dataType, 'unit', unit, 'min', minimum, 'max', maximum, ...
        'access', access, 'source', source, 'description', description);
end

function descriptor = reactor_command(name, inputs, handler, description)
    descriptor = struct('name', name, 'description', description, 'inputs', {inputs}, 'outputs', {{}}, 'handler', handler);
end
