# Open points and unverified behavior

See [roadmap](ROADMAP.md) for future work and [course open points](opcua-course/OPEN-POINTS.md) for the retained reference application.

## Active limitations

- MatSharp preview package `0.1.1-net11-preview.11` requires the configured local NuGet feed. A stable/distributed package has not been published by this work.
- Scripts are restricted by the interpreter (no environment, current folder, file loading or `exit`; 2 s for each call), not isolated: memory is not limited and they run in this process. Files and network-client controls have loopback guards, not authentication or production access control. Any trusted local process can still misuse anonymous demo endpoints.
- Simulator OPC UA is deliberately None; course OPC UA is independently SignAndEncrypt. MQTT is unauthenticated. Production networking requires a separate design.
- Numeric protection/DC-link constants are simulation assumptions, not validated hardware calibration. Low-frequency motor start-up, reverse/stall prevention/fan failure and THD remain model work.
- Scenarios exist for the conveyor only, with no graphical editor (edit the JSON in Files).
- Model limits seen with the scenarios: a jam stalls the motor without a trip (it raises an alarm); frequency drift changes only the
  supply frequency tag. The golden traces run with the output never switched off at standstill, as the old C# physics
  did: that behaviour held the stopped motor at about 25 rpm with 17 A.
- Alarms: thresholds fit the default load; no Confirm or shelving; the journal is in memory only. Checked with the test
  client, not with a third-party OPC UA client.
- In the studio the simulation runs slower than real time (about 0.75x observed on Windows): scenario times are
  simulation seconds.
- Reload resets state to t=0; no keep-state hot reload.
- UaCourse.Web is retained for structured-recipe editing, live event feed and connection recovery. Studio's Course Run output is not all of those capabilities. DynamicClient remains an independent compatibility diagnostic.

- Cold store and photovoltaic plant: teaching models, not validated against a real plant. Their OPC UA and MQTT
  address space was not exercised over the wire. The export has no missing values or sensor errors.

- Generation III PWR (`pwr`): a teaching model with generic numbers, not validated against any plant and not for safety,
  licensing or operational decisions. Cost measured: mean 0.43 to 0.61 ms a tick (PWR-PLAN); `scripts benchmark` only knows
  the conveyor. Not done: the OPC UA and MQTT address space over the wire; the station-blackout and other scenarios watched in the studio (they run in the tests, and the panel was
  opened with the passive cooling started by hand). The lesson [pwr-lesson](pwr-lesson.md) is not lesson 22 of the course,
  because the catalogue and `CourseTests` expect 21. The heat-up with the pumps is a shortcut of the service command; at very
  low flow the hot leg can read below the cold leg. Not modelled: loss of coolant, containment, xenon, boron in normal
  operation. See [PWR-PLAN](PWR-PLAN.md).

## C# oracle archive

The local tag **`sim-csharp-oracle`** points to **`5b3b8c2bc62b1976653a9981de6c1312ef7fe4e0`**, the last models-containing commit before removal. It has not been pushed. Recover historical C# physics and old generator code from the tag and its ancestry, not from the active host.

`ConveyorCs`, the course `--legacy` path, production C# parity rigs and C# golden generation are removed. Existing three CSV traces retain their original tolerances. The frozen **test-only** `src/IndustrialSim.Tests/Fixtures/LegacyPlantNodeManager.cs.txt` preserves the old course equations for its 3×800-tick, 1e-10 parity gate and nine mutation checks; production does not compile the fixture.

Current `SimScriptingTools` supports script-only `benchmark` and read-only `check-golden`, also exposed through `sim scripts`. It never generates or overwrites reference traces. `check-golden` builds the conveyor with `standstillHoldSeconds=1e9`, like `ScriptedConveyorGoldenTests`, because the traces come from the physics before the drive output was switched off at standstill (`7a9bef8`); without it the command reported 15 differences.

## Evidence boundaries

Headless browser commands, HTTP/content checks, unit/integration tests and screenshots have been used. A human walkthrough of the complete retained web UI, mobile live layouts and an interactive console dashboard is still a separate verification task. Benchmark results are machine-dependent and must be collected in fresh processes without concurrent build/tests.

S10c/CP6 is not declared complete by documentation updates: final command coverage, loopback proof with commands ON, benchmark, current screenshots, full build/tests/verify and process/repository hygiene still need the final report.

## Dependencies and repository policy

Build logs retain package advisory warnings for the test-only AngleSharp/bUnit combination and the redundant Logging.Abstractions reference. A warning-free build is not claimed. Tailwind executable/output are untracked; a missing CLI must be supplied before using the UI. No npm/Playwright installation is required for the application.

Third-party VFD infographics remain local/git-ignored with their provenance in `docs/images/vfd/SOURCES.md`; no decision to delete or republish them was made. The original external `D:\Dev\2026\IoTHub\OpcUaExperiments` folder and `LICENSE.txt` are untouched. `.ralfai/` and `PROMPTS.md` are not included in implementation commits.


## Historical tag preservation after rename

The original local tag `forge-csharp-oracle` is unchanged. The second local tag `sim-csharp-oracle` points to the identical commit `5b3b8c2bc62b1976653a9981de6c1312ef7fe4e0`. Neither tag was pushed; history was not rewritten. The old word appears here only to identify recoverable history.
