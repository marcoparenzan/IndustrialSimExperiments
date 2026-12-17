# Extending Sim

Keep physical equations in scripts and orchestration, validation and protocol encoding in C#. See [architecture](ARCHITECTURE.md), [ops contract](ops/README.md) and [usage](USAGE.md).

## Add or change a physical component

1. Add a prefixed component factory under `ops/components/<name>/`. Return named settings/state/inputs/outputs and the required phase/tag/command descriptors. All loaded files share a function namespace, so avoid unprefixed helpers.
2. Make state transitions deterministic from supplied inputs and dt. Keep constants in named settings; do not hide them in positional vectors. File/network/clock access is not part of a physical phase's contract.
3. Compose the component in a machine script and explicitly order feed-forward and feedback phases. Conveyor performs drive control, motor integration and drive DC-link/current feedback in separate ordered passes.
4. Declare tag types, units, ranges, access, sources and descriptions. Declare command argument/output metadata. Writes and calls must pass validation and be committed on the simulation thread, not in network callbacks.
5. Add script-only numerical and transition assertions. Keep the existing three Conveyor goldens and their tolerances; do not overwrite them to make a failing change pass. Historical C# models are in local `sim-csharp-oracle`, not active production projects.

Passive entities such as packages can use named script data without a separate scheduler. Their owning machine decides load and motion; a C# physical-device project is not required.

## Add a machine and HMI

Create `ops/machines/<name>/machine.m` with the expected factory name and descriptors/step function. Reuse components without adding another physics engine. MachineRegistry discovers script machines; configuration binding belongs in the script-host layer when options need CLI exposure.

Add `hmi/<screen>.json` and a matching SVG with label/command positions. Every label should reference a published tag; every hotspot should reference a real no-argument command. Use the shared Synoptic and source abstraction. Check HTTP content, screenshots, command behavior and missing-data states.

Reload restarts from t=0. Test invalid parameter rejection, trip/reset behavior and pending-command cancellation; state-preserving reload is not implemented.

## Add a protocol adapter or model provider

Use the existing `IProtocolAdapter` and dispatcher interfaces in `IndustrialSimLib`; start/publish/stop through the host. Keep lifecycle cleanup and timeout/error mapping testable. A protocol callback must not directly mutate interpreter state.

For OPC UA use `IOpcUaModelProvider` in `OpcUaServerLib`: explicit namespace URI and readable SDK node construction. Namespace indices are runtime allocations. Preserve stable identifiers, argument/rank/access metadata and reference uniqueness. Simulator and course server instances keep independent security policies; a shared library is not permission to advertise None on the secure course endpoint.

For gateway inputs implement `ISourceClient` in the gateway core's protocol layer and extend the shared GatewayService resolver. The sampler/buffer/publisher must remain independent of Blazor. Add connect/browse/read/cancel/dispose tests and a real protocol-to-MQTT delivery check.

## Regression and performance gates

Run the full solution tests, course verify (13 labs / 38 assertions), immutable golden check and a fresh-process benchmark before accepting a model change. Expanded script cases guard terminals/multi-step/analog, relays/AFM, anomalies and ResetFault; thermal/braking/regeneration tests must remain covered too.

The frozen course oracle is test-only. Deliberately break a representative equation or shared-latch path and confirm the regression test detects it, then restore and rerun. Record baseline and comparison artifacts outside the checkout.

## Not implemented extension ideas

Process isolation and memory budgets, other interpreter languages, authenticated remote administration, typed descriptor-driven VfdType, Modbus/S7 and keep-state reload all require separate design/tests. Machine scripts are restricted by the interpreter (no environment, current folder, file loading or `exit`; 2 s for each call), but not isolated: they run in this process and memory is not limited; loopback guards do not make untrusted code safe.

