# Open points

Things that are decided but not obvious, known defects, and things that were **not verified**. The course's own list is in [opcua-course/OPEN-POINTS.md](opcua-course/OPEN-POINTS.md).

## Decisions to confirm

| Topic | Current state | Question |
|---|---|---|
| Third-party infographics | Eight PNG files in `docs/images/vfd/` are git-ignored; `SOURCES.md` lists them. The repository is public. | Is local-only the right call, or should they be removed from the repository folder too? |
| `LICENSE.txt` | Copyright year set to "2026" (it was "2025-2026"). | Done. |
| `MatSharp.Interpreter` | Preview package `0.1.1-net11-preview.3` from the local feed; the scripted conveyor depends on it. | Publish a stable net11 package, or keep the local feed documented. |
| The original `D:\Dev\2026\IoTHub\OpcUaExperiments` folder | Untouched; its content now lives in `src/OpcUaCourse` and `docs/opcua-course`. | Move it to `BuildArtifacts\trash` (not done: only you decide). |
| `.ralfai/` folder in the repository root | Untracked; created by another tool, not by this work. | Add to `.gitignore` or delete. |
| Remote command security | Commands are off by default and, when enabled, bind OPC UA and MQTT to loopback. OPC UA is SecurityMode None; MQTT is unauthenticated and has no topic ACL, so any local client can publish commands or spoof tag topics. | Local demonstrations only until authentication, authorization and secure transports are designed. |

## Model behaviour

| Topic | State | Next step |
|---|---|---|
| Motor integration | Speed is integrated semi-implicitly (needed so that regeneration is not triggered by numerical overshoot). This changed the transient numbers of every simulation compared with the previous explicit step. | Re-baseline any stored expectations. |
| Start-up artifact | The rotor jumps to about 24 rpm in the first tick (field 3 rpm at the 0.1 Hz floor); the drive books a small regeneration (bus about 580 V at 0.5 s, decaying with a 0.1 s time constant). | Smoother start model. |
| `BusDischargeTimeConstant` | 0.1 s: with 5 s even a gentle stop tripped OverVoltage. It is a tuning value, not a measured one. | Calibrate against a datasheet if needed. |
| VFD control terminals | Implemented in both C# and the reusable VFD script and covered by expanded parity assertions. | Add a scripted machine configuration that exposes terminal control end to end. |
| Reverse, stall prevention, fan failure, THD | Not implemented. | See the roadmap. |
| Anomaly flags | Exist on every device but nothing sets them in the Conveyor. | Scenario API. |
| `Machine.Running` / `Machine.ActiveTrip` tags | The default scripted conveyor exposes both; the temporary C# oracle does not. | Keep the scripted tags when the C# oracle is retired. |

## Defects fixed on the way

- `OpcUaServerLib` listed every folder and variable twice in Browse (explicit `AddReference` plus `AddChild`). Fixed in `NodeExtension.AddFolder` and `OpcUaProtocolAdapter.CreateVariable`; checked by hand with the `client forgesim` lab (10 entries instead of 20). `NodeExtension.AddVar` and `AddArrayVar` keep the same pattern but are not used by the adapter; not changed.

## Build

The current solution build reports three warnings: `NU1510` (`Microsoft.Extensions.Logging.Abstractions` is redundant in `ForgeDataGatewayCore`) and `CS0618` twice (`ApplicationInstance.CheckApplicationInstanceCertificate` is obsolete in the two course executables).

## Not verified

- Interactive use of the course web app in a browser (clicking Start/Stop/Write/Load recipe) and the course's layout runner `check-layout.cjs` (needs the Playwright npm package; updated for three dashboards but never run). Pages were opened headlessly and inspected as screenshots; some captures failed intermittently.
- The VFD dashboard with the default scripted conveyor at mobile widths and the final layout in the *live* state (inspected offline, same positions).
- ForgeSim with `OpcUa` and `Mqtt` together while a client is connected; the Gateway UI; the console dashboard (needs an interactive terminal).
- An independent review of the English translation of the course (the translator and the reviewer were the same agent); Mermaid diagrams were not rendered.
- A first full run of the VFD dashboard showed 16 failed ForgeSim connections although ForgeSim seemed to be running; the next run connected immediately. Cause not proven.

## C# oracle archive (local tag)
Local tag `forge-csharp-oracle` initially points to `142593917338a1201da998fa21f5c64d07620b0c` before moves. It will be advanced locally to the last models-containing tranche before removal; never pushed. Restore oracle physics from that tag, not from the production script host.


ConveyorCs selection/factory alias removed in tranche2: use Conveyor and local forge-csharp-oracle for historical C# physics. Frozen test-only LegacyPlantNodeManager.cs.txt preserves original course equations; production never compiles that fixture. Full solution tests use -m:1 to avoid concurrent integration/certificate/CPU-heavy oracle interference.


Final local oracle tag: `forge-csharp-oracle` = `5b3b8c2bc62b1976653a9981de6c1312ef7fe4e0` (last models-containing commit before tranche3). Recover old golden generation from the tag's ancestry. Current tools benchmark/check only. No push.

