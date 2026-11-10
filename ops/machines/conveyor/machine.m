function c = conveyor_component()
    c = struct(); c.settings = struct(); c.state = []; c.inputs = []; c.outputs = [];
    c.phases = {'spawn', 'supply', 'vfd.control', 'motor', 'vfd.protection', 'move'};
    c.step = @conveyor_step; c.tags = conveyor_tag_names(); c.commands = {'SetTargetFrequency'};
end

function s = conveyor_init(segmentCount, decel, resistor)
    o = struct('segmentCount', segmentCount, 'length', 50.0, 'target', 30.0, 'spawnPeriod', 1.0, 'packageMass', 5.0, ...
        'pulley', 0.15, 'gear', 12.0, 'efficiency', 0.9, 'rolling', 0.03, 'decel', decel, 'resistor', resistor, ...
        'controlSource', 0.0, 'analogCurrent', 0.0, 'multiStep', [10, 20, 30, 40, 45, 50, 50]);
    s = struct(); s.options = o; s.sim = struct('time', 0.0, 'running', 1.0, 'activeTrip', ''); s.nextSpawn = 0.0;
    s.packages = zeros(0, 2); s.supply = supply_init(); s.vfd = zeros(segmentCount, 25); s.motor = zeros(segmentCount, 10);
    s.segment = zeros(segmentCount, 5); length = o.length / segmentCount;
    for i = 1:segmentCount
        s.vfd(i, :) = vfd_init(o.target); s.motor(i, :) = motor_init();
        s.segment(i, :) = [(i - 1) * length, i * length, 3.0, 3.0, 0.0];
    end
end

function s = conveyor_step(s, dt)
    o = s.options; s.sim.time = s.sim.time + dt;
    while s.sim.time >= s.nextSpawn
        s.packages = [s.packages; 0.0, o.packageMass]; s.nextSpawn = s.nextSpawn + o.spawnPeriod;
    end
    s.supply = supply_step(s.supply, dt);
    for i = 1:o.segmentCount
        v = s.vfd(i, :); [v, request, reset] = vfd_control(v, o, s.sim.running, s.supply(3), dt);
        if reset && ~isempty(s.sim.activeTrip), s.sim.activeTrip = ''; s.sim.running = 1.0; end
        s.sim = conveyor_trip(s.sim, request);
        m = s.motor(i, :); speed = conveyor_belt_speed(o, m(1)); acceleration = (speed - s.segment(i, 5)) / dt; s.segment(i, 5) = speed;
        if isempty(s.packages), mass = 0.0; else
            mask = s.packages(:, 1) >= s.segment(i, 1) & s.packages(:, 1) < s.segment(i, 2); mass = sum(s.packages(mask, 2));
        end
        force = mass * 9.81 * o.rolling + mass * acceleration;
        s.segment(i, 4) = s.segment(i, 3) + force * o.pulley / (o.gear * o.efficiency);
        m = motor_step(m, v(13), v(14), s.segment(i, 4), dt); v(4) = m(5); v(5) = m(6);
        [v, request] = vfd_protection(v, o, s.sim.running, s.sim.activeTrip, s.sim.time, dt);
        s.sim = conveyor_trip(s.sim, request); s.vfd(i, :) = v; s.motor(i, :) = m;
    end
    length = o.length / o.segmentCount;
    for p = 1:size(s.packages, 1)
        i = min(o.segmentCount, max(1, floor(s.packages(p, 1) / length) + 1));
        s.packages(p, 1) = s.packages(p, 1) + conveyor_belt_speed(o, s.motor(i, 1)) * dt;
    end
    if ~isempty(s.packages), s.packages = s.packages(s.packages(:, 1) < o.length, :); end
end

function s = conveyor_set_target(s, frequency)
    s.vfd(:, 1) = frequency;
end

function sim = conveyor_trip(sim, request)
    if isempty(sim.activeTrip) && ~isempty(request), sim.activeTrip = request; sim.running = 0.0; end
end

function speed = conveyor_belt_speed(o, rpm)
    speed = 2.0 * pi * rpm / 60.0 * o.pulley / o.gear;
end

function names = conveyor_tag_names()
    names = {'Supply.LineLineVoltage', 'Supply.Frequency', 'Packages.Count', 'Packages.Positions', 'Packages.Masses', ...
        'Vfd.OutputFrequency', 'Vfd.OutputVoltage', 'Vfd.BusVoltage', 'Vfd.BusVoltageNominal', 'Vfd.BrakeChopperActive', ...
        'Vfd.BrakingPowerW', 'Vfd.FaultRelay', 'Vfd.RunningRelay', 'Vfd.AnalogOutFrequency', 'Vfd.HeatsinkTemp', ...
        'Motor.SpeedRpm', 'Motor.PhaseCurrent', 'Machine.Running', 'Machine.ActiveTrip'};
end
