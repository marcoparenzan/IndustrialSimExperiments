function c = supply_component()
    c = struct(); c.settings = struct(); c.state = []; c.inputs = []; c.outputs = [];
    c.phases = {struct('name', 'supply', 'handler', @supply_step)};
    c.tags = {'LineLineVoltage', 'Frequency'}; c.commands = {};
end

function s = supply_init()
    % target V/f, output V/f, then the three anomaly flags
    s = [400.0, 50.0, 400.0, 50.0, 0.0, 0.0, 0.0];
end

function s = supply_step(s, dt)
    vt = s(1); if vt <= 0, vt = 400.0; end
    ft = s(2); if ft <= 0, ft = 50.0; end
    if s(5), vt = 200.0; elseif s(6), vt = 500.0; end
    if s(7), ft = 50.0; end
    s(3) = supply_slew(s(3), vt, 500.0 * dt);
    s(4) = supply_slew(s(4), ft, 10.0 * dt);
end

function value = supply_slew(value, target, limit)
    difference = target - value;
    if abs(difference) <= limit, value = target; else, value = value + sign(difference) * limit; end
end
