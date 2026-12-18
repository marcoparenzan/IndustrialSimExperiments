% A generic pressurised water reactor core, stage 1 of docs/PWR-PLAN.md.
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
%                    Cc dTc/dt = hA (Tf - Tc) - W (Tc - Tin)
function component = pwr_component()
    settings = struct( ...
        'nominalPowerW', 3400.0e6, 'generationTime', 2.0e-5, ...
        'beta', [0.000215 0.001424 0.001274 0.002568 0.000748 0.000273], ...
        'lambda', [0.0124 0.0305 0.111 0.301 1.14 3.01], ...
        'decayFraction', [0.0230 0.0270 0.0160], 'decayRate', [1.0e-2 1.0e-3 1.0e-4], ...
        'fuelCapacity', 5.0e7, 'coolantCapacity', 1.5e8, 'fuelToCoolantK', 300.0, 'coolantRiseK', 30.0, ...
        'inletC', 280.0, 'fuelCoefficient', -2.5e-5, 'coolantCoefficient', -2.0e-4, ...
        'rodWorth', 0.05, 'rodCriticalPosition', 0.9, 'rodSpeed', 1.0, 'scramSpeed', 50.0, 'faultRodSpeed', 0.5, ...
        'fluxTrip', 1.09, 'fuelTripC', 700.0, 'fluxAlarm', 1.04, 'fuelAlarmC', 650.0, 'resetFlux', 0.05, ...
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
    x = [1.0; (s.beta ./ (s.generationTime * s.lambda)).'];
    state = struct('settings', settings, 'A', A, 'x', x, 'n', 1.0, 'decay', s.decayFraction, ...
        'fuelC', fuelC, 'coolantC', coolantC, 'fuelRefC', fuelC, 'coolantRefC', coolantC, ...
        'rodPos', 100.0 * s.rodCriticalPosition, 'rodTarget', 100.0 * s.rodCriticalPosition, 'rodFault', 0.0, ...
        'rho', 0.0, 'powerW', s.nominalPowerW, 'decayHeat', sum(s.decayFraction), ...
        'trip', '', 'scrammed', logical(0), 'blockedBy', '', 'activeFaults', '', 'activeAlarms', '', 'time', 0.0);
    tags = { ...
        pwr_tag('Core.NeutronPower', 'double', 'fraction', 'state.n', 'Neutron power, 1 is nominal'), ...
        pwr_tag('Core.ThermalPower', 'double', 'MW', 'state.powerMw', 'Thermal power, fission plus decay heat'), ...
        pwr_tag('Core.DecayHeat', 'double', 'fraction', 'state.decayHeat', 'Decay heat, fraction of nominal power'), ...
        pwr_tag('Core.Reactivity', 'double', 'pcm', 'state.rhoPcm', 'Reactivity, 1 pcm = 1e-5'), ...
        pwr_tag('Core.FuelTemperature', 'double', 'degC', 'state.fuelC', 'Lumped fuel temperature'), ...
        pwr_tag('Core.CoolantTemperature', 'double', 'degC', 'state.coolantC', 'Lumped coolant temperature (hot leg)'), ...
        pwr_tag('Rods.Position', 'double', 'percent', 'state.rodPos', 'Control rods, percent withdrawn'), ...
        pwr_tag('Rods.Target', 'double', 'percent', 'state.rodTarget', 'Position the rod drive moves to'), ...
        pwr_tag('Machine.Scrammed', 'logical', '', 'state.scrammed', 'Rods are dropping or in'), ...
        pwr_tag('Machine.ActiveTrip', 'char', '', 'state.trip', 'Latched trip'), ...
        pwr_tag('Machine.ResetBlockedBy', 'char', '', 'state.blockedBy', 'Why the last reset was refused'), ...
        pwr_tag('Faults.Active', 'char', '', 'state.activeFaults', 'Injected faults'), ...
        pwr_tag('Alarms.Active', 'char', '', 'state.activeAlarms', 'Alarms that are active') ...
    };
    position = {struct('name', 'position', 'dataType', 'double', 'min', 0.0, 'max', 100.0, ...
        'description', 'Rod position, percent withdrawn', 'unit', 'percent')};
    commands = { ...
        pwr_command('SetRodTarget', 'Move the control rods to a position at the normal speed', position, @pwr_set_rod_target), ...
        pwr_command('Scram', 'Drop all rods: manual trip', {}, @pwr_scram), ...
        pwr_command('ResetScram', 'Clear the trip when its cause is gone; rods stay where they are', {}, @pwr_reset), ...
        pwr_command('FaultRodWithdrawal', 'The rod drive withdraws the rods on its own', {pwr_severity()}, @pwr_fault_withdrawal), ...
        pwr_command('ClearFaults', 'Remove every injected fault (a latched trip stays)', {}, @pwr_clear_faults) ...
    };
    alarms = { ...
        pwr_alarm('Trip.HighFlux', 900.0, 'Reactor tripped on high neutron power'), ...
        pwr_alarm('Trip.HighFuelTemperature', 900.0, 'Reactor tripped on high fuel temperature'), ...
        pwr_alarm('Trip.ManualScram', 700.0, 'Reactor scrammed by the operator'), ...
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
    % control rods: the drop is fast, a fault withdraws them, otherwise they follow the target slowly
    if state.scrammed
        state.rodPos = max(0.0, state.rodPos - s.scramSpeed * h);
    elseif state.rodFault > 0.0
        state.rodPos = min(100.0, state.rodPos + state.rodFault * s.faultRodSpeed * h);
    else
        gap = state.rodTarget - state.rodPos;
        move = min(abs(gap), s.rodSpeed * h);
        if gap < 0.0, move = -move; end
        state.rodPos = state.rodPos + move;
    end
    state.rho = s.rodWorth * (state.rodPos / 100.0 - s.rodCriticalPosition) ...
        + s.fuelCoefficient * (state.fuelC - state.fuelRefC) ...
        + s.coolantCoefficient * (state.coolantC - state.coolantRefC);
    % kinetics: exact for a reactivity that is constant in the step
    state.A(1, 1) = (state.rho - sum(s.beta)) / s.generationTime;
    state.x = expm(state.A * h) * state.x;
    state.n = state.x(1);
    % decay heat and heat transfer
    state.decay = state.decay + h * s.decayRate .* (s.decayFraction * state.n - state.decay);
    power = s.nominalPowerW * (state.n * (1.0 - sum(s.decayFraction)) + sum(state.decay));
    conductance = s.nominalPowerW / s.fuelToCoolantK;
    flow = s.nominalPowerW / s.coolantRiseK;
    state.fuelC = state.fuelC + h * (power - conductance * (state.fuelC - state.coolantC)) / s.fuelCapacity;
    state.coolantC = state.coolantC + h * (conductance * (state.fuelC - state.coolantC) ...
        - flow * (state.coolantC - s.inletC)) / s.coolantCapacity;
    state.powerW = power;
    state = pwr_derive(state);
end

function state = pwr_derive(state)
    state.powerMw = state.powerW / 1.0e6;
    state.rhoPcm = state.rho * 1.0e5;
    state.decayHeat = sum(state.decay);
end

function cause = pwr_trip_cause(state)
    cause = '';
    if state.n > state.settings.fluxTrip
        cause = 'HighFlux';
    elseif state.fuelC > state.settings.fuelTripC
        cause = 'HighFuelTemperature';
    end
end

function state = pwr_protect(state)
    s = state.settings;
    if isempty(state.trip)
        cause = pwr_trip_cause(state);
        if ~isempty(cause)
            state.trip = cause;
            state.scrammed = logical(1);
            state.rodTarget = 0.0;
        end
    end
    text = '';
    if ~isempty(state.trip), text = ['Trip.' state.trip ' ']; end
    if state.n > s.fluxAlarm, text = [text 'NeutronPowerHigh ']; end
    if state.fuelC > s.fuelAlarmC, text = [text 'FuelTemperatureHigh ']; end
    state.activeAlarms = strtrim(text);
end

function state = pwr_set_rod_target(state, arguments)
    state.rodTarget = arguments.position;
end

function state = pwr_scram(state, arguments)
    if isempty(state.trip), state.trip = 'ManualScram'; end
    state.scrammed = logical(1);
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
    state = pwr_update_faults(state);
end

function state = pwr_update_faults(state)
    text = '';
    if state.rodFault > 0.0, text = [text 'RodWithdrawal ']; end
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
