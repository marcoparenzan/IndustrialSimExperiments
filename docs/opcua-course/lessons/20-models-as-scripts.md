# Models as scripts: state, ticks and validated commands

## Summary and goals

Locate a component and a machine under `ops/`, explain the step boundary, distinguish syntax validation from execution, and observe a safe reload. Reuse the Conveyor lab to inspect the same scripted physics through OPC UA.

## Concepts

[ScriptedMachine](../../../src/ForgeScriptingLib/ScriptedMachine.cs) loads descriptors and function handles. Commands and writes are queued; the next Step commits them on the simulation thread. The script owns equations, while the host owns scheduling, validation, snapshots and protocols. Reactor/Water use a 500 ms course clock; Conveyor uses the configured simulation step.

## Guided commands

```powershell
dotnet run --project src/ForgeApp -- course list
dotnet run --project src/ForgeApp -- studio
```

Open `/course/20`, follow Machines → Conveyor → Apply → Start with OPC UA enabled, then press **Run forgesim**. This is the same fixed client lab used by lesson 19, not a new unverified command. Open Files and choose `components/vfd/vfd.m`.

## Guided code and live edit

1. Read [vfd.m](../../../ops/components/vfd/vfd.m): settings, initial state, step function, tags and command handlers.
2. Read [machine.m](../../../ops/machines/conveyor/machine.m): component composition and downstream behavior.
3. In Files, append `if (` without closing it and click Validate. Expect a file/line parse error; the original file must remain unchanged.
4. Restore valid text. Change `voltageBoostPU` from 0.07 to 0.10, save and reload. At 30 Hz the V/f output changes from about 268 V to 280 V; simulation time resets to zero.
5. Restore the original parameter and save again. Do not leave demonstration edits in version control.

Validation parses only. A syntactically valid script may still fail at runtime; inspect the host error. Scripts run with the process's privileges, so Files is restricted to loopback and is not a sandbox.

## Expected results and diagnostics

Live labels follow committed snapshots. A rejected parameter or syntax error changes no physics. Saving restarts the selected machine from t=0, not from its previous state. If files are missing, configure `--Ops:Root`; course server root lookup is separately described in [usage](../USAGE.md).

## Exercise and solution

Why is writing a tag directly from a network callback unsafe? **Solution:** it races Step and can expose partially-updated component state. Validate first, enqueue a typed operation, commit on the simulation thread and publish one snapshot. See [CoursePlantCoordinator](../../../src/OpcUaCourse/UaCourse/CoursePlantCoordinator.cs) for synchronized Reactor/Water preconditions and shared latches.

Next: [one process, the chain](21-one-process-chain.md).

