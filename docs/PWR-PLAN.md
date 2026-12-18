# Plan: a generation III pressurised water reactor as a sample

Status: plan written 2026-12-18. **Stages 1 (core), 2 (plant) and 3 (passive safety) are committed.** The lesson is written
in [pwr-lesson.md](pwr-lesson.md) (2026-12-18, not yet committed). Index documents are updated.

## Purpose

A sample machine for the courses: the equations of a nuclear plant written as MatSharp scripts that a student can read and
change, with trips, alarms, repeatable scenarios and a synoptic, on the machinery that already exists in Sim
(`ops/machines/<name>/machine.m`, components, alarms, scenarios, OPC UA, MQTT).

A generation III design is chosen for its **passive safety**: after a trip the core is cooled by gravity and natural
circulation, without pumps or AC power. That makes loss of power a good exercise instead of a disaster.

## What it is not

A qualitative teaching model with generic, public, textbook-level numbers. It is **not** a validated plant model, it is
not based on data of a real plant, and it must not be used for any safety, licensing or operational decision. The HMI,
the README of the machine and the lesson say so in plain words. Name: `pwr` (the existing `reactor` machine is the
chemical reactor of the OPC UA course).

## Physics, in stages

All equations stay in scripts; C# only does orchestration, protocols and validation (see [EXTENDING.md](../EXTENDING.md)).

**Stage 1: core**

- Point kinetics with six delayed neutron groups, written as `dx/dt = A x`, `x = [n; C1..C6]`. With the reactivity constant
  in a step, `x(t+dt) = expm(A dt) x` is exact, so the stiff system needs no small steps.
- Reactivity = control rods + fuel temperature feedback + moderator temperature feedback (both negative).
- Decay heat: three groups, power fractions that sum to about 6.6 % at equilibrium.
- Two-node thermal model (fuel, coolant) with a coolant flow.
- Scram: rods in at once; the only way to switch it off again is an explicit reset after the conditions clear.

**Stage 2: plant (components `primary`, `steamgen`, `turbine`)**

Pressuriser (pressure and level), steam generator, turbine and generator as a lumped model, feedwater. Protection system
with trips: high neutron flux, high pressure, low pressuriser level, high coolant temperature, low feedwater.

**Stage 3: passive safety (component `passive`)**

Passive residual heat removal (a heat exchanger in a water tank, driven by natural circulation, opened by the trip or by
loss of power) and a core make-up tank. Station blackout: no AC power, pumps stop, trip, passive cooling takes over.

**Left out on purpose** (listed as open points of the machine): xenon and boron in the first version, spatial effects,
containment, two-phase flow details. They can become later lessons.

## What the prototype showed

A script of about fifty lines, `D:\Dev\BuildArtifacts\tmp\pwr\kinetics.m`, outside the repository, ran stage 1 on the
MatSharp tool (`0.1.1-net11-preview.5`, the version installed on this machine; Sim uses the interpreter preview.11, so
the costs are to be measured again inside Sim):

| Check | Result |
| --- | --- |
| Cost of one step with `expm` of a 7 x 7 matrix, rebuilt every step | about 0.05 ms (39 000 steps in 1.9 s) |
| Steady state at full power | no drift: power 1.00000 and temperatures constant |
| Scram at 300 s with about -8 % rods | neutron power 0.06 one second later, 0.0001 after five minutes |
| Total power at 1 s / 30 s / 30 min / 65 min after the scram | 12 % / 7 % / 2.0 % / 1.2 % of nominal |
| Eigenvalues at zero reactivity | one at 0 and the others negative, slowest -0.0124 and fastest -325 per second |

The time limit of 2 s per call is far away. Not checked yet: convergence of the thermal part against the step size
(0.1 s used), and how the vector of delayed neutron groups travels over OPC UA.

Two mistakes of mine in the first runs are worth a note for the lesson: a coolant capacity off by a factor of 4000, and an
initial state that was not an equilibrium. Both gave a "reactor" that drifted or exploded, which the tests below catch.

## Stage 1: what was built

- `ops/machines/pwr/machine.m`: everything of stage 1 in one file with the prefix `pwr_`, like the `solar` machine. A
  separate `ops/components/core` would be loaded by every machine; it can be split out when stage 2 needs to share it.
- `ops/machines/pwr/hmi/pwr.json` and `pwr.svg`: a first panel (labels, three buttons). **Not opened in a browser yet**:
  the positions of the labels on the drawing are a guess.
- `ops/scenarios/pwr/`: `scram-decay-heat`, `rod-withdrawal`, `power-step` (the field `machine` is `PWR1`).
- `src/IndustrialSim.Tests/IndustrialSim.Tests/PwrMachineTests.cs`: 10 tests. Steady state and energy balance; scram and
  decay heat (5 to 10 % of nominal at 30 s, 1.0 to 1.6 % at one hour); negative feedback limits a power rise; step size 0.1
  s against 0.01 s within 0.2 %; the high-flux trip, with the reset refused until the fault is cleared; reset refused
  while neutron power is high; rod range check; the three scenarios play without errors.
- Cost: about 0.08 ms per tick of 0.01 s with the MatSharp tool. **Measured inside Sim** (2026-12-18, Release, fresh process, 1500
  ticks of 0.01 s after a warm-up, three runs): mean 0.43 to 0.61 ms, p95 1.1 to 1.4 ms, longest tick 3.7 to 4.7 ms, about
  145 kB allocated per tick (the matrix exponential and the copies of the state). The gate of the conveyor (mean 2 ms, p95
  4 ms) is met. For comparison: reactor 0.012 ms, solar 0.21 ms, coldroom 0.24 ms. `scripts benchmark` only knows the
  conveyor, so a small program outside the repository did the measuring, with the same method.
- Rods: 90 % withdrawn is critical at full power, worth 5000 pcm over the whole travel, 1 %/s normally, 50 %/s on a scram.
- A **refused reset is not an error**: commands run inside the step, and an error there stops the machine. The tag
  `Machine.ResetBlockedBy` says why (`RodFaultActive`, `HighFlux`, `NeutronPowerNotLow`).

## Stage 2: what was built

Same file, `ops/machines/pwr/machine.m`, with the equations of the plant in the header. All numbers are generic.

- **Primary loop:** hot leg, cold leg and the steam generator duty `Qsg = UA (Tavg - Tsat)`; the cold leg is now computed,
  no longer fixed at 280 degC. Coolant flow is a state (`Primary.FlowFraction`, 1 for now) so that stage 3 can lower it.
- **Pressuriser:** a lumped surge model. Pressure follows the average temperature (0.08 MPa/K, time constant 15 s), level
  follows it too (1.2 %/K), and a relief valve caps the pressure at 17.2 MPa (`ReliefOpen`). No coolant inventory yet.
- **Steam generator:** secondary pressure from the saturation temperature, level from feedwater minus steam, and a feedwater
  controller that holds 50 %. Below 20 % level the heat transfer falls (tube uncovery). A steam dump opens above 1.4 times
  the nominal steam pressure, so that a tripped plant stays hot (about 297 degC).
- **Turbine:** the valve follows the load demand at 1 %/s; electric power is 33 % of the steam heat (1122 MW at 100 %).
- **Rods:** manual by default (stage 1 behaviour). `AutoRods` holds the average temperature to a program of 285 degC plus
  10 K at full valve; `SetRodTarget` or a scram returns them to manual.
- **Trips added:** high pressure (16.6 MPa), low pressure (13.2), low pressuriser level (17 %), low steam generator level
  (30 %), high hot leg temperature (335 degC), turbine tripped while above 50 % power. Reset is refused while the cause
  persists.
- **Commands added:** `SetLoad`, `AutoRods`, `ManualRods`, `FaultFeedwaterLoss`, `FaultTurbineTrip` (`ClearFaults` clears them).
- **Scenarios added:** `load-follow`, `turbine-trip`, `feedwater-loss`.
- **Panel:** primary loop, pressuriser, steam generator, turbine, generator and condenser, 24 values and five buttons. Opened
  in the studio and checked by eye with the rods on automatic; the other scenarios were not watched in the panel.
- **Tests:** 19 in `PwrMachineTests.cs` (nominal steady state; the power follows the load on automatic and comes back; on
  manual the temperatures rise; turbine trip; feedwater loss with the reset waiting for the level; range checks; six
  scenarios play).
- **Not modelled and worth saying in the lesson:** no loss of coolant, no coolant inventory, no boron or xenon, a relief
  valve that only caps the pressure, and no containment. After a loss of feedwater the plant has no way to remove decay heat
  once the steam generator is empty: that is the case for the passive cooling of stage 3.

## Stage 3: what was built

- **Offsite power:** `FaultOffsitePowerLoss` (and `ClearFaults` to bring it back). Without it the coolant pumps coast down
  (time constant 20 s) to natural circulation, `0.15 (P/Pnom)^(1/3)`; feedwater and the turbine stop; the reactor trips on
  low flow (87 %) within a few seconds.
- **Passive cooling:** opens at the trip when offsite power is lost, at a trip on low steam generator level, or by hand
  (`ActivatePassiveCooling`, which also scrams). A heat exchanger from the hot leg (1.2 MW/K) into a tank of 1900 t of water
  at 40 degC. The tank warms; at 100 degC it boils and loses water (about 1 % an hour at 35 MW), and the heat exchanger
  loses capacity below 10 % inventory.
- **Boron:** a core makeup tank ramps in -3000 pcm over 60 s when the passive cooling opens. It is needed: cooling the core
  adds positive reactivity (the temperature coefficients are negative), and without it the core would return to critical.
- **Service:** `ResetPassiveCooling` refills the tank, removes the boron and puts the loop back at hot standby (295 degC,
  15.5 MPa). The heat-up with the pumps is **not modelled**; this is a shortcut and is refused while the reactor is not shut
  down or offsite power is lost. `ResetScram` is blocked (`PassiveCoolingActive`) until then.
- **Scenario:** `station-blackout` (power lost for four hours).
- **Tests (now 25):** the blackout over four hours: trip on low flow, flow in the natural circulation band, no recriticality
  (neutron power below 1e-3 after 5 minutes, reactivity below -1000 pcm throughout, fuel never above 450 degC), tank boiling
  with 70 to 97 % left, boron at -3000 pcm; the service and reset sequence; passive cooling after a feedwater loss; manual
  actuation; refusals.
- **Panel:** the tank is drawn on the loop, with offsite power, passive cooling, heat, tank temperature and water, boron, and
  buttons for the manual actuation and the service. Opened in the studio with the passive cooling started by hand; the
  blackout scenario was not watched in the panel.
- **Known artifact:** at very low flow the hot leg can read below the cold leg, because the passive heat exchanger takes the
  heat at the hot leg node and the model does not resolve the two legs under natural circulation.
- **Not modelled:** loss of coolant, containment, tank cooling by the containment, and long-term water make-up.

## Tags, commands, alarms (as planned; stages 1 to 3 are listed above)

- Tags of stage 1 (the machine is `PWR1`): `Core.NeutronPower`, `Core.ThermalPower` (MW), `Core.DecayHeat`, `Core.Reactivity`
  (pcm), `Core.FuelTemperature`, `Core.CoolantTemperature`, `Rods.Position`, `Rods.Target`, `Machine.Scrammed`,
  `Machine.ActiveTrip`, `Machine.ResetBlockedBy`, `Faults.Active`, `Alarms.Active`. Planned for later: `PassiveCooling`,
  `Pressure`, `PressuriserLevel`, `SteamPressure`, `ElectricPower`, `OffsitePower`.
- Commands: `SetRodTarget(position)`, `Scram`, `ResetScram`, `FaultRodWithdrawal(severity)`, `ClearFaults`, and later
  `LoseOffsitePower`, `RestoreOffsitePower`.
- Alarms through the existing alarm book: high flux, high fuel temperature, scram, loss of offsite power, passive cooling
  active. Limits are named settings, not constants in the equations.

## Scenarios (repeatable, like the conveyor and the cold room)

1. Normal start-up to full power and back.
2. Rod withdrawal at power: the feedback limits it, the high-flux trip catches it.
3. Loss of feedwater: trip on low level or high temperature.
4. Station blackout: trip, pumps stop, passive cooling holds the temperatures.
5. Scram and decay heat for one hour: the curve of the lesson.

## Tests

No golden traces from a real plant exist, so the tests are physical properties:

- the steady state holds (no drift beyond a stated tolerance);
- energy balance of the thermal part;
- the scram drops neutron power within seconds and the decay heat at one hour is between 1.0 % and 1.6 %;
- the same result at step 0.1 s and at 0.01 s within a stated tolerance;
- feedback signs: raising the temperature lowers the reactivity;
- the trips fire at their limits, and a reset is refused while the condition still holds;
- the three conveyor goldens and their tolerances are not touched.

Then the usual gates of [EXTENDING.md](../EXTENDING.md): full solution tests, `course verify`, check-golden, and the
benchmark.

## Order of work

1. Stage 1 as `ops/components/core` plus a minimal machine `pwr`, with the tests above and the synoptic of the core.
2. Stage 2, with the trips and the alarms.
3. Stage 3 and the station blackout scenario.
4. Scenarios, the HMI and a course lesson ("The equations of a reactor in twenty lines").

Each stage is committed on its own, with the documents (README, ARCHITECTURE, ROADMAP, OPENPOINTS) updated in the same
change.

## Open questions

- How a vector tag (the delayed neutron groups) is shown over OPC UA and in the studio; the existing `Profile` tag of the
  chemical reactor is a `double[]`, which suggests it works.
- The lesson is a document of its own, [pwr-lesson.md](pwr-lesson.md), not lesson 22 of the OPC UA course: the studio's
  course catalogue and `CourseTests` expect exactly 21 numbered lessons. Making it lesson 22 needs a change in `SimApp`.
- Whether a second file of generic parameters (a plant "datasheet" in JSON) is better than named settings in the script.
