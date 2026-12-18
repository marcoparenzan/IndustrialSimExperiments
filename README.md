# Sim — scripted industrial simulation and OPC UA course

Sim is a .NET 11 application that hosts industrial machine simulations, local HMIs, OPC UA, MQTT and an OPC UA → MQTT gateway. Physical equations and constants live in MatSharp files under `ops/`; the C# device implementations have been archived, not shipped as a second physics engine.

## Build and run

Requirements: .NET 11 SDK, the configured local NuGet feed containing `MatSharp.Interpreter 0.1.1-net11-preview.11`, and the untracked Tailwind executable at `ops/tools/tailwindcss.exe` for UI CSS generation. No npm is required.

```powershell
dotnet build src/IndustrialSim.slnx -c Release
dotnet test src/IndustrialSim.slnx -c Release --no-build -m:1
dotnet run --project src/SimApp -- studio
```

Open **http://localhost:5090**. Select Conveyor, Reactor, Water, Coldroom, Solar or Pwr in Machines, Apply and Start. Use `/hmi` for the first screen. The Course area `/course` foregrounds 21 lessons and guarded Run buttons; `/gateway` configures OPC UA sampling and MQTT publication. `/files` edits and validates existing ops scripts; `/query` browses the simulator through a real OPC UA client.

## One entry point, independent protocol policies

```powershell
dotnet run --project src/SimApp -- run --machine Conveyor --protocols OpcUa --duration 5
dotnet run --project src/SimApp -- course list
dotnet run --project src/SimApp -- course verify
dotnet run --project src/SimApp -- scripts check-golden ops
dotnet run --no-build -c Release --project src/SimApp -- scripts benchmark ops 5
```

- `studio`: loopback web UI on 5090; machine protocols start when selected.
- `sim`: headless simulation with the original CLI switches preserved in a shared host library.
- `course`: secure teaching server/client labs; verify remains **13 labs / 38 assertions**.
- `gateway`: headless OPC UA → MQTT collector using external JSON configuration.
- `scripts`: script-only performance benchmark and read-only golden check.

The simulator uses local-demo OPC UA on 4840; the course uses a separate **SignAndEncrypt** instance on 4841. Sharing model-provider code does not weaken endpoint policies. Anonymous simulator commands remain OFF by default.

## Scenarios

Repeatable faults and commands for lessons: `dotnet run --project src/SimApp -- run -p OpcUa --scenario ground-fault`,
or the **Scenarios** page of the studio. See [usage](docs/USAGE.md).

## Safety and artifacts

**Machine scripts are restricted, not isolated.** The interpreter refuses them the environment, the current folder, loading other files and `exit`, and stops a call that lasts more than 2 s. Memory is not limited and this is not process isolation: do not run scripts you do not trust. Files/reload and network-client controls are guarded for loopback; remote editing requires an explicit override and is unsafe for untrusted input. Do not expose the studio to untrusted networks.

Build outputs are external via `Directory.Build.props`. Gateway state defaults to `%LOCALAPPDATA%\Sim\gateway-config.json`; certificate/NodeSet artifacts use `UACOURSE_ARTIFACTS_ROOT` or `%LOCALAPPDATA%\UaCourse`. Generated CSS is ignored and rebuilt before static asset discovery.

The local tag `sim-csharp-oracle` preserves the last C#-models commit; `ConveyorCs`, `--legacy` and C# golden generation are removed from active commands. See [open points](docs/OPENPOINTS.md) for the SHA. UaCourse.Web and the independent DynamicClient remain for recipe/event/recovery teaching and compatibility checks.

## Documentation

- [USAGE.md](USAGE.md): current commands, options, ports and migration.
- [ARCHITECTURE.md](ARCHITECTURE.md): host, dispatcher, providers, scripts and security.
- [Ops authoring](ops/README.md): components, machines, HMIs and commands.
- [Course](docs/opcua-course/README.md): 21 lessons and runnable experiments.
- [Conveyor](CONVEYOR.md), [VFD](docs/vfd/VFD.md), [gateway](SIM-DATA-GATEWAY.md): domain references.
- [PWR sample](docs/PWR-PLAN.md) and its [lesson](docs/pwr-lesson.md): a generation III reactor as a script machine (teaching model).
- [Roadmap](docs/ROADMAP.md): sandbox, typed VFD, other languages and retained legacy-web gaps.


