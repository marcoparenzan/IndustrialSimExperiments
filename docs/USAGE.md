# Usage

## 1. Installation

Requirements:

- **.NET 11 SDK** (developed with `11.0.100-rc.3`). Every project targets `net11.0` only.
- **A NuGet source with `MatSharp.Interpreter 0.1.1-net11-preview.11`.** The package is not on nuget.org: it comes from `https://nuget.marcoparenzan.com/v3/index.json`, already configured in [NuGet.config](../NuGet.config). Without it, `SimScriptingLib` does not restore.
- Windows (the commands below were run on Windows 11; nothing in the code is Windows-only, but nothing else was tried).
- Optional: the Tailwind standalone CLI used by the shared Sim theme. The single expected location is `ops/tools/tailwindcss.exe`; the reusable target is `Directory.Build.targets`. Without it the build succeeds with a warning and does not generate CSS; supply the executable before running the UI.

Build and test:

```powershell
dotnet restore src/IndustrialSim.slnx
dotnet build src/IndustrialSim.slnx
dotnet test src/IndustrialSim.slnx
```

**Where the output goes.** [Directory.Build.props](../Directory.Build.props) sets `ArtifactsPath` to `D:\Dev\BuildArtifacts\IndustrialSimExperiments\build`, so nothing is built inside the repository. Executables are in `build\bin\<Project>\debug\` (for example `build\bin\SimApp\debug\sim.exe`). Override with `-p:ArtifactsPath=<folder>`.

## 2. Ports

| Port | Who | What |
|---|---|---|
| 4840 | sim run | OPC UA server `opc.tcp://localhost:4840/Sim` (SecurityMode None) |
| 1883 | sim run | Embedded MQTT broker, topics `Sim/<machine>/...` |
| 4841 | OPC UA course server | `opc.tcp://localhost:4841/UaCourse` (SignAndEncrypt) |
| 5080 | OPC UA course web app | Blazor Server, started with `--urls http://localhost:5080` |
| 5090 | SimApp | Studio, including /gateway |

The course server deliberately uses 4841 so that it can run next to sim run.

## 3. Running things

### The simulator

```powershell
dotnet run --project src/SimApp -- run                                        # all protocols, live console dashboard
dotnet run --project src/SimApp -- run --protocols OpcUa --protocols Mqtt  # no console dashboard
dotnet run --project src/SimApp -- run --machine Conveyor --duration 10    # default scripted conveyor, 10 s

dotnet run --project src/SimApp -- run --protocols OpcUa --protocols Mqtt --Commands:Enabled=true
dotnet run --project src/SimApp -- run --help
```

Machine and protocol options, configuration and the exposed tags are in the [README](../README.md) and in [CONVEYOR.md](../CONVEYOR.md).

Remote commands are **off by default**. `--Commands:Enabled=true` enables writable OPC UA tags/methods and MQTT `_cmd` topics for local demonstrations only. In this mode both servers bind to IPv4 loopback. OPC UA still uses SecurityMode None and the embedded MQTT broker has no authentication or topic authorization: any local MQTT client can publish command messages or publish on ordinary tag topics. Do not expose command mode to a LAN or the internet. MQTT command payloads are limited to 4,096 bytes.

The runtime treats **Stop** as pause: a later **Start** resumes the same machine instance and simulation time. **Reload** is intentionally different: it stops, recreates the selected machine from its scripts and starts again from time zero.

### Scenarios and faults

A scenario is a JSON file with commands at fixed simulation times, so a lesson gives the same result twice. The
shipped ones are in `ops/scenarios/conveyor/`:

| Name | What happens |
|---|---|
| `voltage-sag` | a sag the drives ride through, then a dip that trips them (`UnderVoltage`) and a reset |
| `ground-fault` | a trip; a reset with the fault still there trips again |
| `phase-loss` | the current rises and the drive trips |
| `load-jam` | the motor stalls and recovers; **no trip**, the drive has no stall protection |
| `bearing-wear` | current rises in five steps while the speed falls slightly; no trip |
| `hard-stop` | stop from full speed: the DC link rises, no trip |
| `shift` | ten minutes with faults drawn from a seed |

```powershell
dotnet run --project src/SimApp -- run -p OpcUa --scenario ground-fault
```

`--scenario` takes a shipped name or a file path. In the studio use the **Scenarios** page: it restarts the machine at
t=0, shows each event as it is applied and has buttons to inject a fault by hand. The files can be edited in **Files**.

```json
{ "name": "Jam", "events": [ { "at": 15, "command": "FaultLoadJam", "arguments": { "segment": 0, "severity": 1 } } ] }
```

Any command of the machine can be an event. The fault commands take `severity` from 0 (removes it) to 1, and the
segment faults also take `segment`: `FaultUnderVoltage`, `FaultOverVoltage`, `FaultFrequencyDrift`,
`FaultGroundFault`, `FaultPhaseLoss`, `FaultLoadJam`, `FaultBearingWear`; `ClearFaults` removes them all. A latched trip
stays until `ResetFault`. With commands enabled the same commands are OPC UA methods and MQTT commands; the tag
`Faults.Active` lists what is injected.

`random` draws faults from a seed: see `shift.json` (`seed`, `durationSeconds`, `meanSecondsBetween`, `faultSeconds`,
`faults`).

### Alarms

The simulator's OPC UA server has Alarms and Conditions for the conveyor, under `Conveyor/Alarms`. Subscribe to events on
the `Server` object to receive them; call `Acknowledge` with the event id to acknowledge one. Acknowledging changes the
alarm only, so it works with commands off too. The tag `Alarms.Active` lists the active ones (also over MQTT).

| Alarm | When | Severity |
|---|---|---|
| `Trip.<name>` | a drive tripped | 900 |
| `MotorStalled.Segment<n>` | speed below 20% of synchronous for 1 s at constant frequency | 700 |
| `SupplyVoltageLow`, `SupplyVoltageHigh` | supply outside 90-110% | 500 |
| `SupplyFrequencyLow` | below 49 Hz | 300 |
| `MotorCurrentHigh.Segment<n>` | above 2.5 A for 2 s at constant frequency (fits the default load) | 300 |

The **Alarms** page of the studio lists the open ones (active, or cleared and not yet acknowledged), acknowledges them
and shows the last entries of a journal. It works with OPC UA off, and an acknowledgement made there or by an OPC UA
client is seen by both. The journal is kept in memory, 200 entries, and starts again with the machine.

There is no `Confirm`, shelving or stored alarm history (no `HistoryRead`).

### Standstill

A drive holds its stopped motor for `standstillHoldSeconds` (0.5 s), then switches the output off.

### Cold store and photovoltaic plant

Two machines that follow scenarios A and D of the MathemaSharp time series, with the same column names. One
simulation second is one minute of plant time (`settings.timeScale`). Weather, door openings and noise depend only on
the plant time, so every run gives the same data. They are teaching models, not validated physics.

| Machine | Faults | Alarms | Scenarios |
| --- | --- | --- | --- |
| Coldroom (cold store at +2 °C) | door left open, compressor wear, refrigerant leak | overload trip, temperature high, suction pressure low, door open long, vibration high | `door-left-open`, `compressor-wear`, `refrigerant-leak` |
| Solar (1 MWp, 600 kW inverter) | inverter, string loss, soiling | inverter trip, underperformance, module temperature high | `eight-weeks`, `string-loss` |

Select the machine in Machines, then follow the link to its screen under HMI. The plant starts at midnight: the solar
plant produces nothing for the first six minutes or so.

To get data without waiting, export it as CSV (from the repository root):

```powershell
dotnet run --project src/SimApp -c Release -- scripts export ops coldroom D:\Dev\BuildArtifacts\tmp\coldroom.csv --hours 1344
dotnet run --project src/SimApp -c Release -- scripts export ops solar D:\Dev\BuildArtifacts\tmp\solar.csv --hours 1344 --every 3600 --scenario eight-weeks
```

`--hours` is plant time (default 24), `--every` the seconds of plant time between rows (default 60). The path of the
ops folder and of the file are resolved as for the other `scripts` commands. A scenario's `at` is in simulation
seconds, that is plant minutes. The cold store data have no gaps or sensor errors, and `energia_kwh` is a cumulative
counter, not the hourly consumption of the MathemaSharp `energia_oraria.csv`.

A machine chooses what is exported with its `record` field: a list of `column`, `tag` and `decimals`.

### Generation III PWR (teaching model)

Select **Pwr** in Machines, Apply and Start, then open its screen under HMI. A teaching model with generic numbers: core
kinetics, decay heat, primary loop, steam generator, turbine, trips and passive cooling. It is not a validated plant
model. Design and limits: [PWR-PLAN](PWR-PLAN.md); lesson: [pwr-lesson](pwr-lesson.md).

| Command | Does |
| --- | --- |
| `SetRodTarget`, `AutoRods`, `ManualRods` | move the rods by hand, or let them hold the temperature program |
| `SetLoad` | ask the turbine for a load, percent of nominal |
| `Scram`, `ResetScram` | drop the rods; clear the trip when its cause is gone (`Machine.ResetBlockedBy` says why not) |
| `ActivatePassiveCooling`, `ResetPassiveCooling` | open the passive cooling by hand; service: refill the tank, remove the boron, back to hot standby |
| `FaultRodWithdrawal`, `FaultFeedwaterLoss`, `FaultTurbineTrip`, `FaultOffsitePowerLoss`, `ClearFaults` | inject and remove faults |

Scenarios: `scram-decay-heat`, `rod-withdrawal`, `power-step`, `load-follow`, `turbine-trip`, `feedwater-loss`,
`station-blackout`.

### The data gateway

```powershell
dotnet run --project src/SimApp -- studio                 # /gateway configuration UI
dotnet run --project src/SimApp -- gateway --help          # headless
```

Point it at sim run's OPC UA endpoint (above) to republish the tags to MQTT as a Unified Namespace. See [SIM-DATA-GATEWAY.md](../SIM-DATA-GATEWAY.md).

### The OPC UA course

Full instructions, in English: [docs/opcua-course/README.md](opcua-course/README.md) and [USAGE](opcua-course/USAGE.md). The short version:

```powershell
$env:UACOURSE_ARTIFACTS_ROOT = 'D:\Dev\BuildArtifacts\IndustrialSimExperiments\opcua-course'   # optional, see below
dotnet run --project src/SimApp -- course server
dotnet run --project src/OpcUaCourse/UaCourse.Web --no-launch-profile --urls http://localhost:5080
dotnet run --project src/SimApp -- course verify        # needs port 4841 free; runs 13 labs
```

Certificates (including private keys), the exported NodeSet2 and the ASP.NET keys go to `UACOURSE_ARTIFACTS_ROOT`, or to `%LOCALAPPDATA%\UaCourse` when it is not set; never into the repository. Every process of the course must see the same value.

### A VFD, live, in the browser

1. `dotnet run --project src/SimApp -- run --protocols OpcUa`
2. `dotnet run --project src/SimApp -- course server`
3. `dotnet run --project src/OpcUaCourse/UaCourse.Web --no-launch-profile --urls http://localhost:5080`
4. Open http://localhost:5080/dashboards/vfd

To read the same tags from a console client instead: `dotnet run --project src/SimApp -- course client sim`.

## 4. Where generated files go

| What | Where |
|---|---|
| Build output | `D:\Dev\BuildArtifacts\IndustrialSimExperiments\build` (`Directory.Build.props`) |
| Sim / Gateway OPC UA certificates (`pki`) | next to the executable, so under the build output |
| Course certificates, NodeSet2, ASP.NET keys | `UACOURSE_ARTIFACTS_ROOT` or `%LOCALAPPDATA%\UaCourse` |
| Logs, reports, screenshots of this work | `D:\Dev\BuildArtifacts\IndustrialSimExperiments` |
| VFD reference infographics (third-party, not committed) | `docs/images/vfd/*.png`, index in `docs/images/vfd/SOURCES.md` |

## 5. Troubleshooting

| Symptom | Check |
|---|---|
| `NU1103` for `MatSharp.Interpreter` | The feed `https://nuget.marcoparenzan.com/v3/index.json` in `NuGet.config` must be reachable and contain `0.1.1-net11-preview.11` |
| Port 4840 or 4841 already in use | Another sim run or course server is running |
| A remote-command endpoint refuses to start | Command mode accepts loopback endpoints only; use `localhost` or `127.0.0.1` |
| The console dashboard hangs | It needs an interactive terminal; disable it with `--protocols OpcUa --protocols Mqtt` |
| VFD dashboard shows "sim run unavailable" | Start sim run with `--protocols OpcUa` first |
| Course `BadCertificateUntrusted` | Processes started with different `UACOURSE_ARTIFACTS_ROOT` values |
| Gateway UI unstyled | The Tailwind executable is missing (see SIM-DATA-GATEWAY.md) |

Gateway migration and old-to-new commands: [unified usage](../USAGE.md). Default state: `%LOCALAPPDATA%\Sim\gateway-config.json`; copy old config as documented before first use.



ConveyorCs is removed. Historical oracle code is available from local tag `sim-csharp-oracle`; it is not an active simulation option.



## Product rename migration

The executable is now `sim` (formerly `forge`); headless simulation is `sim run`. There is no old executable alias. The previous `FORGE_OPS_ROOT`/`FORGESIM_` settings become `SIM_OPS_ROOT`/`SIM_`; update deployment environment values explicitly.

Gateway JSON keeps the filename gateway-config.json. New default: `%LOCALAPPDATA%\Sim\gateway-config.json`. Existing state remains readable via `--config` or `--Gateway:ConfigPath` pointing to its original location. Safe one-line migration, refusing overwrite:

```powershell
$old=Join-Path $env:LOCALAPPDATA 'Forge\gateway-config.json'; $new=Join-Path $env:LOCALAPPDATA 'Sim\gateway-config.json'; New-Item (Split-Path $new) -ItemType Directory -Force | Out-Null; if(Test-Path $new){throw 'Compare existing configuration first'}; Copy-Item $old $new
```

Simulator endpoint suffix changes `/ForgeSim` → `/Sim`; default MQTT root changes `ForgeSim` → `Sim`. OPC UA namespace URIs remain `urn:IndustrialSim:<machine>` and `urn:uacourse:plant`; the course endpoint/security remain unchanged. The old simulator client lab/source identifier is now `sim` (`sim course client sim`).
