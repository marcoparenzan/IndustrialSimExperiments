# Forge operation scripts

Each machine lives under `ops/machines/<name>` and reusable physical components live under `ops/components/<name>`. MatSharp function names are prefixed with the component or machine name because all loaded files share one engine-wide function namespace.

## Component contract

A component factory returns one scalar struct containing:

- `settings`: named model parameters with the same defaults as the corresponding C# settings class;
- `state`: named mutable physical state;
- `inputs` and `outputs`: named wiring points;
- `phases`: an ordered cell of `{ name, handler }` descriptors;
- `tags`: descriptors containing `path`, `dataType`, `unit`, `min`, `max`, `access`, `source`, and `description`;
- `commands`: descriptors containing `name`, `description`, typed/ranged `inputs`, typed `outputs`, and `handler`.

Phase handlers are pure with respect to files, the environment, clocks, and random input. They receive the component value and return its next value. Model constants belong in `settings`; state is never stored in positional numeric vectors.

## Machine contract

The machine factory returns the same descriptive fields plus `step` and, when it has writable tags, `writeTag`. The machine owns component instances and the shared simulation state. The conveyor calls these phases in physical dependency order:

1. spawn packages;
2. step the supply;
3. run VFD control and V/f output;
4. calculate package load and step the motor with the semi-implicit update;
5. feed motor current and shaft power back into VFD protection/DC-link regeneration;
6. move packages.

`state.sim` owns `time`, `running`, and `activeTrip`. The first trip is latched for the whole machine. All tag writes and commands are validated in C# and queued by `ScriptedMachine`; their handlers execute only at the beginning of a simulation tick.

Tag sources are dotted paths rooted at `state`. A machine prefixes component paths explicitly, for example `Segments.Segment0.Vfd.OutputFrequency`. Cell indices in a source use MATLAB's one-based form, such as `state.segments{1}.vfd.outputs.outputFrequencyHz`.

The scripts execute with the privileges of the hosting process. The sandbox and remote-editing policy are tracked separately in the Forge roadmap.

## Verification assets

`ops/tests/golden` contains small traces recorded from the C# conveyor oracle. The golden tests load only the scripted machine, so the traces continue to guard the physics after the C# device libraries are retired. `ForgeScriptingTools` can regenerate traces, print per-tag parity differences, and benchmark the final readable scripts; regeneration is an explicit maintenance action, not part of a normal test run.

## Machine-dependent performance gate

Build the tool in Release and run the benchmark in three fresh processes at the default runtime settings (5 segments, 0.01 s step, 1500 ticks):

```powershell
dotnet build src/ForgeScriptingTools/ForgeScriptingTools.csproj -c Release --no-restore
$tool = 'D:\Dev\BuildArtifacts\IndustrialSimExperiments\build\bin\ForgeScriptingTools\release\ForgeScriptingTools.dll'
1..3 | ForEach-Object { dotnet $tool benchmark (Resolve-Path ops) 5 }
```

The gate is mean <= 2 ms/tick and p95 <= 4 ms/tick in every run. Record mean, p95, maximum, load time, allocated bytes per tick and collection counts. This is deliberately documented rather than a CI test because the result is machine dependent; rerun it when the runtime host is introduced and when multiple machines share one process.
