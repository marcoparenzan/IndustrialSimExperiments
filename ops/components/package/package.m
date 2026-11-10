function component = package_component(massKg)
    settings = struct('minimumMassKg', 0.5, 'maximumMassKg', 20.0, 'defaultMassKg', 1.0);
    if nargin < 1, massKg = settings.defaultMassKg; end
    state = struct('positionM', 0.0, 'massKg', massKg);
    inputs = struct('beltSpeedMetersPerSecond', 0.0);
    outputs = struct('positionM', state.positionM, 'massKg', state.massKg);
    phases = {struct('name', 'move', 'handler', @package_move_phase)};
    tags = { ...
        package_tag('Position', 'double', 'm', 0.0, [], 'read', 'state.positionM', 'Position along conveyor'), ...
        package_tag('Mass', 'double', 'kg', settings.minimumMassKg, settings.maximumMassKg, 'read', 'state.massKg', 'Package mass') ...
    };
    component = struct('settings', settings, 'state', state, 'inputs', inputs, 'outputs', outputs, ...
        'phases', {phases}, 'tags', {tags}, 'commands', {{}});
end

function package = package_move_phase(package, dt)
    package.state.positionM = package.state.positionM + package.inputs.beltSpeedMetersPerSecond * dt;
    package.outputs.positionM = package.state.positionM;
    package.outputs.massKg = package.state.massKg;
end

function descriptor = package_tag(path, dataType, unit, minimum, maximum, access, source, description)
    descriptor = struct('path', path, 'dataType', dataType, 'unit', unit, 'min', minimum, 'max', maximum, ...
        'access', access, 'source', source, 'description', description);
end
