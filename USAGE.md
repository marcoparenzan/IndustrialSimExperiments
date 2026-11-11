# Forge studio and gateway

```powershell
dotnet run --project src/ForgeApp -- studio
# Explicit scripts and gateway state paths:
dotnet run --project src/ForgeApp -- studio --Ops:Root=D:\path\ops --Gateway:ConfigPath=D:\state\gateway.json
```

Studio defaults to loopback port 5090. `/hmi` redirects to the selected machine's first screen. Scripts are discovered above the working directory and executable; development builds also carry a fallback to the source checkout because build outputs are stored outside it. For deployment, provide `--Ops:Root` or put the complete `ops/` tree beside the executable.

## In-process gateway

Open `/gateway` for status and Start/Stop. **Create local studio source** uses the simulator's current OPC UA endpoint and adds ten VFD tags without duplicating existing ones. Start the Conveyor and its OPC UA protocol first. Configure an MQTT broker on the Namespace & MQTT page; the simulator's MQTT protocol can provide a demo broker.

| Page | Purpose |
|---|---|
| `/gateway` | Lifecycle and local source creation |
| `/gateway/sources` | Add/remove protocol endpoints and enable sampling |
| `/gateway/tags` | Enable/remove tags and inspect live value, quality and timestamp |
| `/gateway/browse` | Browse OPC UA and add a discovered node as a tag |
| `/gateway/settings` | UNS topic template, hierarchy and MQTT configuration |

Saving configuration preserves the gateway's explicitly stopped/running state. Gateway state defaults to `%LOCALAPPDATA%\Forge\gateway-config.json`, outside the checkout; override with `--Gateway:ConfigPath` (absolute path). `--Gateway:AutoStart=false` prevents startup sampling.

## Headless gateway

```powershell
dotnet run --project src/ForgeApp -- gateway --help
dotnet run --project src/ForgeApp -- gateway --config D:\state\gateway.json --mqtt-host localhost --mqtt-port 1883 --duration 10 --dashboard
```

The old CLI options remain: `-c`/`--config`, `--mqtt-host`, `--mqtt-port`, `-d`/`--duration`, `--dashboard`. Zero duration runs until Ctrl+C. Broker overrides are not persisted; dashboard rendering is suppressed for redirected/non-interactive output.

## Migration from the retired gateway hosts

| Old invocation/location | Unified replacement |
|---|---|
| `dotnet run --project src/ForgeDataGatewayCli -- <options>` | `dotnet run --project src/ForgeApp -- gateway <options>` (or `forge gateway <options>`) |
| `dotnet run --project src/ForgeDataGatewayApp` / old port 5080 | `forge studio`, then `http://localhost:5090/gateway` |
| old Sources/Tags/Browse/Namespace settings | `/gateway/sources`, `/gateway/tags`, `/gateway/browse`, `/gateway/settings` |

All CLI switches listed above retain their meanings. **Your old configuration is not deleted or overwritten.** The new default is exactly `%LOCALAPPDATA%\Forge\gateway-config.json` (on this workstation `C:\Users\marco\AppData\Local\Forge\gateway-config.json`), used by both studio and headless gateway. Before first use, copy your existing JSON from beside the old executable to that location, or continue using it with `--config <old-path>` (headless) / `--Gateway:ConfigPath=<old-path>` (studio).

One-line PowerShell migration, preserving the old file and refusing to overwrite an existing destination:

```powershell
$old='D:\path\to\old\gateway-config.json'; $new=Join-Path $env:LOCALAPPDATA 'Forge\gateway-config.json'; New-Item (Split-Path $new) -ItemType Directory -Force | Out-Null; if(Test-Path $new){throw 'Destination already exists; compare configs first'}; Copy-Item $old $new
```

The old app and CLI are retired after CP-G approval; the core engine and its tests remain. The detailed protocol reference is `FORGE-DATA-GATEWAY.md`.

Gateway pages are disabled outside loopback requests/listeners and show a privilege/network warning rather than rendering network-client controls. Keep Studio's default loopback binding; do not expose it to untrusted networks.

## Shared CSS build

Keep the Tailwind standalone executable at `ops/tools/tailwindcss.exe` (untracked). `Directory.Build.targets` generates ignored `src/ForgeScreensLib/wwwroot/forge.css` before static-asset discovery, with Release minification. Builds therefore do not modify tracked CSS. No committed fallback CSS exists; if the binary is missing, supply it before running the UI.

## Scripted Reactor and Water demos (S9a)

In Machines select Reactor or Water, Apply, then Start. Open `/hmi/reactor` or `/hmi/water`; use Start in the HMI command panel to set the course-style run latch. Water measurements evolve every 500 ms, while its totalizer advances only with the latch ON. Reactor heats toward its setpoint when ON and cools toward 20 °C when OFF. ApplyRecipe accepts a target from 20 to 90 °C.

Scripts/HMI definitions live under `ops/machines/reactor` and `ops/machines/water` and can be opened in Files. They reproduce course stepping, not a physically validated process plant. The standalone machines have independent run latches; S9b proposes a synchronized composite course plant and preservation of the course's structured recipe/events/wire contract. The script-backed course provider is implemented through S9b step 3 and awaits CP-S9b review; see [ARCHITECTURE.md](ARCHITECTURE.md). `forge course server` and `forge course verify` now use it by default. Add `--legacy` to use the retained original server. The course endpoint stays on localhost:4841 with SignAndEncrypt; generic simulator commands remain disabled by default on its separate server.
