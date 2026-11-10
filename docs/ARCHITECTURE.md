# Architecture

The repository holds three things that work together: a **simulator** (`ForgeSimApp` with its device and machine libraries), a **data gateway** (`ForgeDataGateway*`) and an **OPC UA course** (`src/OpcUaCourse`). Details of each are in the [README](../README.md), [CONVEYOR.md](../CONVEYOR.md), [FORGE-DATA-GATEWAY.md](../FORGE-DATA-GATEWAY.md) and [docs/opcua-course/ARCHITECTURE.md](opcua-course/ARCHITECTURE.md). This page is the map between them.

## Solution map

`src/ForgeIndustrial.slnx` groups the projects in folders:

| Folder | Projects |
|---|---|
| `/Core` | `IndustrialSimLib`: bindables, simulation state, events, `IMachineModule`, `IProtocolAdapter` |
| `/Devices` | `ThreePhaseSupplySimLib`, `VfdSimLib`, `InductionMotorLib`, `PackageSimLib` |
| `/Machines` | `ForgeScriptingLib`: scripted machines from `ops/` (default); `ConveyorSimLib`: temporary C# oracle |
| `/Protocols` | `OpcUaServerLib`, `MqttServerLib`, `ConsoleDashboardLib` |
| `/Applications` | `ForgeSimApp` |
| `/ForgeDataGateway/...` | `ForgeDataGatewayCore`, `ForgeDataGatewayApp`, `ForgeDataGatewayCli` |
| `/OpcUaCourse` | `UaCourse` (server and console labs), `UaCourse.Web` (Blazor), `UaCourse.DynamicClient` |
| `/Tests` | `IndustrialSim.Tests`, `ForgeDataGatewayTests` |

## Data flow

```mermaid
flowchart LR
    subgraph Sim["ForgeSimApp"]
        M["Machine module<br/>Conveyor (MatSharp or C# oracle)<br/>supply, VFDs, motors"]
        M --> OPC["OPC UA server :4840"]
        M --> MQ["MQTT broker :1883"]
        M --> CON["Console dashboard"]
    end
    OPC --> GW["ForgeDataGateway<br/>OPC UA client, sampling, buffer"]
    GW -->|"Unified Namespace"| MQ2["MQTT broker"]
    OPC -->|"read-only, SecurityMode None"| WEB["Course web app :5080<br/>VFD dashboard"]
    OPC --> LAB["Course console<br/>client forgesim"]
    CS["Course server :4841<br/>Reactor1, water plant"] --> WEB
    CS --> CL["Course labs and verify"]
```

Two OPC UA servers exist on purpose: ForgeSim's is *generic* (every tag becomes a read-only variable under folders), the course's is a small *modelled* one (ObjectTypes, units, methods, events). Lesson 19 compares them.

## Rules that hold the pieces together

- **Oracle-first scripts.** Machine physics lives in readable MatSharp files under `ops/`. While the C# device libraries remain, parity tests compare the scripted conveyor with that oracle. Committed golden traces then protect the scripts independently and become the only physics oracle when the C# implementation is retired.
- **Protocol neutrality.** Machines expose `SimulationTag`s; adapters map tags to their wire format. No machine knows a protocol and no adapter knows a machine.
- **Build output** is outside the repository (`Directory.Build.props`), and so is everything the course generates (certificates, keys, NodeSet2).
- **Language.** Documents, comments, UI texts and commits are in English.

`SimulationHost` owns the selected machine, protocol adapters, tick loop and immutable per-tick tag snapshot. Commands and tag writes enter a queue and execute on the tick thread before the next physics step. A command-handler exception completes only that operation with an error; a machine step failure or a scripted machine fault faults the host. `StopAsync` pauses the current machine, so `StartAsync` resumes the same instance and simulation time. `ReloadAsync` disposes that instance, recreates it from the registry and starts from time zero.

## VFD model

Concepts, wiring, a model-coverage table and the planned gaps: [docs/vfd/VFD.md](vfd/VFD.md). Supply-side protection compared with what is simulated: [docs/vfd/SUPPLY-PROTECTION.md](vfd/SUPPLY-PROTECTION.md). Reference infographics (third-party, kept local): [docs/images/vfd/SOURCES.md](images/vfd/SOURCES.md).

## Tests

`dotnet test src/ForgeIndustrial.slnx` covers the core, devices, script contract, scripted/C# parity, scripted golden traces and the data gateway. The course has its own end-to-end check: `UaCourse verify` runs 13 labs against a real TCP server. Forge protocol integration tests are added separately as the command-capable adapters are built.
