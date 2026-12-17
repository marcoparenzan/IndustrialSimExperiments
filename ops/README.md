# Sim operational scripts

`ops/components/<name>` holds reusable supply, VFD, motor and package models. `ops/machines/<name>/machine.m` composes them; `hmi/*.json` and `hmi/*.svg` describe local screens. The active physical equations and defaults live in these scripts, not in a second C# engine.

## Authoring contracts

A component factory returns named `settings`, `state`, `inputs`, `outputs`, `phases`, `tags` and `commands`. Prefix function names because loaded files share one interpreter namespace. Use named state/settings fields rather than positional numeric vectors. Model phase handlers should depend only on their supplied state/inputs; that convention is not enforced by a sandbox.

A machine factory also returns `step` and optionally `writeTag`. Tags declare path, datatype, unit, min/max, access, source and description. Sources are dotted paths rooted at state; cell indices are MATLAB one-based, for example `state.segments{1}.vfd.outputs.outputFrequencyHz`. Commands declare typed/ranged inputs, outputs and a handler. `ScriptedMachine` validates and queues changes; only its simulation-thread Step commits them.

Conveyor steps in dependency order: package spawning → supply → VFD control/V/f → package load and semi-implicit motor → VFD current/power feedback and DC-link protection → package motion. The first machine trip is latched. Reactor/Water retain the course's 500 ms clock; the course coordinator serializes shared-latch and recipe transactions.

## Reload and safety

Files permits existing UTF-8 `.m`, `.json`, `.svg`, `.md` files, up to 1 MiB. It rejects traversal and links, parses syntax without executing for validation, saves atomically and reloads from t=0. A syntactically valid script can still fault at runtime.

**Machine scripts are restricted by the interpreter (no environment, current folder, file loading or `exit`; 2 s for each call), but not isolated: they run in this process and memory is not limited.** Keep Studio on loopback. The remote-editing override is only for explicitly trusted environments. Authentication and process and memory isolation are future work, not protections already provided.

## Immutable verification assets

Keep `ops/tests/golden/default.csv`, `braked-stop.csv` and `unbraked-stop.csv`. They were recorded from the archived C# conveyor oracle. Checks load the scripts only, with original absolute 1e-12 / relative 1e-6 tolerances. Current tooling never regenerates or overwrites fixtures.

```powershell
dotnet run --project src/SimApp -- scripts check-golden ops
```

The historical C# code and old golden-generation command are recoverable from local tag `sim-csharp-oracle`; its exact SHA is recorded in [OPENPOINTS](../docs/OPENPOINTS.md). `ConveyorCs`, `--legacy`, and active C#-oracle generation/parity commands are removed. Expanded script assertions cover terminals, all multi-step selections, analog calibration, relays/AFM, four anomalies and ResetFault; converted tests preserve thermal, braking and regeneration behavior.

## Performance guard

Build Release first, then run fresh processes without concurrent build/test load:

```powershell
dotnet build src/IndustrialSim.slnx -c Release
dotnet run --no-build -c Release --project src/SimApp -- scripts benchmark ops 1
dotnet run --no-build -c Release --project src/SimApp -- scripts benchmark ops 5
```

The script-only tool measures 1500 ticks at dt 0.01. The machine-dependent gate is mean ≤ 2 ms/tick and p95 ≤ 4 ms/tick; also record maximum, load time, allocations and collections. Run three fresh 5-segment processes when validating a performance change. The independent `SimScriptingTools` command remains available as `benchmark` or `check-golden`, not generation.

## Operational files

- `gateway/example-config.json`: migration-safe example; real gateway state defaults to `%LOCALAPPDATA%\Sim\gateway-config.json`.
- `tools/tailwindcss.exe`: untracked standalone CSS tool. Builds generate ignored `src/SimScreensLib/wwwroot/sim.css` before asset discovery.
- `check-links.ps1`: local Markdown file-link check; external URLs and fragment anchors are not checked.

See [USAGE](../USAGE.md) for executable commands, deployment root resolution, ports and configuration overrides. Other interpreter languages and keep-state reload are roadmap items, not active capabilities.

