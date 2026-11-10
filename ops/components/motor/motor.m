function c = motor_component()
    c = struct(); c.settings = struct(); c.state = []; c.inputs = []; c.outputs = [];
    c.phases = {struct('name', 'electromechanical', 'handler', @motor_step)};
    c.tags = {'SpeedRpm', 'PhaseCurrent'}; c.commands = {};
end

function m = motor_init()
    trated = 7500.0 / (2.0 * pi * 1440.0 / 60.0);
    % speed, torque, rated torque/voltage, current, shaft power, four anomaly flags
    m = [0.0, 0.0, trated, 400.0, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0];
end

function m = motor_step(m, driveFrequency, driveVoltage, loadTorque, dt)
    f = max(0.1, abs(driveFrequency)); nsync = 60.0 * f / 2.0;
    if nsync <= 1e-3, slip = 1.0; else, slip = (nsync - m(1)) / nsync; end
    sm = abs(slip); vf = (driveVoltage / max(10.0, m(4))) / (f / 50.0); vf = min(1.2, max(0.0, vf));
    torquePu = vf ^ 2.0 * sign(slip) * sm / (sm + 0.03); maxTorque = 2.2 * m(3);
    torque = min(maxTorque, max(-maxTorque, torquePu * m(3)));
    load = loadTorque + 0.003 * abs(m(1)) + sign(m(1));
    if m(8), load = load + 80.0; end
    if m(9), load = load + 5.0; end
    rpmToRad = 2.0 * pi / 60.0; stiffness = 0.003 / rpmToRad;
    if abs(torquePu * m(3)) < maxTorque
        stiffness = stiffness + m(3) * vf ^ 2.0 / nsync * 0.03 / (sm + 0.03) ^ 2.0 / rpmToRad;
    end
    acceleration = (torque - load) / max(1e-6, 0.20 + dt * stiffness);
    m(1) = m(1) + acceleration * 60.0 / (2.0 * pi) * dt;
    if m(1) < 0.0 && driveFrequency >= 0.0, m(1) = 0.0; end
    current = abs(torque) / max(1e-3, m(3)) / max(0.2, vf) * 15.0;
    if m(7), current = current * 1.7; torque = torque * 0.6; end
    m(2) = torque; m(5) = current; m(6) = torque * m(1) * 2.0 * pi / 60.0;
end
