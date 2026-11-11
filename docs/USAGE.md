# Usage

## 1. Installation

Requirements:

- **.NET 11 SDK** (developed with `11.0.100-rc.3`). Every project targets `net11.0` only.
- **A NuGet source with `MatSharp.Interpreter 0.1.1-net11-preview.3`.** The package is not on nuget.org: it comes from the local feed configured in [NuGet.config](../NuGet.config) (`D:\Dev\NuGetLocalFeed`). Without it, `ForgeScriptingLib` does not restore.
- Windows (the commands below were run on Windows 11; nothing in the code is Windows-only, but nothing else was tried).
- Optional: the Tailwind standalone CLI used by the shared Forge theme. The single expected location is `ops/tools/tailwindcss.exe`; the reusable target is `Directory.Build.targets`. Without it the build succeeds with a warning and does not generate CSS; supply the executable before running the UI.

Build and test:

```powershell
dotnet restore src/ForgeIndustrial.slnx
dotnet build src/ForgeIndustrial.slnx
dotnet test src/ForgeIndustrial.slnx
```

**Where the output goes.** [Directory.Build.props](../Directory.Build.props) sets `ArtifactsPath` to `D:\Dev\BuildArtifacts\IndustrialSimExperiments\build`, so nothing is built inside the repository. Executables are in `build\bin\<Project>\debug\` (for example `build\bin\ForgeSimApp\debug\ForgeSimApp.exe`). Override with `-p:ArtifactsPath=<folder>`.

## 2. Ports

| Port | Who | What |
|---|---|---|
| 4840 | ForgeSimApp | OPC UA server `opc.tcp://localhost:4840/ForgeSim` (SecurityMode None) |
| 1883 | ForgeSimApp | Embedded MQTT broker, topics `ForgeSim/<machine>/...` |
| 4841 | OPC UA course server | `opc.tcp://localhost:4841/UaCourse` (SignAndEncrypt) |
| 5080 | OPC UA course web app | Blazor Server, started with `--urls http://localhost:5080` |
| 5090 | ForgeApp | Studio, including /gateway |

The course server deliberately uses 4841 so that it can run next to ForgeSimApp.

## 3. Running things

### The simulator

```powershell
dotnet run --project src/ForgeApp -- sim                                        # all protocols, live console dashboard
dotnet run --project src/ForgeApp -- sim --protocols OpcUa --protocols Mqtt  # no console dashboard
dotnet run --project src/ForgeApp -- sim --machine Conveyor --duration 10    # default scripted conveyor, 10 s
dotnet run --project src/ForgeApp -- sim --machine ConveyorCs --duration 10  # temporary C# oracle
dotnet run --project src/ForgeApp -- sim --protocols OpcUa --protocols Mqtt --Commands:Enabled=true
dotnet run --project src/ForgeApp -- sim --help
```

Machine and protocol options, configuration and the exposed tags are in the [README](../README.md) and in [CONVEYOR.md](../CONVEYOR.md).

Remote commands are **off by default**. `--Commands:Enabled=true` enables writable OPC UA tags/methods and MQTT `_cmd` topics for local demonstrations only. In this mode both servers bind to IPv4 loopback. OPC UA still uses SecurityMode None and the embedded MQTT broker has no authentication or topic authorization: any local MQTT client can publish command messages or publish on ordinary tag topics. Do not expose command mode to a LAN or the internet. MQTT command payloads are limited to 4,096 bytes.

The runtime treats **Stop** as pause: a later **Start** resumes the same machine instance and simulation time. **Reload** is intentionally different: it stops, recreates the selected machine from its scripts and starts again from time zero.

### The data gateway

```powershell
dotnet run --project src/ForgeApp -- studio                 # /gateway configuration UI
dotnet run --project src/ForgeApp -- gateway --help          # headless
```

Point it at ForgeSimApp's OPC UA endpoint (above) to republish the tags to MQTT as a Unified Namespace. See [FORGE-DATA-GATEWAY.md](../FORGE-DATA-GATEWAY.md).

### The OPC UA course

Full instructions, in English: [docs/opcua-course/README.md](opcua-course/README.md) and [USAGE](opcua-course/USAGE.md). The short version:

```powershell
$env:UACOURSE_ARTIFACTS_ROOT = 'D:\Dev\BuildArtifacts\IndustrialSimExperiments\opcua-course'   # optional, see below
dotnet run --project src/OpcUaCourse/UaCourse -- server
dotnet run --project src/OpcUaCourse/UaCourse.Web --no-launch-profile --urls http://localhost:5080
dotnet run --project src/OpcUaCourse/UaCourse -- verify        # needs port 4841 free; runs 13 labs
```

Certificates (including private keys), the exported NodeSet2 and the ASP.NET keys go to `UACOURSE_ARTIFACTS_ROOT`, or to `%LOCALAPPDATA%\UaCourse` when it is not set; never into the repository. Every process of the course must see the same value.

### A VFD, live, in the browser

1. `dotnet run --project src/ForgeApp -- sim --protocols OpcUa`
2. `dotnet run --project src/OpcUaCourse/UaCourse -- server`
3. `dotnet run --project src/OpcUaCourse/UaCourse.Web --no-launch-profile --urls http://localhost:5080`
4. Open http://localhost:5080/dashboards/vfd

To read the same tags from a console client instead: `dotnet run --project src/OpcUaCourse/UaCourse -- client forgesim`.

## 4. Where generated files go

| What | Where |
|---|---|
| Build output | `D:\Dev\BuildArtifacts\IndustrialSimExperiments\build` (`Directory.Build.props`) |
| ForgeSim / Gateway OPC UA certificates (`pki`) | next to the executable, so under the build output |
| Course certificates, NodeSet2, ASP.NET keys | `UACOURSE_ARTIFACTS_ROOT` or `%LOCALAPPDATA%\UaCourse` |
| Logs, reports, screenshots of this work | `D:\Dev\BuildArtifacts\IndustrialSimExperiments` |
| VFD reference infographics (third-party, not committed) | `docs/images/vfd/*.png`, index in `docs/images/vfd/SOURCES.md` |

## 5. Troubleshooting

| Symptom | Check |
|---|---|
| `NU1103` for `MatSharp.Interpreter` | The local feed in `NuGet.config` must contain `0.1.1-net11-preview.3` |
| Port 4840 or 4841 already in use | Another ForgeSimApp or course server is running |
| A remote-command endpoint refuses to start | Command mode accepts loopback endpoints only; use `localhost` or `127.0.0.1` |
| The console dashboard hangs | It needs an interactive terminal; disable it with `--protocols OpcUa --protocols Mqtt` |
| VFD dashboard shows "ForgeSimApp unavailable" | Start ForgeSimApp with `--protocols OpcUa` first |
| Course `BadCertificateUntrusted` | Processes started with different `UACOURSE_ARTIFACTS_ROOT` values |
| Gateway UI unstyled | The Tailwind executable is missing (see FORGE-DATA-GATEWAY.md) |

Gateway migration and old-to-new commands: [unified usage](../USAGE.md). Default state: `%LOCALAPPDATA%\Forge\gateway-config.json`; copy old config as documented before first use.


