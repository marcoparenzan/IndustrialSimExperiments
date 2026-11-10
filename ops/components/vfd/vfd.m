function c = vfd_component()
    c = struct(); c.settings = struct(); c.state = []; c.inputs = []; c.outputs = [];
    c.phases = {struct('name', 'control', 'handler', @vfd_control), struct('name', 'protection', 'handler', @vfd_protection)};
    c.tags = {'OutputFrequency', 'OutputVoltage', 'BusVoltage', 'BusVoltageNominal', 'BrakeChopperActive', 'BrakingPowerW', 'FaultRelay', 'RunningRelay', 'AnalogOutFrequency', 'HeatsinkTemp'};
    c.commands = {'SetTargetFrequency', 'ResetTrip'};
end

function v = vfd_init(target)
    % target, bus, nominal bus, current/power feedback, excess energy, chopper, braking power,
    % fault/running relays, analog output, temperature, output f/V, four anomalies,
    % previous reset, run/reset/three multispeed terminals, analog reference
    nominal = sqrt(2.0) * 400.0;
    v = [target, nominal, nominal, 0, 0, 0, 0, 0, 0, 0, 0, 25, 0, 0, zeros(1, 11)];
end

function [v, trip, reset] = vfd_control(v, o, running, supplyVoltage, dt)
    trip = ''; reset = 0;
    if o.controlSource == 1
        reset = v(21) && ~v(19); v(19) = v(21); code = v(22) + 2 * v(23) + 4 * v(24);
        if code > 0, reference = o.multiStep(code); else
            if o.analogCurrent, fraction = (v(25) - 4.0) / 16.0; else, fraction = v(25) / 10.0; end
            reference = min(1.0, max(0.0, fraction)) * 50.0;
        end
        if v(20), v(1) = reference; else, v(1) = 0.0; end
    end
    base = supplyVoltage; if base <= 0, base = 400.0; end
    if v(15), base = 200.0; elseif v(16), base = 500.0; end
    loadPu = min(1.0, max(0.0, v(4) / 30.0));
    v(2) = base * (sqrt(2.0) - (sqrt(2.0) - 1.35) * loadPu);
    if v(18), trip = 'GroundFault'; end
    if ~running
        v = vfd_thermal(v, dt, 0.0); v(13) = 0.0; v(14) = 0.0; v(4) = 0.0; return;
    end
    difference = v(1) - v(13); if difference >= 0, rate = 10.0; else, rate = o.decel; end
    slew = rate * dt;
    if abs(difference) <= abs(slew), v(13) = v(1); else, v(13) = v(13) + sign(difference) * abs(slew); end
    command = 400.0 * max(0.1, v(13)) / 50.0; v(14) = min(400.0, command + 0.07 * 400.0);
end

function [v, trip] = vfd_protection(v, o, running, activeTrip, time, dt)
    trip = ''; losses = 0.02 * v(14) * max(0.0, v(4)); v = vfd_thermal(v, dt, losses);
    substeps = max(1, ceil(dt / 0.001)); h = dt / substeps; staticBus = v(2); nominal = v(3); energy = v(6); brake = 0.0;
    for k = 1:substeps
        dc = sqrt(staticBus ^ 2.0 + 2.0 * energy / 2.0e-3);
        if o.resistor > 0
            if dc > 1.15 * nominal, v(7) = 1.0; elseif dc < 1.10 * nominal, v(7) = 0.0; end
        else, v(7) = 0.0; end
        if v(7), brake = dc ^ 2.0 / o.resistor; else, brake = 0.0; end
        energy = max(0.0, energy + (max(0.0, -v(5)) - brake - energy / 0.1) * h);
    end
    v(6) = energy; v(8) = brake; v(2) = sqrt(staticBus ^ 2.0 + 2.0 * energy / 2.0e-3);
    if v(2) < 0.55 * nominal, trip = 'UnderVoltage'; end
    if isempty(trip) && v(2) > 1.20 * nominal, trip = 'OverVoltage'; end
    if isempty(trip) && v(4) > 1.6 * 30.0, trip = 'OverCurrent'; end
    if isempty(trip) && v(12) > 85.0, trip = 'OverTemp'; end
    if isempty(trip) && v(17) && mod(time, 0.5) < 1e-3, trip = 'PhaseLoss'; end
    v(9) = ~isempty(activeTrip) || ~isempty(trip); v(10) = running && isempty(trip) && v(13) > 0.0;
    v(11) = 10.0 * min(1.0, max(0.0, v(13) / 50.0));
end

function v = vfd_thermal(v, dt, loss)
    v(12) = v(12) + (loss / 25.0 - (v(12) - 25.0) / 40.0) * dt;
end
