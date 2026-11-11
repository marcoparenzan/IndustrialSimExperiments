# Sim usage

Run from the checkout with the .NET11 SDK. `sim` below is the built executable; the development equivalent is `dotnet run --project src/SimApp --` followed by the same arguments.

## Build and check

```powershell
dotnet build src/IndustrialSim.slnx -c Release
dotnet test src/IndustrialSim.slnx -c Release --no-build -m:1
dotnet run --project src/SimApp -- --help
dotnet run --project src/SimApp -- scripts check-golden ops
dotnet run --no-build -c Release --project src/SimApp -- scripts benchmark ops 1
dotnet run --no-build -c Release --project src/SimApp -- scripts benchmark ops 5
```

Tests are serialized across projects with `-m:1` because integration hosts and CPU-heavy oracles otherwise interfere. No tests are skipped. Benchmark uses default runtime settings,1500ticks,dt0.01, mean<=2ms/p95<=4ms; run it in a fresh process without concurrent build/tests. Golden check preserves the three CSVs and abs1e-12/rel1e-6 tolerances. C# golden generation/parity mode is archived in local `sim-csharp-oracle`, not active tooling.

## Studio and ports

```powershell
dotnet run --project src/SimApp -- studio
```

| Port/path | Purpose |
|---|---|
| localhost:5090 | Studio: Machines,Files,Query,Gateway,Course |
| /hmi | Redirect to selected machine's first screen |
| /hmi/vfd,/hmi/reactor,/hmi/water | Local live synoptics |
| /course,/course/1 through /course/21 | Lessons and whitelisted Run buttons |
| localhost:4840/Sim | Local-demo generic OPC UA,None |
| localhost:4841/UaCourse | Separate course server,SignAndEncrypt |
| localhost:1883 | Optional simulator MQTT demo broker |
| localhost:5080 | Retained UaCourse.Web reference host,not Studio |

Studio script lookup walks parents of working/executable directories and uses a development source fallback. Deploy with a complete `ops/` tree or specify `--Ops:Root=<absolute directory>`. Gateway config defaults to `%LOCALAPPDATA%\Sim\gateway-config.json`; override with absolute `--Gateway:ConfigPath`. Course server uses `SIM_OPS_ROOT`, parent discovery and source fallback; see [course usage](docs/opcua-course/USAGE.md).

Files can edit existing `.m/.json/.svg/.md` ops files (UTF8,1MiB limit), parse syntax, atomically save and reload from t=0. Traversal/symlinks are rejected. **Scripts run with process privileges; no sandbox.** Default Kestrel binding is loopback. Non-loopback editing/reload is disabled unless `Ops:AllowRemoteEditing=true`; gateway/Course network controls remain guarded. Do not expose to untrusted users.

## Headless simulation

```powershell
dotnet run --project src/SimApp -- run --machine Conveyor --protocols OpcUa --duration 5
```

Preserved switches: `-m/--machine`, repeated `-p/--protocols` (`OpcUa`,`Mqtt`,`Console`), `--step-seconds`, `-s/--speed-factor`, `-d/--duration`, `--opcua-endpoint`, `--mqtt-port`, `--mqtt-topic-root`, `--console-refresh-ms`, `--Commands:Enabled`/`--commands-enabled`. Duration is simulated seconds;0runs untilCtrl+C. Configuration defaults live in embedded `SimulationLib/simulation.defaults.json`; `SIM_` environment overrides remain. `SIM_Ops__Root` supplies a deployment script root. Commands defaultOFF; enabling requires loopback OPC UA/MQTT endpoints.

ConveyorCs is **removed**, not redirected to another physics model. Retrieve historical C# code from the local tag SHA in [OPENPOINTS](docs/OPENPOINTS.md).

## Course

```powershell
dotnet run --project src/SimApp -- course list
dotnet run --project src/SimApp -- course verify
```

Standalone course server/client lab commands are listed in [course usage](docs/opcua-course/USAGE.md). Verification owns its server,13labs/38assertions. Studio Run starts its owned server; stop an external course server first. `--legacy` is removed. UaCourse.Web remains for full structured-recipe editing,live events and connection recovery; DynamicClient remains an independent decoding gate.

## Gateway

```powershell
dotnet run --project src/SimApp -- gateway --help
dotnet run --project src/SimApp -- gateway --config ops/gateway/example-config.json --duration 5 --dashboard
```

Start the simulator's OPC UA/MQTT endpoints first for real publication. The example is a template; use your saved config for your source IDs. Switches `-c/--config`,`--mqtt-host`,`--mqtt-port`,`-d/--duration`,`--dashboard` remain. Overrides are not persisted; dashboard is suppressed with redirected output. Broker absence is a warning,not successful publication.

Existing gateway config can continue to be used via explicit path, or copied to the new default; never overwrite without comparing. One-line safe migration (replace `$old` with your existing path before executing):

```powershell
$old='your-existing-gateway-config.json'; $new=Join-Path $env:LOCALAPPDATA 'Sim\gateway-config.json'; New-Item (Split-Path $new) -ItemType Directory -Force | Out-Null; if(Test-Path $new){throw 'Compare existing config first'}; Copy-Item $old $new
```

## Command migration

| Historical host/command | Active replacement |
|---|---|
| SimApp options | sim run options (shared library,old project removed) |
| UaCourse server/client/verify | sim course server/client/verify (explicit API) |
| SimDataGatewayApp/Cli | sim studio /gateway or sim gateway |
| SimScriptingTools benchmark | sim scripts benchmark root segments |
| SimScriptingTools parity/golden-generation | removed; historical tag only |
| Golden validation | sim scripts check-golden root |
| ConveyorCs or --legacy | removed; see local oracle tag |
| UaCourse.Web / DynamicClient | retained documented independent hosts |

Direct diagnostic tool invocation still works: `dotnet run --no-build -c Release --project src/SimScriptingTools -- benchmark ops 5` or `check-golden ops`. It is script-only and never generates fixtures.


