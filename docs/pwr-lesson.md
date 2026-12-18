# The equations of a reactor in twenty lines

A lesson on process models written as MatSharp scripts. It is not one of the numbered OPC UA course lessons (those are
counted by the studio's course catalogue); it uses the same machinery: [Models as scripts](opcua-course/lessons/20-models-as-scripts.md)
is the lesson to read first.

> **This is a teaching model.** The numbers are generic and textbook level; no real plant is behind them. It is not a
> validated model and must never be used for a safety, licensing or operational decision. Say so whenever you show it.

## Summary and goals

Write the point kinetics of a reactor as a matrix equation, run it on its own, then watch the same equations inside a
plant with a turbine, a steam generator, trips, alarms and passive cooling. By the end you can:

- explain why the neutron power falls at once on a scram while the heat does not;
- read the sign of a feedback coefficient from the behaviour of the plant;
- explain why a generation III plant can ride out a loss of all AC power, and what it cannot do;
- change an equation in `machine.m`, reload, and see the effect on tags and alarms.

## Concepts

**Point kinetics.** The neutron population `n` (1 is nominal power) and six groups of delayed neutron precursors `C1..C6`
obey

```text
dn/dt  = ((rho - beta) / Lambda) n + sum(lambda_i C_i)
dCi/dt = (beta_i / Lambda) n - lambda_i C_i
```

`rho` is the reactivity (1 pcm = 1e-5), `beta` the delayed fraction (0.0065), `Lambda` the generation time (20 µs). Written
as `dx/dt = A x` with `x = [n; C1..C6]`, and with `rho` constant in a step, the solution is exact: `x(t+h) = expm(A h) x(t)`.
The system is stiff (rates from 0.01 to 325 per second); the matrix exponential does not care.

**Feedback.** Reactivity is the rods plus a term for the fuel temperature and one for the coolant temperature, both
negative: if the plant heats up, the power falls by itself.

**Decay heat.** After the fission stops, the fission products go on producing heat: about 6.6 % of nominal power at the
moment of the scram, falling slowly (three exponential groups here).

**Plant.** Core, hot and cold leg, a steam generator that takes `UA (Tavg - Tsat)`, a turbine on the steam, a pressuriser
whose pressure follows the average temperature, and trips. **Passive safety:** after a trip with no AC power, a tank of
water takes the heat through a heat exchanger by natural circulation, and borated water from a tank adds negative
reactivity, because cooling the core adds positive reactivity. The whole model is in
[machine.m](../ops/machines/pwr/machine.m); its design and limits are in [PWR-PLAN.md](PWR-PLAN.md).

## The kinetics on its own

Save this as `kinetics.m` outside the repository and run it with `matsharp run kinetics.m` (a script that needs nothing
but the interpreter):

```matlab
beta   = [0.000215 0.001424 0.001274 0.002568 0.000748 0.000273];   % delayed fractions
lambda = [0.0124 0.0305 0.111 0.301 1.14 3.01];                     % decay constants, 1/s
BETA = sum(beta);  L = 2e-5;                                        % total delayed fraction, generation time (s)

A = zeros(7, 7);                                                    % dx/dt = A x,  x = [n; C1..C6]
A(1, 2:7) = lambda;
A(2:7, 1) = (beta / L).';
A(2:7, 2:7) = -diag(lambda);

x = [1; (beta ./ (L * lambda)).'];                                  % equilibrium at full power
dt = 0.01;
for k = 1:1500
    rho = 0;                                                        % reactivity, 1 pcm = 1e-5
    if k * dt > 5, rho = -0.045; end                                % scram: rods in at t = 5 s
    A(1, 1) = (rho - BETA) / L;
    x = expm(A * dt) * x;                                           % exact for a constant rho
    if any(k == [400 500 501 600 1000 1500]), printf('t = %5.2f s   n = %.5f\n', k * dt, x(1)); end
end
```

Expected output: `n = 1.00000` up to 5 s, then `0.12584` ten milliseconds after the scram (the **prompt drop**: the
prompt neutrons vanish at once), `0.09830` one second later, `0.05830` at 10 s and `0.03936` at 15 s (the delayed
neutrons die away with the periods of the groups, the longest about 80 s).

## Guided commands

```powershell
dotnet run --project src/SimApp -- studio
```

1. In the studio open **Machines**, choose **Pwr**, press **Apply selection** and **Start**.
2. Open **HMI** and the screen of the generation III PWR. At full power you should read neutron power 1.0000, thermal
   power 3400 MW, hot leg 310 °C, cold leg 280 °C, pressure 15.50 MPa, steam generator level 50 %, electric power 1122 MW.
3. Press **Scram**. The rods drop in about two seconds, neutron power falls to a few percent within ten seconds, the thermal
   power stays above 5 % for the first minute (decay heat), and the alarm `Trip.ManualScram` appears. With the steam dump
   the plant stays hot, near 300 °C.
4. Press **Reset scram**: it is refused while the neutron power is not low (`Reset blocked by`). Wait, press it again.
5. Load following: press **Auto rods**, then send `SetLoad` with 60. The valve closes at 1 % a second, the rods follow the
   temperature program, and neutron power settles near 0.62 while electric power is about 710 MW. Send 100 to come back.
   With **Manual rods** the plant heats up instead, because nobody moves the rods.
6. Scenarios (the **Scenarios** page): `scram-decay-heat`, `rod-withdrawal`, `power-step`, `load-follow`, `turbine-trip`,
   `feedwater-loss`, `station-blackout`. Every file of `ops/scenarios/pwr` is a list of timed commands.

## Guided code and live edit

1. Read the header of [machine.m](../ops/machines/pwr/machine.m): the equations are written there in comments, and the
   functions that implement them follow with the same names.
2. In **Files**, open `machines/pwr/machine.m`. Find `'coolantCoefficient', -2.0e-4` and `'fuelCoefficient', -2.5e-5`
   (feedback in reactivity per kelvin). Do **not** change them yet. Run the scenario `power-step` and note that the power
   rises by a few percent and settles by itself.
3. Now change both signs, save and reload (the simulation restarts at t=0), and run `power-step` again.
4. Restore the original numbers and save again. Do not leave demonstration edits in version control.

## Expected results and diagnostics

With the original signs the one percent rod step raises neutron power by a few percent and it settles. With positive
coefficients the same step makes the power grow until the high-flux trip scrams the plant (about 7 s in the test of the
author). If reload reports a parse error, the original file is unchanged: read the line and fix it. A script that parses but
fails at runtime stops the machine; the studio shows the host error.

Station blackout (`station-blackout`): the pumps coast down, the reactor trips on low flow within a few seconds, the
passive heat exchanger takes about 300 MW at the start, the tank warms and after about an hour it boils and loses water
(about 81 % left after four hours), and the reactivity never rises above about -2900 pcm, so the core stays shut down.
`Reset scram` is refused until power is back and the tank has been serviced (`Service tank`).

## Exercise and solution

1. **Why does the neutron power of the script above fall to about 13 % within ten milliseconds of the scram, while the
   thermal power of the plant is still 5 to 10 % half a minute after a scram and about 1.2 % after an hour?** *Solution:* the prompt neutrons disappear at once (the term `-beta/Lambda`
   in `A(1,1)` becomes hugely negative); the delayed neutrons follow the precursor groups, which decay over seconds to
   minutes; and the decay heat of the fission products decays over hours. The thermal power is the sum of the three.
2. **Why does the model inject boron when the passive cooling opens?** *Solution:* the feedback coefficients are negative, so
   cooling the core by 150 K adds thousands of pcm of positive reactivity, more than the margin of the rods alone. Remove
   the boron (set `'boronRho'` to 0) and run `station-blackout` for six hours: the reactivity climbs through zero after
   about four hours and the core goes critical again (neutron power of a few percent in the check of the author). This is
   the reason borated water exists in a real plant.
3. **The tank holds only a tenth of the water (set `'tankMassKg'` to 1.9e5). What happens in a blackout?** *Solution:* the
   tank warms and starts to boil at the same time as before, because its heat capacity is a separate setting, but it loses
   water ten times faster: it is empty after about two hours, the heat exchanger loses its capacity below 10 % inventory,
   and the temperatures and the pressure rise again slowly (the boron keeps the core shut down). Passive safety buys time,
   not an unlimited supply.
4. **Which things does the model leave out?** *Solution:* loss of coolant, containment, xenon and boron in normal operation,
   spatial effects, two-phase flow, and the heat-up with the pumps (the service command shortcuts it). Name them when you
   present results.

Back to the plan and the status: [PWR-PLAN.md](PWR-PLAN.md).
