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

The old `ForgeDataGatewayApp` and `ForgeDataGatewayCli` remain available until CP-G review authorizes their retirement. The old web app now uses the shared gateway service. The existing detailed gateway reference remains in `FORGE-DATA-GATEWAY.md`.
