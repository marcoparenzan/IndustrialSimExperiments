% A generic pressurised water reactor: the core (stage 1) and the plant around it (stage 2) of docs/PWR-PLAN.md.
% A teaching model with generic textbook numbers. It is NOT a validated plant model and must not be used for any
% safety, licensing or operational decision.
%
% The equations:
%   point kinetics   dn/dt  = ((rho - beta) / Lambda) n + sum(lambda_i C_i)
%                    dCi/dt = (beta_i / Lambda) n - lambda_i C_i                 i = 1..6 delayed neutron groups
%   written as dx/dt = A x with x = [n; C1..C6]. While rho is constant in a step the solution is exact:
%   x(t + h) = expm(A h) x(t), so the stiff system needs no small steps.
%   reactivity       rho = rodWorth (position/100 - criticalPosition) + aF (Tfuel - Tfuel0) + aC (Tcoolant - Tcoolant0)
%   decay heat       dH_j/dt = lambda_j (a_j n - H_j)      three groups, fractions of nominal power
%   thermal          Cf dTf/dt = P - hA (Tf - Tc)          P = Pnom (n (1 - sum a_j) + sum H_j)
%                    Cc dTh/dt = hA (Tf - Th) - W (Th - Tcold)          Th: hot leg, Tcold: cold leg
%   steam generator  Cp dTcold/dt = W (Th - Tcold) - Qsg,   Qsg = UA (Tavg - Tsat),   Tavg = (Th + Tcold) / 2
%                    Cs dTsat/dt = Qsg - Qsteam,            Qsteam = Qnom (valve Ps/Ps0 + dump),   Ps = Ps0 exp(k (Tsat - Tsat0))
%                    dL/dt = (feedwater - steam) / fillTime  steam generator level; the feedwater controller holds 50 %
%   pressuriser      dP/dt = (P0 + kP (Tavg - Tavg0) - P) / tauP,   level 50 % + kL (Tavg - Tavg0)   (a lumped surge model)
%   turbine          electric power = efficiency x steam heat; the valve follows the load demand at a limited speed
function component = pwr_component()
    settings = struct( ...
        'nominalPowerW', 3400.0e6, 'generationTime', 2.0e-5, ...
        'beta', [0.000215 0.001424 0.001274 0.002568 0.000748 0.000273], ...
        'lambda', [0.0124 0.0305 0.111 0.301 1.14 3.01], ...
        'decayFraction', [0.0230 0.0270 0.0160], 'decayRate', [1.0e-2 1.0e-3 1.0e-4], ...
        'fuelCapacity', 5.0e7, 'coolantCapacity', 1.5e8, 'fuelToCoolantK', 300.0, 'coolantRiseK', 30.0, ...
        'inletC', 280.0, 'steamGeneratorUA', 170.0e6, 'primaryCapacity', 1.0e8, 'secondaryCapacity', 4.5e9, 'tsatNominalC', 275.0, 'steamPressureNominalMpa', 5.9, 'steamPressureSlope', 0.0153, 'fillSeconds', 300.0, 'feedwaterGain', 0.02, 'levelDryoutPercent', 20.0, 'dumpGain', 5.0, 'dumpStart', 1.4, 'efficiency', 0.33, 'valveSpeed', 1.0, 'pressureNominalMpa', 15.5, 'pressureSlope', 0.08, 'pressureTau', 15.0, 'reliefMpa', 17.2, 'levelSlope', 1.2, 'fuelCoefficient', -2.5e-5, 'coolantCoefficient', -2.0e-4, ...
        'rodWorth', 0.05, 'rodCriticalPosition', 0.9, 'rodSpeed', 1.0, 'scramSpeed', 50.0, 'faultRodSpeed', 0.5, 'autoGain', 0.3, 'autoRefBaseC', 285.0, 'autoRefSlopeC', 10.0, ...
        'fluxTrip', 1.09, 'fuelTripC', 700.0, 'fluxAlarm', 1.04, 'fuelAlarmC', 650.0, 'resetFlux', 0.05, ...
        'highPressureTrip', 16.6, 'lowPressureTrip', 13.2, 'highPressureAlarm', 16.2, 'lowPressurizerLevelTrip', 17.0, ...
        'lowSgLevelTrip', 30.0, 'lowSgLevelAlarm', 40.0, 'hotLegTripC', 335.0, 'hotLegAlarmC', 325.0, ...
        'maxSubStep', 0.1);
    s = settings;
    BETA = sum(s.beta);
    A = zeros(7, 7);
    A(1, 1) = -BETA / s.generationTime;
    A(1, 2:7) = s.lambda;
    A(2:7, 1) = (s.beta / s.generationTime).';
    A(2:7, 2:7) = -diag(s.lambda);
    coolantC = s.inletC + s.coolantRiseK;
    fuelC = coolantC + s.fuelToCoolantK;
    coldC = s.inletC;
    x = [1.0; (s.beta ./ (s.generationTime * s.lambda)).'];
    state = struct('settings', settings, 'A', A, 'x', x, 'n', 1.0, 'decay', s.decayFraction, ...
        'fuelC', fuelC, 'coolantC', coolantC, 'fuelRefC', fuelC, 'coldC', coldC, 'avgRefC', 0.5 * (coolantC + coldC), ...
        'tsatC', s.tsatNominalC, 'sgLevel', 50.0, 'feedwater', 1.0, 'steam', 1.0, 'pressure', s.pressureNominalMpa, ...
        'pressurizerLevel', 50.0, 'valve', 100.0, 'load', 100.0, 'flowFraction', 1.0, ...
        'steamMpa', s.steamPressureNominalMpa, 'electricMw', s.efficiency * s.nominalPowerW / 1.0e6, ...
        'feedwaterLoss', logical(0), 'turbineTrip', logical(0), 'relief', logical(0), ...
        'rodPos', 100.0 * s.rodCriticalPosition, 'rodTarget', 100.0 * s.rodCriticalPosition, 'rodFault', 0.0, 'rodAuto', logical(0), ...
        'rho', 0.0, 'powerW', s.nominalPowerW, 'decayHeat', sum(s.decayFraction), ...
        'trip', '', 'scrammed', logical(0), 'blockedBy', '', 'activeFaults', '', 'activeAlarms', '', 'time', 0.0);
    tags = { ...
        pwr_tag('Core.NeutronPower', 'double', 'fraction', 'state.n', 'Neutron power, 1 is nominal'), ...
        pwr_tag('Core.ThermalPower', 'double', 'MW', 'state.powerMw', 'Thermal power, fission plus decay heat'), ...
        pwr_tag('Core.DecayHeat', 'double', 'fraction', 'state.decayHeat', 'Decay heat, fraction of nominal power'), ...
        pwr_tag('Core.Reactivity', 'double', 'pcm', 'state.rhoPcm', 'Reactivity, 1 pcm = 1e-5'), ...
        pwr_tag('Core.FuelTemperature', 'double', 'degC', 'state.fuelC', 'Lumped fuel temperature'), ...
        pwr_tag('Core.CoolantTemperature', 'double', 'degC', 'state.coolantC', 'Lumped coolant temperature (hot leg)'), ...
        pwr_tag('Core.AverageTemperature', 'double', 'degC', 'state.avgC', 'Average of hot and cold leg'), ...
        pwr_tag('Primary.ColdLegTemperature', 'double', 'degC', 'state.coldC', 'Steam generator outlet'), ...
        pwr_tag('Primary.Pressure', 'double', 'MPa', 'state.pressure', 'Pressuriser pressure'), ...
        pwr_tag('Primary.PressurizerLevel', 'double', 'percent', 'state.pressurizerLevel', 'Pressuriser level'), ...
        pwr_tag('Primary.FlowFraction', 'double', 'fraction', 'state.flowFraction', 'Coolant flow, 1 is nominal'), ...
        pwr_tag('Secondary.SteamPressure', 'double', 'MPa', 'state.steamMpa', 'Steam generator pressure'), ...
        pwr_tag('Secondary.SteamGeneratorLevel', 'double', 'percent', 'state.sgLevel', 'Steam generator level'), ...
        pwr_tag('Secondary.SteamFlow', 'double', 'fraction', 'state.steam', 'Steam flow, 1 is nominal'), ...
        pwr_tag('Secondary.FeedwaterFlow', 'double', 'fraction', 'state.feedwater', 'Feedwater flow, 1 is nominal'), ...
        pwr_tag('Turbine.Valve', 'double', 'percent', 'state.valve', 'Turbine control valve opening'), ...
        pwr_tag('Turbine.LoadDemand', 'double', 'percent', 'state.load', 'Load the operator asks for'), ...
        pwr_tag('Turbine.ElectricPower', 'double', 'MW', 'state.electricMw', 'Power to the grid'), ...
        pwr_tag('Rods.Position', 'double', 'percent', 'state.rodPos', 'Control rods, percent withdrawn'), ...
        pwr_tag('Rods.Target', 'double', 'percent', 'state.rodTarget', 'Position the rod drive moves to'), ...
        pwr_tag('Rods.Automatic', 'logical', '', 'state.rodAuto', 'The rods follow the temperature program'), ...
        pwr_tag('Machine.Scrammed', 'logical', '', 'state.scrammed', 'Rods are dropping or in'), ...
        pwr_tag('Machine.ActiveTrip', 'char', '', 'state.trip', 'Latched trip'), ...
        pwr_tag('Machine.ResetBlockedBy', 'char', '', 'state.blockedBy', 'Why the last reset was refused'), ...
        pwr_tag('Faults.Active', 'char', '', 'state.activeFaults', 'Injected faults'), ...
        pwr_tag('Alarms.Active', 'char', '', 'state.activeAlarms', 'Alarms that are active') ...
    };
    position = {struct('name', 'position', 'dataType', 'double', 'min', 0.0, 'max', 100.0, ...
        'description', 'Rod position, percent withdrawn', 'unit', 'percent')};
    loadInput = {struct('name', 'percent', 'dataType', 'double', 'min', 0.0, 'max', 100.0, ...
        'description', 'Load, percent of nominal', 'unit', 'percent')};
    commands = { ...
        pwr_command('SetRodTarget', 'Move the control rods to a position at the normal speed', position, @pwr_set_rod_target), ...
        pwr_command('Scram', 'Drop all rods: manual trip', {}, @pwr_scram), ...
        pwr_command('ResetScram', 'Clear the trip when its cause is gone; rods stay where they are', {}, @pwr_reset), ...
        pwr_command('AutoRods', 'Rods hold the average temperature to the load program', {}, @pwr_auto_rods), ...
        pwr_command('ManualRods', 'Rods stay where they are until SetRodTarget', {}, @pwr_manual_rods), ...
        pwr_command('SetLoad', 'Ask the turbine for a load, percent of nominal', loadInput, @pwr_set_load), ...
        pwr_command('FaultFeedwaterLoss', 'The feedwater pumps stop', {pwr_severity()}, @pwr_fault_feedwater), ...
        pwr_command('FaultTurbineTrip', 'The turbine stops and its valve closes', {pwr_severity()}, @pwr_fault_turbine), ...
        pwr_command('FaultRodWithdrawal', 'The rod drive withdraws the rods on its own', {pwr_severity()}, @pwr_fault_withdrawal), ...
        pwr_command('ClearFaults', 'Remove every injected fault (a latched trip stays)', {}, @pwr_clear_faults) ...
    };
    alarms = { ...
        pwr_alarm('Trip.HighFlux', 900.0, 'Reactor tripped on high neutron power'), ...
        pwr_alarm('Trip.HighFuelTemperature', 900.0, 'Reactor tripped on high fuel temperature'), ...
        pwr_alarm('Trip.HighPressure', 900.0, 'Reactor tripped on high primary pressure'), ...
        pwr_alarm('Trip.LowPressure', 900.0, 'Reactor tripped on low primary pressure'), ...
        pwr_alarm('Trip.LowPressurizerLevel', 900.0, 'Reactor tripped on low pressuriser level'), ...
        pwr_alarm('Trip.LowSteamGeneratorLevel', 900.0, 'Reactor tripped on low steam generator level'), ...
        pwr_alarm('Trip.HighCoolantTemperature', 900.0, 'Reactor tripped on high hot leg temperature'), ...
        pwr_alarm('Trip.TurbineTrip', 900.0, 'Reactor tripped: turbine stopped at power'), ...
        pwr_alarm('Trip.ManualScram', 700.0, 'Reactor scrammed by the operator'), ...
        pwr_alarm('PressureHigh', 500.0, 'Primary pressure above 16.2 MPa'), ...
        pwr_alarm('ReliefOpen', 600.0, 'The pressuriser relief valve is open'), ...
        pwr_alarm('SteamGeneratorLevelLow', 500.0, 'Steam generator level below 40 percent'), ...
        pwr_alarm('HotLegTemperatureHigh', 500.0, 'Hot leg above 325 degC'), ...
        pwr_alarm('TurbineTripped', 600.0, 'The turbine is tripped'), ...
        pwr_alarm('NeutronPowerHigh', 500.0, 'Neutron power above 104 percent'), ...
        pwr_alarm('FuelTemperatureHigh', 500.0, 'Fuel temperature above 650 degC') ...
    };
    state = pwr_derive(state);
    component = struct('name', 'PWR1', 'settings', settings, 'state', state, 'step', @pwr_step, ...
        'tags', {tags}, 'commands', {commands}, 'alarms', {alarms});
end

function state = pwr_step(state, dt)
    if ~isfinite(dt) || dt < 0.0, error('delta time must be finite and nonnegative'); end
    remaining = dt;
    while remaining > 1.0e-12
        h = min(remaining, state.settings.maxSubStep);
        state = pwr_substep(state, h);
        remaining = remaining - h;
    end
    state = pwr_protect(state);
    state.time = state.time + dt;
end

function state = pwr_substep(state, h)
    s = state.settings;
    % control rods: the drop is fast, a fault withdraws them; in automatic they hold the average temperature to a
    % program that rises with the turbine load; otherwise they follow the target slowly
    avg = 0.5 * (state.coolantC + state.coldC);
    if state.scrammed
        state.rodPos = max(0.0, state.rodPos - s.scramSpeed * h);
    elseif state.rodFault > 0.0
        state.rodPos = min(100.0, state.rodPos + state.rodFault * s.faultRodSpeed * h);
    elseif state.rodAuto
        reference = s.autoRefBaseC + s.autoRefSlopeC * state.valve / 100.0;
        rate = max(-s.rodSpeed, min(s.rodSpeed, s.autoGain * (reference - avg)));
        state.rodPos = min(100.0, max(0.0, state.rodPos + rate * h));
        state.rodTarget = state.rodPos;
    else
        gap = state.rodTarget - state.rodPos;
        move = min(abs(gap), s.rodSpeed * h);
        if gap < 0.0, move = -move; end
        state.rodPos = state.rodPos + move;
    end
    avg = 0.5 * (state.coolantC + state.coldC);
    state.rho = s.rodWorth * (state.rodPos / 100.0 - s.rodCriticalPosition) ...
        + s.fuelCoefficient * (state.fuelC - state.fuelRefC) ...
        + s.coolantCoefficient * (avg - state.avgRefC);
    % kinetics: exact for a reactivity that is constant in the step
    state.A(1, 1) = (state.rho - sum(s.beta)) / s.generationTime;
    state.x = expm(state.A * h) * state.x;
    state.n = state.x(1);
    % decay heat
    state.decay = state.decay + h * s.decayRate .* (s.decayFraction * state.n - state.decay);
    power = s.nominalPowerW * (state.n * (1.0 - sum(s.decayFraction)) + sum(state.decay));

    % turbine: the valve follows the load demand slowly; a scram or a turbine trip closes it
    target = state.load;
    if state.scrammed || state.turbineTrip, target = 0.0; end
    gap = target - state.valve;
    move = min(abs(gap), s.valveSpeed * h);
    if state.turbineTrip || state.scrammed, move = abs(gap); end
    if gap < 0.0, move = -move; end
    state.valve = state.valve + move;
    % steam generator: heat from the primary side, steam taken by the valve and a dump that opens on high pressure
    ps = s.steamPressureNominalMpa * exp(s.steamPressureSlope * (state.tsatC - s.tsatNominalC));
    pratio = ps / s.steamPressureNominalMpa;
    dump = min(0.5, max(0.0, s.dumpGain * (pratio - s.dumpStart)));
    steam = state.valve / 100.0 * pratio + dump;
    ua = s.steamGeneratorUA * min(1.0, max(0.0, state.sgLevel / s.levelDryoutPercent));
    qsg = ua * (avg - state.tsatC);
    state.tsatC = state.tsatC + h * (qsg - s.nominalPowerW * steam) / s.secondaryCapacity;
    % feedwater holds the level unless the pumps are lost
    state.feedwater = 0.0;
    if ~state.feedwaterLoss
        state.feedwater = min(1.2, max(0.0, steam + s.feedwaterGain * (50.0 - state.sgLevel)));
    end
    state.sgLevel = min(100.0, max(0.0, state.sgLevel + h * (state.feedwater - steam) * 100.0 / s.fillSeconds));
    state.steam = steam;
    state.steamMpa = ps;
    state.electricMw = s.efficiency * s.nominalPowerW * state.valve / 100.0 * pratio / 1.0e6;
    % primary loop: core, then the cold leg that carries the steam generator duty
    conductance = s.nominalPowerW / s.fuelToCoolantK;
    flow = state.flowFraction * s.nominalPowerW / s.coolantRiseK;
    state.fuelC = state.fuelC + h * (power - conductance * (state.fuelC - state.coolantC)) / s.fuelCapacity;
    state.coolantC = state.coolantC + h * (conductance * (state.fuelC - state.coolantC) ...
        - flow * (state.coolantC - state.coldC)) / s.coolantCapacity;
    state.coldC = state.coldC + h * (flow * (state.coolantC - state.coldC) - qsg) / s.primaryCapacity;
    state.powerW = power;
    % pressuriser: lumped surge model, pressure follows the average temperature; the relief valve caps it
    avg = 0.5 * (state.coolantC + state.coldC);
    wanted = s.pressureNominalMpa + s.pressureSlope * (avg - state.avgRefC);
    state.pressure = state.pressure + h * (wanted - state.pressure) / s.pressureTau;
    state.relief = state.pressure > s.reliefMpa;
    if state.relief, state.pressure = s.reliefMpa; end
    state.pressurizerLevel = min(100.0, max(0.0, 50.0 + s.levelSlope * (avg - state.avgRefC)));
    state = pwr_derive(state);
end

function state = pwr_derive(state)
    state.powerMw = state.powerW / 1.0e6;
    state.rhoPcm = state.rho * 1.0e5;
    state.decayHeat = sum(state.decay);
    state.avgC = 0.5 * (state.coolantC + state.coldC);
end

function cause = pwr_trip_cause(state)
    s = state.settings;
    cause = '';
    if state.n > s.fluxTrip
        cause = 'HighFlux';
    elseif state.fuelC > s.fuelTripC
        cause = 'HighFuelTemperature';
    elseif state.coolantC > s.hotLegTripC
        cause = 'HighCoolantTemperature';
    elseif state.pressure > s.highPressureTrip
        cause = 'HighPressure';
    elseif state.pressure < s.lowPressureTrip
        cause = 'LowPressure';
    elseif state.pressurizerLevel < s.lowPressurizerLevelTrip
        cause = 'LowPressurizerLevel';
    elseif state.sgLevel < s.lowSgLevelTrip
        cause = 'LowSteamGeneratorLevel';
    elseif state.turbineTrip && state.n > 0.5
        cause = 'TurbineTrip';
    end
end

function state = pwr_protect(state)
    s = state.settings;
    if isempty(state.trip)
        cause = pwr_trip_cause(state);
        if ~isempty(cause)
            state.trip = cause;
            state.scrammed = logical(1);
            state.rodAuto = logical(0);
            state.rodTarget = 0.0;
        end
    end
    text = '';
    if ~isempty(state.trip), text = ['Trip.' state.trip ' ']; end
    if state.n > s.fluxAlarm, text = [text 'NeutronPowerHigh ']; end
    if state.fuelC > s.fuelAlarmC, text = [text 'FuelTemperatureHigh ']; end
    if state.pressure > s.highPressureAlarm, text = [text 'PressureHigh ']; end
    if state.relief, text = [text 'ReliefOpen ']; end
    if state.sgLevel < s.lowSgLevelAlarm, text = [text 'SteamGeneratorLevelLow ']; end
    if state.coolantC > s.hotLegAlarmC, text = [text 'HotLegTemperatureHigh ']; end
    if state.turbineTrip, text = [text 'TurbineTripped ']; end
    state.activeAlarms = strtrim(text);
end

function state = pwr_set_load(state, arguments)
    state.load = arguments.percent;
end

function state = pwr_fault_feedwater(state, arguments)
    state.feedwaterLoss = arguments.severity > 0.0;
    state = pwr_update_faults(state);
end

function state = pwr_fault_turbine(state, arguments)
    state.turbineTrip = arguments.severity > 0.0;
    state = pwr_update_faults(state);
end

function state = pwr_auto_rods(state, arguments)
    if ~state.scrammed, state.rodAuto = logical(1); end
end

function state = pwr_manual_rods(state, arguments)
    state.rodAuto = logical(0);
    state.rodTarget = state.rodPos;
end

function state = pwr_set_rod_target(state, arguments)
    state.rodAuto = logical(0);
    state.rodTarget = arguments.position;
end

function state = pwr_scram(state, arguments)
    if isempty(state.trip), state.trip = 'ManualScram'; end
    state.scrammed = logical(1);
    state.rodAuto = logical(0);
    state.rodTarget = 0.0;
end

% A refused reset is not an error: a command that raises would stop the machine. The tag says why.
function state = pwr_reset(state, arguments)
    reason = '';
    if state.rodFault > 0.0
        reason = 'RodFaultActive';
    else
        reason = pwr_trip_cause(state);
    end
    if isempty(reason) && state.n > state.settings.resetFlux
        reason = 'NeutronPowerNotLow';
    end
    state.blockedBy = reason;
    if isempty(reason)
        state.trip = '';
        state.scrammed = logical(0);
        state.rodTarget = state.rodPos;
    end
end

function state = pwr_fault_withdrawal(state, arguments)
    state.rodFault = arguments.severity;
    state = pwr_update_faults(state);
end

function state = pwr_clear_faults(state, arguments)
    state.rodFault = 0.0;
    state.feedwaterLoss = logical(0);
    state.turbineTrip = logical(0);
    state = pwr_update_faults(state);
end

function state = pwr_update_faults(state)
    text = '';
    if state.rodFault > 0.0, text = [text 'RodWithdrawal ']; end
    if state.feedwaterLoss, text = [text 'FeedwaterLoss ']; end
    if state.turbineTrip, text = [text 'TurbineTrip ']; end
    state.activeFaults = strtrim(text);
end

function input = pwr_severity()
    input = struct('name', 'severity', 'dataType', 'double', 'min', 0.0, 'max', 1.0, ...
        'description', 'From 0 (none) to 1 (full)', 'unit', '');
end

function descriptor = pwr_tag(path, dataType, unit, source, description)
    descriptor = struct('path', path, 'dataType', dataType, 'unit', unit, 'min', [], 'max', [], ...
        'access', 'read', 'source', source, 'description', description);
end

function descriptor = pwr_command(name, description, inputs, handler)
    descriptor = struct('name', name, 'description', description, 'inputs', {inputs}, 'outputs', {{}}, 'handler', handler);
end

function descriptor = pwr_alarm(name, severity, message)
    descriptor = struct('name', name, 'severity', severity, 'message', message);
end
