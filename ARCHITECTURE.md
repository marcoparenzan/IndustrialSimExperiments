# Sim architecture

## Source layout

| Module | Responsibility |
|---|---|
| `SimApp` | Single product entry point, Blazor Server studio, Course UI, Files and Query |
| `SimulationLib` | Simulation CLI/settings, embedded defaults, runtime/factory/worker |
| `SimHostLib` | Machine registry, ordered dispatcher, lifecycle/snapshot, ConveyorOptions |
| `SimScriptingLib` | Interpreter abstraction, MatSharp wrapper, ScriptedMachine descriptor binding |
| `IndustrialSimLib` | Tags, command descriptors/validation and shared interfaces/helpers |
| `OpcUaServerLib` | Shared model-provider hosting and generic simulator address space |
| `UaCourse` | Explicit CourseCommands API, script plant coordinator, readable course SDK model/types/events |
| `SimScreensLib` | Shared Synoptic, local/OPC UA signal sources, screen catalog, Tailwind theme |
| `SimGatewayLib` / `SimDataGatewayCore` | Gateway pages/lifecycle and protocol-independent sampler/UNS publisher |
| `SimScriptingTools` | Script-only benchmark and golden check; callable through `sim scripts` |

## Physics and state ownership

`ops/components` holds supply, VFD, motor and package equations with named settings/state. `ops/machines` composes components and owns stepping. Only the simulation worker touches interpreter state. Validated writes/commands are queued and committed on the simulation thread, then an immutable snapshot is published. Reload stops the host and restarts from t=0; preservation of live state is out of scope.

CoursePlantCoordinator composes Reactor and Water on one 500 ms clock and queue. Start preconditions, both run latches, recipe/profile mutation and committed outputs are serialized. Local script Start remains idempotent, while the course transaction rejects repeated Start. Recipe encoding and SDK events remain C# protocol concerns; physical equations are scripts.

C# device libraries and the legacy PlantServer timer are removed. A **test-only frozen source fixture** contains the historical course Update oracle: three 800-tick scenarios compare every signal at 1e-10 and nine mutants are detected. Conveyor checks keep three historical CSV goldens with original abs1e-12/rel1e-6 tolerances. Converted script tests retain thermal, braking and regeneration checks.

## Scenarios

Faults are commands of the conveyor script, so scenarios, OPC UA, MQTT and the studio use one path, with the same range
checks. `SimHostLib.ScenarioPlayer` checks the whole file against the machine before the run and applies each event on
the simulation thread before the step in which it is due.

The conveyor script also declares its alarms and computes which are active (`Alarms.Active`), from trips and measured
values only. The host keeps active and acknowledged state in an `AlarmBook`, read by the studio and by
`OpcUaProtocolAdapter`, which shows it as OPC UA alarm conditions and writes client acknowledgements back to it.

A machine can also declare `record` (column, tag, decimals). `DataExport` in SimHostLib runs such a machine as fast as
it goes, with an optional scenario, and writes CSV; `sim scripts export` calls it.

The `pwr` machine (a generation III reactor: point kinetics, decay heat, primary loop, steam generator, turbine, trips and
passive cooling) is one script, `ops/machines/pwr/machine.m`, with its equations in the header. A command that raises an
error stops the machine, so a refused action (a reset while the cause persists) sets the tag `Machine.ResetBlockedBy`
instead. Its design, limits and tests are in [PWR-PLAN](docs/PWR-PLAN.md).

## Protocol hosting and security

IOpcUaModelProvider identifies namespaces by URI, not by numeric index. Generic and course servers share the library but use independent configurations: simulator None on localhost:4840, course Basic256Sha256 SignAndEncrypt on localhost:4841. Combined hosting is deliberately dropped; typed VfdType is deferred to S9d.

Generic commands are OFF by default. Enabling commands requires loopback OPC UA/MQTT endpoints. The studio defaults to loopback 5090. Files/reload require loopback request and listener addresses unless explicitly overridden. Gateway and Course Run controls are similarly local-only. Machine scripts are restricted by the interpreter (no environment, current folder, file loading or `exit`; 2 s for each call), but not isolated: they run in this process and memory is not limited. These guards are not authentication or production hardening.

Course Run invokes only whitelisted lab names through ArgumentList, captures output and enforces a 30-second client deadline; it does not execute arbitrary shell text or kill an external course server. UaCourse.Web remains because the studio does not yet replace its full structured-recipe editing, live event panel and connection-recovery behavior. DynamicClient remains independent of the server assembly.

## Operational boundaries and evidence

Source is under `src/`; scripts/configuration/tooling under `ops/`. Builds and test outputs are external. Tailwind runs before static asset discovery; compiled sim.css is untracked. Configuration migration preserves existing gateway JSON. Scripting tool benchmark measures 1500 ticks at dt0.01 with mean<=2ms/p95<=4ms; check-golden never generates or overwrites fixtures.

The local `sim-csharp-oracle` tag archives the last models-containing commit (SHA in OPENPOINTS). It is not pushed. Runtime parity rigs/generation are no longer product code; golden fixtures and frozen test oracle remain. Future engine adapters (`.py`, `.csx`), sandbox restrictions, keep-state reload and typed VFD are roadmap items, not implemented features.

