# The Conveyor machine

What `ForgeSimApp` simulates by default: a belt conveyor built from independently-driven segments, carrying packages, fed by a shared grid supply. This document is the deep dive — architecture, physics, configuration, and the tags it exposes. For the surrounding host/protocol architecture see [README.md](README.md); for how to add a *new* machine module see [EXTENDING.md](EXTENDING.md).

## The physical picture

```
Grid ─▶ ThreePhaseSupply ─┬─▶ Segment 0: Vfd ─▶ InductionMotor ─▶ pulley ─▶ belt
                          ├─▶ Segment 1: Vfd ─▶ InductionMotor ─▶ pulley ─▶ belt
                          ├─▶ Segment 2: Vfd ─▶ InductionMotor ─▶ pulley ─▶ belt
                          ├─▶ Segment 3: Vfd ─▶ InductionMotor ─▶ pulley ─▶ belt
                          └─▶ Segment 4: Vfd ─▶ InductionMotor ─▶ pulley ─▶ belt

Packages (0.5–20 kg) spawn at position 0 on a timer, ride the belt segment to segment,
and disappear once they roll off the far end.
```

One shared **three-phase supply** feeds `SegmentCount` (default 5) identical **segments**, each with its own **VFD** (variable-frequency drive) driving its own **induction motor**, geared down to a pulley that moves that stretch of belt. Every segment runs the same target frequency and mechanical ratios, so under no load the whole belt moves at one uniform speed — but each segment's motor reacts independently to whatever package load happens to be sitting on it at that instant, which is what makes per-segment current/temperature/speed worth watching individually rather than modeling the belt as one lump.

## Scripted implementation and temporary oracle

The default machine is `ScriptedMachine`, loaded from `ops/machines/conveyor/machine.m` plus the reusable component files under `ops/components`. `--machine Conveyor` selects it. The script declares named settings, state, inputs, outputs, phases, tags and commands; C# hosts and publishes that contract but does not wire the physics.

`--machine ConveyorCs` selects the older `ConveyorMachine` built from the C# device libraries. It remains only as a migration oracle. Parity tests step both implementations identically, while compact CSV traces under `ops/tests/golden` let the scripted machine verify its default and stop/regeneration branches without loading the C# model. Once all expanded branches have equivalent scripted-only coverage, the C# oracle can be retired.

Both selections use the same `Machines:Conveyor` configuration. The scripted machine also exposes `Machine.Running`, `Machine.ActiveTrip`, commands and a writable target-frequency tag, which are part of the new machine contract.

## What happens each tick (`Step(deltaTimeSeconds)`)

1. Advance simulation time; spawn a new package at position 0 if the spawn period has elapsed.
2. Step the shared `ThreePhaseSupply` (slews output voltage/frequency toward nominal).
3. For each segment, in order:
   1. Feed the segment's `Vfd` the supply's current output voltage/frequency; step the VFD's frequency/voltage ramp (`Vfd.Step`).
   2. Feed the VFD's output frequency/voltage to the segment's `InductionMotor` as its drive command.
   3. Compute this segment's package load torque (see below) from whatever packages currently sit between its start/end position, using *last* tick's belt speed for the acceleration term.
   4. Step the motor (`InductionMotor.Step`): new speed, torque, phase current.
   5. Feed the motor's phase current back to the VFD as feedback; step the VFD's thermal/trip logic (`Vfd.Step2`).
4. Move every package forward by its current segment's belt speed × dt; drop packages that reach the end of the belt.

This Vfd → Motor → Vfd-feedback ordering (steps i–v) is the concrete example `EXTENDING.md` points to for how a machine module should wire devices together.

## Device physics (as configured for the Conveyor)

Three-phase supply — `NominalVoltageLL` 400 V, `NominalFrequency` 50 Hz, slews toward target at 500 V/s and 10 Hz/s.

VFD (per segment; background and model coverage in [docs/vfd/VFD.md](docs/vfd/VFD.md)) — rated 400 V / 50 Hz, `Accel`/`Decel` 10 Hz/s, `VoltBoost` 7% at low speed (V/f + boost curve), heatsink thermal RC (`ThermalTimeConstant` 40 s, ambient 25 °C, trip above 85 °C), DC bus voltage sags from √2·V_LL at no load to 1.35·V_LL at full current (`BusFullLoadFactor`) and trips on under/over-voltage (0.55/1.20 × `VdcNom` = √2·rated V_LL), over-current (1.6× `MaxCurrent`=30 A), or ground fault/phase-loss anomalies.

Induction motor (per segment) — ~7.5 kW / 1440 rpm rated, 2 pole pairs, inertia 0.20 kg·m², nominal slip 3%, torque capped at 2.2× rated. Speed comes from net torque (electromagnetic − load) over inertia, integrated semi-implicitly so the stiff slip law stays stable at low drive frequency; phase current from torque and the V/f margin. When the rotor runs faster than the field (slip < 0, e.g. while the drive decelerates) the torque is negative and `ShaftPowerW` is negative: the motor regenerates into the VFD.

Package — a mass sampled once at spawn (`PackageMassKg`, clamped 0.5–20 kg by `PackageSimLib.Package`'s constructor) and a belt position that advances with whichever segment it's currently on.

## Package load model

Every tick, each segment sums the mass of packages currently within its `[StartMeters, EndMeters)` span and reflects their rolling resistance and inertia back to the motor as extra load torque:

```
F_resist   = mass · 9.81 · RollingCoefficient
F_inertial = mass · (beltSpeed − lastBeltSpeed) / dt        // uses last tick's belt speed
T_package  = (F_resist + F_inertial) · PulleyRadiusMeters / (GearRatio · MechanicalEfficiency)
ConstLoadTorque = BaseLoadTorque (3 Nm, fixed) + T_package
```

`BeltSpeed(rpm) = 2π · rpm/60 · PulleyRadiusMeters / GearRatio` converts motor shaft speed to linear belt speed and is used both for this torque calculation and to advance package positions.

## Configuration (`Machines:Conveyor`, bound to `ConveyorOptions`)

| Field | Default | Meaning |
|---|---|---|
| `SegmentCount` | 5 | Number of independently-driven belt segments |
| `LengthMeters` | 50 | Total belt length; divided evenly across segments |
| `TargetFrequencyHz` | 30 | VFD target frequency for every segment (belt run speed) |
| `PackageSpawnPeriodSeconds` | 1 | A new package spawns at position 0 this often |
| `PackageMassKg` | 5 | Mass of each spawned package (clamped 0.5–20 kg) |
| `PulleyRadiusMeters` | 0.15 | Drive pulley radius |
| `GearRatio` | 12 | Motor-shaft-to-pulley gear reduction |
| `MechanicalEfficiency` | 0.9 | Drivetrain efficiency used in the load-torque reflection |
| `RollingCoefficient` | 0.03 | Belt rolling-resistance coefficient |
| `VfdDecelHzPerSecond` | 10 | VFD deceleration ramp (Hz/s) |
| `VfdBrakingResistorOhms` | 0 | Braking resistor on the DC link; 0 = none fitted (no brake chopper) |

## Exposed tags (`SimulationTag` paths, protocol-neutral)

```
Supply.LineLineVoltage                          Supply.Frequency
Packages.Count                                   Packages.Positions (array)
Packages.Masses (array)
Machine.Running (bool)                           Machine.ActiveTrip (string)
Segments.Segment{i}.Vfd.TargetFrequency (writable)
Segments.Segment{i}.Vfd.OutputFrequency          Segments.Segment{i}.Vfd.OutputVoltage
Segments.Segment{i}.Vfd.BusVoltage               Segments.Segment{i}.Vfd.BusVoltageNominal
Segments.Segment{i}.Vfd.HeatsinkTemp           Segments.Segment{i}.Vfd.BrakeChopperActive (bool)
Segments.Segment{i}.Vfd.BrakingPowerW            Segments.Segment{i}.Vfd.FaultRelay (bool)
Segments.Segment{i}.Vfd.RunningRelay (bool)      Segments.Segment{i}.Vfd.AnalogOutFrequency (0-10 V)
Segments.Segment{i}.Motor.SpeedRpm               Segments.Segment{i}.Motor.PhaseCurrent
```

The scripted machine supports `Start`, `Stop`, `SetTargetFrequency(hertz)` and `ResetFault`. Each `Segments.Segment{i}.Vfd.TargetFrequency` tag is writable in the machine contract. Commands and writes are validated in C# and queued, then applied only at the beginning of a simulation tick. Regeneration during a fast stop charges the DC link; without a braking resistor the VFD trips on `OverVoltage`, while a fitted resistor switches the brake chopper on above 1.15 × `VdcNom` and off below 1.10 ×.

`i` ranges `0..SegmentCount-1`. The scripted machine exposes `Machine.Running` (bool) and `Machine.ActiveTrip` (string, empty when no trip is active). Every protocol adapter maps the same paths onto its own wire format with no Conveyor-specific code.

## Anomalies and trips

The component state contains the same anomaly inputs as the C# oracle (supply under/over-voltage and frequency drift, VFD phase loss and ground fault, motor load jam, bearing wear and sensor noise). The normal conveyor configuration leaves them false; expanded parity tests inject the supported branches directly into the component contract.

**Trip detection is live regardless**, because it runs off real physics, not the anomaly flags: the VFD checks bus voltage and motor current every tick. The first fault latches, sets `Machine.Running` false, and holds downstream outputs until the scripted `ResetFault` command clears the machine and component trip state. `Machine.ActiveTrip` makes the latched reason observable to protocol clients.

If you want to actually exercise a trip: with default settings the conveyor runs comfortably within limits indefinitely, so triggering one means editing `Machines:Conveyor` config toward the edges (e.g. a `PackageMassKg` heavy enough to push a segment's current past 1.6× `MaxCurrent`=30 A) rather than flipping a switch at runtime.

## Running it

```bash
dotnet run --project src/ForgeApp -- run                               # scripted Conveyor (default)
dotnet run --project src/ForgeApp -- run --machine ConveyorCs       # temporary C# oracle
```

See [README.md](README.md#running-forgesimapp) for the full set of `--protocols`/`--speed-factor`/etc. options, and [FORGE-DATA-GATEWAY.md](FORGE-DATA-GATEWAY.md) for polling these tags over OPC UA and republishing them to MQTT.


