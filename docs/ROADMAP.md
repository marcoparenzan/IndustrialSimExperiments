# Sim roadmap

Current behavior is in [README](../README.md), [usage](../USAGE.md), [architecture](../ARCHITECTURE.md) and the [21-lesson course](opcua-course/README.md). Known limitations are in [OPENPOINTS](OPENPOINTS.md).

## Completed

- Scripted Conveyor, Reactor and Water, local HMIs and safe-by-default command dispatch.
- Shared OPC UA provider library; independent simulator None and course SignAndEncrypt server configurations. Single-server combined hosting was deliberately dropped.
- In-process gateway, configuration/browse/live-tag pages, external state and guarded Course Run controls.
- C# device implementations and legacy course physics removed after script assertions, golden traces and compatibility gates. The final models-containing commit remains in local `sim-csharp-oracle`; generation from that oracle is archived.
- Script-only benchmark/check-golden tooling and frozen test-only course oracle. No production rollback engine or `ConveyorCs` alias.

## Agreed direction (2026-12-17)

Courses, robustness and reuse, in this order. Nothing below is implemented.

1. **Script limits** (robustness). Read from the MatSharp sources: the interpreter has no process, network or file
   writing builtins; a script can read environment variables (`getenv`), change the process folder (`cd`) and load other
   `.m` files (`run`, `addpath`). Add to MatSharp an option that turns these off and confines the search path to `ops/`,
   plus a time budget for each call. Needs a new MatSharp package version. Memory limits are a separate question.
2. **Scenario editor** (courses). The scripts have seven anomaly flags (under and over voltage, frequency drift, phase
   loss, load jam, bearing wear, ground fault) that no host code sets. Add timed fault events: a scenario file, a command
   to switch a flag, a page to edit and replay, recorded so a lesson gives the same result twice.
3. **VFD ObjectType** in OPC UA (courses, lesson 19), then the recipe editor, event panel and reconnect of
   `UaCourse.Web` in the studio, so that application can be retired.
4. **Sign-in** for the studio and MQTT (robustness), before any use beyond the local computer.
5. **OntlyIndustrial** (reuse). Its `behavior.py` is a small kinematic model of a conveyor with motors and packages.
   Study feeding it from Sim over MQTT instead: it needs a mapping of package and motor ids, and Sim has no trucks.

## Next design work — not implemented

1. **Interpreter sandbox:** restricted file/network access, cancellation/resource budgets and isolation. Current scripts execute with process privileges; loopback guards are not a sandbox or authentication.
2. **Other languages:** adapters for Python or C# script only after the same descriptor, determinism, validation and resource-policy contracts are tested. `.m`/MatSharp is the active engine; no Python runtime or `.csx` execution is shipped.
3. **Typed VFD / S9d:** a stable descriptor-driven ObjectType and NodeSet2 metadata. Lesson 19 is a design exercise, not an existing VfdType. Requires a separate planner decision.
4. Scenario/schedule API exposing existing anomaly branches end to end. The script flags and tests exist; a generic scenario editor/API does not.
5. Authentication, authorization, secure telemetry and network deployment. Current anonymous simulator commands are local-demo-only and OFF by default.
6. Preservation of live state across reload. Current reload resets the selected machine to t=0.

## Model refinements

- Smooth the low-frequency start-up motor transient; calibrate DC-link discharge and protection constants against measured data.
- Reverse rotation, deceleration stall prevention, fan-failure/thermal scenarios and THD indicators.
- Supply protection/transformer impedance and differential/Buchholz modeling; not implied by current supply anomaly flags.
- Vector/direct-torque control require an appropriate flux/torque model; Modbus/S7 remain extension ideas.

## Retained course hosts and UI gaps

`UaCourse.Web` remains because Studio does not yet replace its full structured-recipe editing, persistent live event panel and automatic OPC UA reconnect/subscription recovery. Captured Run output is not feature parity with that UI. Retire it only after explicit coverage/review. `UaCourse.DynamicClient` remains an independent datatype-decoding compatibility diagnostic without the server assembly.

## Verification and release

S10b updates the documentation; S10c still must run the complete final gate, benchmark, documented command corpus, endpoint/loopback proof, UI evidence and repository/process hygiene before CP6. No package publication or global installation is implied. Warnings and machine-dependent benchmark results must remain visible in the report.

