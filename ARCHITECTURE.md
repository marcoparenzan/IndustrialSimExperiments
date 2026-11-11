# Architecture and S9b proposal

## Current implementation

`ForgeApp` hosts Studio, the simulation host and gateway in one process. Physics lives in MatSharp scripts under `ops/`; `ForgeHostLib` serializes commands and publishes snapshots. `ForgeScreensLib` contains local/OPC UA signal sources, HMI catalog and shared Tailwind styling. `ForgeGatewayLib` hosts the OPC UA → MQTT gateway service, Razor pages and headless command runner; `ForgeDataGatewayCore` remains UI-independent. The legacy gateway executables have been retired.

## S9b — steps 1–3 implemented; awaiting CP-S9b review

The planner approved this design with amendments. The shared library is `OpcUaServerLib`: explicit model providers share construction/lifecycle infrastructure, but **two server instances are allowed and used** to keep simulator None policies separate from course SignAndEncrypt policies. Namespace identity is its URI, not a numeric index. Typed VFD is deferred to S9d. Combined hosting and deletion of the legacy course server are not part of this checkpoint.

The course now defaults to `CourseModelProvider` over `CoursePlantCoordinator`, with one serialized worker for Reactor/Water scripts, transactional Start/Stop and recipe/profile operations. The original `PlantServer` and its Update equations remain for rollback and parity; `forge course server --legacy` / `forge course verify --legacy` select the original implementation. Course Profile/BatchRecipe remain read-only on the UA wire, as in the baseline; validated internal profile writes and structured LoadRecipe are tested.

Baseline and comparisons are external under `studio/baselines/S9b`: 46 nodes without structural differences, identical Recipe NodeSet2 and DynamicClient output, 13 labs / 38 assertions unchanged. Implementation stops after step 3 for planner review. The original proposal below is retained as context; its single-server and typed-VFD suggestions are superseded by these amendments.

The approved direction is option B first: one OPC UA library with explicit model providers and multiple namespaces in one server. Typed component models (option C) follow after compatibility gates; split into S9d if too large. The course remains readable plain OPC UA SDK code, not a reflection framework.

### Baseline and S9a evidence

- The existing course uses `urn:uacourse:plant`, string NodeIds such as `Plant`, `Reactor1`, `Reactor1.Temperature`, `Reactor1.Start` and `WaterPlant.<signal>`.
- S9a scripts expose four reactor tags and twenty water signals plus a run latch. They reproduce the actual course `PlantServer.Update` at 500 ms: reactor temperature moves 8% toward the run target/ambient, water signals use index-phased accumulated sine increments, and totalizer adds 30.4 per tick only while running.
- Parity tests compile the actual checked-out C# Update method verbatim, shimming only node storage/notifications/events. Three 800-tick scenarios compare every signal within 1e-10, including transitions and setpoint writes. Partition invariance and nine deliberate equation mutations are tested.
- The scripts intentionally do not implement UA event encoding, recipe ExtensionObjects or course method output semantics. Local `Start` is idempotent. These are compatibility responsibilities for S9b, not claims of complete wire-model parity today.

### Proposed structure and contracts

Keep `OpcUaServerLib` as the common server/transport library. Introduce a small explicit model-provider contract with namespace URI, node construction and snapshot publication. A provider receives a simulation binding (snapshot access plus `ICommandDispatcher`), never mutates model state from an SDK callback, and supplies stable NodeIds, metadata and UA type nodes.

1. **Generic machine provider:** adapt the existing `OpcUaProtocolAdapter` model without changing existing Conveyor string IDs or writable/command defaults.
2. **Course plant provider:** move the readable node construction in `PlantServer` and `Models/RecipeNodeModel` to a provider over the scripted Reactor/Water plant. Preserve the public course namespace URI, IDs, references, attributes, type definitions, method signatures and events.
3. **Course plant coordinator:** compose both `ScriptedMachine` instances on one host simulation thread. A single 500 ms clock and ordered command transaction synchronize Start/Stop and the shared latch; no C# physics equations are reintroduced. The local standalone Reactor/Water demonstrations remain independently selectable.

Registration explicitly lists providers and namespace URIs. Never rely on `ns=2` in application code: resolve indices by URI. Node IDs use deterministic string identifiers within their provider namespace. Namespace indices may change when models are combined; existing course clients must already resolve their namespace URI, and the gate will detect any hard-coded assumptions.

One host owns server lifecycle and certificates. Providers cannot start their own OPC UA servers or background physics timers. Stop/reload cancels pending commands and removes subscriptions cleanly; startup failure disposes partially-created server resources.

### Compatibility mapping

| Existing course surface | Proposed binding |
|---|---|
| `Reactor1.Temperature`, `Setpoint`, `Running`, `Profile` | Reactor script snapshot, same wire IDs/types/ranks |
| `WaterPlant.<signal>` | Water script snapshot, same initial values and clock |
| writable Setpoint/Profile | queued validated transaction, original range and rank semantics |
| `Start` → Boolean Accepted | queued course operation; preserve repeated-Start rejection, not local idempotence |
| `Stop` | one queued operation clearing both run latches |
| `ApplyRecipe(Target)` → Target | validated queued target update, same output/status |
| structured recipe / `LoadRecipe` | retain custom datatype encoding in readable SDK provider; validate/decode before queuing the application |
| EngineeringUnits / EURange / ReactorType | retain UA metadata and stable type IDs, not merely tag captions |
| events | emit only after command completion/state transition; preserve fields, severity/source and event filtering behavior |

A SDK call awaits the dispatcher result with the existing two-second deadline. Preconditions (including repeated Start) must execute in the same queued transaction as mutation, not as a racing network-thread snapshot check. Outputs/events reflect the committed result. Invalid inputs do not fault the machine or mutate state. Map errors through the shared wire-status mapping and preserve the course's additional distinctions where its gates require them.

The recipe encoder remains a UA serialization concern; the script remains the source of target/profile state. Add explicit writable-profile/recipe application support to the script contract in the implementation step, with tests, rather than silently substituting a scalar recipe.

### Endpoint and command safety

Preserve existing client defaults: simulator address on localhost:4840 and course address on localhost:4841. Configure one common server with both compatibility addresses when both providers are enabled, rather than two independent implementations. Course SignAndEncrypt and certificate trust behavior must continue to work; simulator None remains explicitly local-demo-only. Verify which security policies each compatibility endpoint advertises before allowing commands.

Anonymous command access stays OFF by default for generic simulator models. Course-demo commands are explicitly enabled only on loopback and retain their teaching semantics. A model provider cannot bypass the endpoint/AllowCommands guard; disabled methods are not exposed and writes remain read-only. No new authentication system or remote administration is introduced here.

Gateway and Query continue browsing the common address space; the gateway source action must resolve namespace URIs if the new combined server changes indices. Existing persisted textual NodeIds require an explicit migration/compatibility test rather than silent relabeling.

### Typed VFD follow-up (option C)

After option B passes, generate a stable `VfdType` from component descriptors (units, ranges, access, arguments/results). Instances keep existing variable IDs while receiving a HasTypeDefinition reference. Use explicit deterministic type-ID allocation, typed argument metadata and a NodeSet2 export. Do not embed physical VFD equations in generated C# or infer type identity from a display label. Split this into S9d if it prevents a small reviewable S9b change.

### Implementation sequence after approval

1. Freeze a baseline of course Browse/Read/types/methods/events, DynamicClient output and NodeSet2 export; record IDs, datatypes, ranks, access and hierarchical reference counts.
2. Extract common server lifecycle/configuration and explicit provider API without changing either address space. Run all existing tests and course verify.
3. Bind the course provider to the synchronized script plant. Add recipe/profile operations and transaction preconditions with parity/command tests; retain UA serialization and event construction.
4. Enable combined-provider hosting, validate both compatibility endpoints and namespace URI resolution, Query, gateway and local HMI behavior.
5. Only then implement typed VFD metadata/export, or schedule S9d. Re-aim lessons during S9c, not in this design-note commit.

### Acceptance gates / rollback

- Full solution build and tests, including S9a parity and mutation tests, remain green.
- `forge course verify`: all existing **13 labs / 38 assertions** pass unchanged. Do not weaken assertions to accommodate the new implementation.
- `UaCourse.DynamicClient`: browsing and custom datatype decoding behave as before.
- NodeSet2 export: compare semantic IDs, types, references, namespace URIs and arguments; normalize timestamps/order only, not missing nodes.
- Integration tests for both providers simultaneously, no duplicate hierarchical references, arrays/structured values, write/call validation, event filtering, command ON/OFF and two-second deadlines.
- Start/Stop synchronization and tick/reload invariance under concurrent client commands; mutation test must catch a broken shared-latch transaction.
- HMI and gateway captures plus HTTP/content verification; no lingering processes or tracked generated CSS.

If wire compatibility fails, keep the existing course implementation active and stop for planner review. Do not delete `PlantServer` or custom datatype code until every compatibility gate passes.

### Decisions requested from planner

Approve the explicit provider API and synchronized composite-script plant; preservation of both compatibility addresses; the provider's transactional course-specific preconditions/results; and option C as a gated follow-up/S9d if needed. Also confirm that namespace URI compatibility, rather than a fixed numeric namespace index, is the contract to preserve. Implementation is paused pending this review.
