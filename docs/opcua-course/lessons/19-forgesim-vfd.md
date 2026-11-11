# Conveyor: a real scripted drive through OPC UA

## Summary and goals

Browse the **Conveyor** machine, read drive signals, observe a subscription and distinguish a generic descriptor model from a typed OPC UA model. The canonical machine name is `Conveyor`, and its namespace URI is `urn:IndustrialSim:Conveyor`; no Python/PySharp model is involved.

## Concepts

Physics lives in [machine.m](../../../ops/machines/conveyor/machine.m) and the [VFD component](../../../ops/components/vfd/vfd.m). The generic adapter exposes paths as folders and variables. The secure course server uses a separate provider on port 4841; Conveyor's deliberate local-demo endpoint on 4840 advertises None. Anonymous remote commands are OFF by default. Units/ranges are descriptor metadata, not proof of a typed VfdType.

**Typed VFD is not implemented.** Option C is deferred to S9d after removal review. Design it as an exercise, not as a feature you can browse today.

## Guided experiment

From the repository root, start the simulator, then run the client in a second terminal:

```powershell
dotnet run --project src/ForgeApp -- run --machine Conveyor --protocols OpcUa
dotnet run --project src/ForgeApp -- course client forgesim
```

The simulator is long-running; stop it with Ctrl+C when the lab finishes. In Studio, select Conveyor, enable OPC UA, Apply, Start, open [lesson 19](../README.md) at `/course/19` and press **Run forgesim**. The client intentionally selects the None endpoint; do not copy that policy to a production machine.

## Guided code

[RunForgeSim.cs](../../../src/OpcUaCourse/UaCourse/Labs/RunForgeSim.cs) discovers a namespace by URI, browses the machine folder, resolves `Segments/Segment0/Vfd` paths, reads values and creates monitored items. [OpcUaProtocolAdapter.cs](../../../src/OpcUaServerLib/OpcUaProtocolAdapter.cs) constructs variables from descriptors and shares the provider host infrastructure. It does not infer a VFD ObjectType from the folder name.

Expected results: machine folder `Conveyor`; OutputFrequency near 30 Hz after the ramp; DC bus around its nominal value; reads Good; a write to BusVoltage rejected as BadNotWritable; subscription notifications received. Exact counts/voltages vary with timing and load.

## Diagnostics

- Connection refused: start Conveyor OPC UA on 4840, not only the course server on 4841.
- No namespace: select the real Conveyor machine, not Reactor or Water.
- None endpoint reported: expected for this local demonstration; the course must still use SignAndEncrypt.
- Write unexpectedly succeeds: inspect the tag's access and command configuration. BusVoltage is a read-only measurement even when commands are enabled.

## Exercise and solution

Propose a `VfdType` with mandatory output frequency, bus voltage, running/fault relays, units and methods. **Solution:** allocate stable type IDs in a type namespace, preserve existing instance IDs, attach HasTypeDefinition, export NodeSet2 and test URI resolution. Do not insert physical equations into generated C#. Implementation awaits S9d; use generic folders today.

Next: [models as scripts](20-models-as-scripts.md). Reference: [VFD behavior](../../vfd/VFD.md) and [Conveyor](../../../CONVEYOR.md).

