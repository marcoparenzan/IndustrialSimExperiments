# One process: machine, OPC UA, gateway, MQTT and HMI

## Summary and goals

Trace a real signal from script state to OPC UA, through the gateway to a retained MQTT topic, and back to a local HMI. Keep endpoint security and command ownership explicit.

## Concepts

```text
ops component → simulation-thread snapshot → OPC UA generic provider (4840)
                                      ├→ local HMI
                                      └→ gateway sampler → bounded channel → MQTT retained UNS topic
```

The course provider uses its own secure server instance on 4841. Sharing the provider library does not merge security policies. Gateway pages and Course Run controls are loopback-only network clients.

## Guided Studio experiment

```powershell
dotnet run --project src/ForgeApp -- studio
```

Select Conveyor, enable OPC UA and MQTT (demo broker on 1883), Apply and Start. Open `/gateway`, create the local studio source, then Start the gateway. Inspect Tags: OutputFrequency about 30, quality Good, timestamps refreshing. `/hmi/vfd` reads the local snapshot, whereas the gateway samples OPC UA; it is not a direct script-to-MQTT shortcut.

Open `/course/21` and press **Run forgesim** after starting Conveyor. Stop from the HMI hotspot: the frequency ramps to zero, then Running relay turns OFF. Start again. The gateway observes the same state change on the next sampling interval.

## Headless equivalent

Use two terminals; the simulator is long-running and must be stopped afterward:

```powershell
dotnet run --project src/ForgeApp -- sim --machine Conveyor --protocols OpcUa --protocols Mqtt
dotnet run --project src/ForgeApp -- gateway --config ops/gateway/example-config.json --duration 5 --dashboard
```

The example configuration is a template. For your saved Studio source use the default external configuration or `--config` pointing at it; migration is documented in [unified usage](../../../USAGE.md). The dashboard is suppressed when output is redirected.

## Guided code

[GatewayService](../../../src/ForgeGatewayLib/Services/GatewayService.cs) owns lifecycle. [SamplingEngine](../../../src/ForgeDataGatewayCore/Sampling/SamplingEngine.cs) samples, buffers and exposes latest values. [MqttUnsPublisher](../../../src/ForgeDataGatewayCore/Mqtt/MqttUnsPublisher.cs) publishes retained JSON with value, quality and timestamp. Model command callbacks still go through the dispatcher, not through gateway telemetry.

## Expected results and diagnostics

A MQTT observer receives a topic under `Forge/Site1/Area1/<source>/<tag>`. The integration tests prove actual VFD delivery. Broker unavailable is logged; it is not a successful publish. Bad OPC UA quality is not a valid physical zero. Repeated source creation must not duplicate tags. Save preserves an explicitly stopped gateway.

## Exercise and solution

Can gateway sampling latency explain an HMI/UNS discrepancy? **Solution:** yes—local snapshot and periodic OPC UA sampling have different observation times. Compare timestamps and quality before suspecting physics. A coherent simulation snapshot does not imply simultaneous publication across protocols. Keep commands disabled by default and never treat retained telemetry as authorization.
