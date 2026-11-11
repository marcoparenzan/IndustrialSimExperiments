# Forge usage

Run from the checkout with the .NET11 SDK. `forge` below is the built executable; the development equivalent is `dotnet run --project src/ForgeApp --` followed by the same arguments.

## Build and check

```powershell
dotnet build src/ForgeIndustrial.slnx -c Release
dotnet test src/ForgeIndustrial.slnx -c Release --no-build -m:1
dotnet run --project src/ForgeApp -- --help
dotnet run --project src/ForgeApp -- scripts check-golden ops
dotnet run --no-build -c Release --project src/ForgeApp -- scripts benchmark ops 1
dotnet run --no-build -c Release --project src/ForgeApp -- scripts benchmark ops 5
```

Tests are serialized across projects with `-m:1` because integration hosts and CPU-heavy oracles otherwise interfere. No tests are skipped. Benchmark uses default runtime settings,1500ticks,dt0.01, mean<=2ms/p95<=4ms; run it in a fresh process without concurrent build/tests. Golden check preserves the three CSVs and abs1e-12/rel1e-6 tolerances. C# golden generation/parity mode is archived in local `forge-csharp-oracle`, not active tooling.

## Studio and ports

```powershell
dotnet run --project src/ForgeApp -- studio
```

| Port/path | Purpose |
|---|---|
| localhost:5090 | Studio: Machines,Files,Query,Gateway,Course |
| /hmi | Redirect to selected machine's first screen |
| /hmi/vfd,/hmi/reactor,/hmi/water | Local live synoptics |
| /course,/course/1 through /course/21 | Lessons and whitelisted Run buttons |
| localhost:4840/ForgeSim | Local-demo generic OPC UA,None |
| localhost:4841/UaCourse | Separate course server,SignAndEncrypt |
| localhost:1883 | Optional simulator MQTT demo broker |
| localhost:5080 | Retained UaCourse.Web reference host,not Studio |

Studio script lookup walks parents of working/executable directories and uses a development source fallback. Deploy with a complete `ops/` tree or specify `--Ops:Root=<absolute directory>`. Gateway config defaults to `%LOCALAPPDATA%\Forge\gateway-config.json`; override with absolute `--Gateway:ConfigPath`. Course server uses `FORGE_OPS_ROOT`, parent discovery and source fallback; see [course usage](docs/opcua-course/USAGE.md).

Files can edit existing `.m/.json/.svg/.md` ops files (UTF8,1MiB limit), parse syntax, atomically save and reload from t=0. Traversal/symlinks are rejected. **Scripts run with process privileges; no sandbox.** Default Kestrel binding is loopback. Non-loopback editing/reload is disabled unless `Ops:AllowRemoteEditing=true`; gateway/Course network controls remain guarded. Do not expose to untrusted users.

## Headless simulation

```powershell
dotnet run --project src/ForgeApp -- sim --machine Conveyor --protocols OpcUa --duration 5
```

Preserved switches: `-m/--machine`, repeated `-p/--protocols` (`OpcUa`,`Mqtt`,`Console`), `--step-seconds`, `-s/--speed-factor`, `-d/--duration`, `--opcua-endpoint`, `--mqtt-port`, `--mqtt-topic-root`, `--console-refresh-ms`, `--Commands:Enabled`/`--commands-enabled`. Duration is simulated seconds;0runs untilCtrl+C. Configuration defaults live in embedded `ForgeSimulationLib/simulation.defaults.json`; `FORGESIM_` environment overrides remain. `FORGESIM_Ops__Root` supplies a deployment script root. Commands defaultOFF; enabling requires loopback OPC UA/MQTT endpoints.

ConveyorCs is **removed**, not redirected to another physics model. Retrieve historical C# code from the local tag SHA in [OPENPOINTS](docs/OPENPOINTS.md).

## Course

```powershell
dotnet run --project src/ForgeApp -- course list
dotnet run --project src/ForgeApp -- course verify
```

Standalone course server/client lab commands are listed in [course usage](docs/opcua-course/USAGE.md). Verification owns its server,13labs/38assertions. Studio Run starts its owned server; stop an external course server first. `--legacy` is removed. UaCourse.Web remains for full structured-recipe editing,live events and connection recovery; DynamicClient remains an independent decoding gate.

## Gateway

```powershell
dotnet run --project src/ForgeApp -- gateway --help
dotnet run --project src/ForgeApp -- gateway --config ops/gateway/example-config.json --duration 5 --dashboard
```

Start the simulator's OPC UA/MQTT endpoints first for real publication. The example is a template; use your saved config for your source IDs. Switches `-c/--config`,`--mqtt-host`,`--mqtt-port`,`-d/--duration`,`--dashboard` remain. Overrides are not persisted; dashboard is suppressed with redirected output. Broker absence is a warning,not successful publication.

Existing gateway config can continue to be used via explicit path, or copied to the new default; never overwrite without comparing. One-line safe migration (replace `$old` with your existing path before executing):

```powershell
$old='your-existing-gateway-config.json'; $new=Join-Path $env:LOCALAPPDATA 'Forge\gateway-config.json'; New-Item (Split-Path $new) -ItemType Directory -Force | Out-Null; if(Test-Path $new){throw 'Compare existing config first'}; Copy-Item $old $new
```

## Command migration

| Historical host/command | Active replacement |
|---|---|
| ForgeSimApp options | forge sim options (shared library,old project removed) |
| UaCourse server/client/verify | forge course server/client/verify (explicit API) |
| ForgeDataGatewayApp/Cli | forge studio /gateway or forge gateway |
| ForgeScriptingTools benchmark | forge scripts benchmark root segments |
| ForgeScriptingTools parity/golden-generation | removed; historical tag only |
| Golden validation | forge scripts check-golden root |
| ConveyorCs or --legacy | removed; see local oracle tag |
| UaCourse.Web / DynamicClient | retained documented independent hosts |

Direct diagnostic tool invocation still works: `dotnet run --no-build -c Release --project src/ForgeScriptingTools -- benchmark ops 5` or `check-golden ops`. It is script-only and never generates fixtures.

