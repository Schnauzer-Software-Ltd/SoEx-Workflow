> [!IMPORTANT]
> This file was LLM generated and is pending editing by the project maintainer.

# Glossary

This page defines the terms of the SoEx.Workflow docs. The terms are in groups by topic. Use this page
to find a term. For a step-by-step introduction, start with the
[tutorials](../tutorials/01-your-first-workflow.md).

## Consumption models

**Consumption model** — One of the two ways to use SoEx.Workflow: the *native flow* or the *portable
flow*. You choose one model for each instance.

**Native flow** — The consumption model in which you write the flow in the model of your runtime.
Examples are a Temporal `[Workflow]`, a Durable Task orchestration, an Elsa graph, a Rust Restate service
in a *sidecar*, and a Camunda 8 BPMN diagram. Your step component returns a *business result*. A
*termination hook* for each runtime runs `GovernedTermination`. You get all the features of each runtime.
You write one flow for each runtime. See [Author a native flow](../how-to/author-a-native-flow.md).

**Portable flow** — The consumption model in which you write one component. Its step operation returns a
*`WorkflowAction`*. The SoEx *driver* for each runtime drives the component. The same component runs on
each portable runtime. See [Run the portable flow](../how-to/run-the-portable-flow.md).

**Driver** — The SoEx component that owns the step loop of the portable flow on one runtime ("the
\<runtime\> driver"). It sends each step through the *governed core*. It maps the returned
`WorkflowAction` to the durable primitives of the runtime. At completion, it runs the *termination
lifecycle*. SoEx supplies the driver. On InProc, the driver is `WorkflowDriver<I>`.

**`WorkflowAction`** — The value that a step of the portable flow returns. It tells the driver what to
do next: `Complete`, `RaiseIntoNext`, `WaitForEvent`, `Delay`, or `Loop`. You pass DTOs. The framework
puts the typed payloads in an envelope.

**`EventBranch`** — One way to resume a `WaitForEvent`. An event branch holds an event name and the step
that a raise of that name resumes. A wait has one or more branches. The branches race each other and the
timer of the wait. If more than one event is ready for delivery, the branch declared first wins.

**Event data** — The data that a raiser sends with an event to a branch that declares its next step. The
`OnEvent` step of the branch runs. The data goes to the step operation as a second argument, for that
one dispatch only. `SealEventData` seals event data. This seal is separate from the seal that supplies a
step. See [`WorkflowAction`](workflow-action.md#receiving-data-with-an-event).

**No migration** — An instance cannot change its model. A native instance and a portable instance write
journals of different shapes. Each driver can replay only the journal that its model wrote. To change
the model, start a new instance.

## The governed core

**Governed core** — The shared `GovernedStep`/`GovernedTermination` machinery of both models. Governance
is the same in each model: key mint, subject index, idempotency, and termination lifecycle. The two
models drive the flow in different ways.

**Governed step** — One governed dispatch of the step component through the SoEx pipeline. A governed
step connects your flow to your component. It applies the governance for each step. `GovernedStep<I>`
implements it.

**`GovernedStep<I>`** — Sends one dispatch of your step component through the SoEx pipeline (endpoint
pipeline → `DefaultDispatcher` → `component.<op>(typedDto)`). It mints the *per-instance key*. It adds
the *subject* to the index. If you configure an *idempotency store*, it makes sure that an at-least-once
redelivery has one effect only. It returns the typed result of the component.

**`GovernedTermination`** — Runs the *termination lifecycle* at the end of a flow: `OnRetaining` →
destroy the key (*crypto-shred*) → prune the *subject index* → `OnTerminated`, or → `OnRetentionHeld`.

**Termination hook** — The small part for each runtime that calls `GovernedTermination` at the end of the
flow. Examples are a base orchestrator, a worker interceptor, and a termination activity or handler.

**Step component** — Your SoEx component that does the work of the steps. It has an IDesign
Method-style contract, for example `IOnboardManager`. Each operation takes one typed step and returns
one result. The component does the work of the step in process. The runtime (native flow) or the driver
(portable flow) holds the flow: branches, waits, timers, and the order of the steps.

**Business result** — The typed value that a step operation of the native flow returns, for example
`StepOutcome`. A step of the portable flow returns a `WorkflowAction`.

**Subsystem entrypoint** — The component at the front of a SoEx subsystem. SoEx.Workflow adds governed
durable steps to it.

## Steps, context, and identity

**Workflow instance** — One run of a flow. Its `InstanceId` identifies it. The short term is "instance".
Governance is for each instance: the key, the subject index entries, and idempotency.

**`InstanceId`** — The durable identifier of a workflow instance. The context of the runtime supplies it.

**`Sequence`** — The ordinal number of a step in an instance. The context of the runtime supplies it.
With the `InstanceId`, it is part of the *idempotency triple*. A redelivered step thus applies its effect
one time.

**`StepContext`** — Holds the durable `InstanceId`, the `Sequence` of the step, and the *ambient bytes*.
It brings them into `GovernedStep.ExecuteAsync`. A native step can also set its `Lease` on it (see
*Instance lease*).

**`StepMetadata`** — Holds the facts of a step that the framework uses: `InstanceId`, `Sequence`,
`DtoType`, `SubjectIds`, `WorkflowManaged`, and the `IdempotencyKey` triple. The framework reads these
facts from the envelope only. It does not read your payload.

**Ambient / ambient bytes** — The serialized ambient context that holds the `SubjectContext`. You build
the ambient bytes one time with `WorkflowEnvelope.AmbientFor`. They go with each `StepContext`. The
framework uses them to index subjects and to route erasure.

**Seed** — The sealed first step from which an instance starts (`step.SealStep(instanceId, ...)`). Each
step seals the next step with the *per-instance key*. All of the journal thus comes from the seed. One
crypto-shred makes all of it unrecoverable. See [Author a native flow](../how-to/author-a-native-flow.md).

**Workflow binding / `WorkflowBinding<I>`** — A standard SoEx binding that hosts your step component. Put
it in your topology. Give the topology to the host when the process starts. The `SoEx.Transport.Workflow`
package contains the workflow binding. This package is the SoEx transport for the workflow seam. It also
contains the transport, channel, endpoint, and `WorkflowListeners` of the binding.

## Governance, keys, and subjects

**Subject** — A PII identity that a workflow touches, for example an email address. `SubjectContext`
holds it. You can add subjects during a run. A step that learns a new person declares that person on the
action that it returns (`.Enrolling(...)`). The framework indexes the subject. It puts the subject in the
sealed continuation.

**`SubjectContext`** — The PII subject marker in the ambient bytes. With `Managed`, the framework indexes
the subject and routes erasure for it. With `External`, the system of the consumer handles the subject.

**Workflow-managed / externally-managed** — The two owners of the erasure of a subject. SoEx handles a
workflow-managed subject (`Managed`). The consumer handles an externally-managed subject (`External`).

**Per-instance key** — An AES-256-GCM key for one instance. The framework mints it on first use. It
hard-deletes the key at termination (*crypto-shred*). The portable flow automatically seals each step
payload that it journals with this key. A native flow seals the data that it persists with this key, through `SealStep`.
In production, the key must be in a durable, shared key store.

**Crypto-shred** — Makes the persisted data of an instance unrecoverable. Crypto-shred hard-deletes the
per-instance key. Crypto-shred leaves the sealed data in place. Crypto-shred has two
conditions:

1. The persisted bytes must be sealed with that key. The portable flow does this for you. A native flow
   must seal the data that it persists.
2. The key store must be durable and shared. It then keeps the only copy of the key.

**`IInstanceKeyStore`** — The key store interface. It mints and holds per-instance keys. It encrypts and
decrypts with them. It hard-deletes them. `InMemoryInstanceKeyStore` is an AES-256-GCM implementation for
one process only. For production, use a durable store from the packages:

- `OpenBaoInstanceKeyStore` uses OpenBao Transit. The key stays on the server.
- `RavenDbInstanceKeyStore` uses RavenDB compare-exchange. It holds a data key wrapped by a master key.

You can also implement `IInstanceKeyStore` on your database, KMS, or HSM.

**`ISubjectIndex` / subject index** — Maps PII subject ids to instance ids for workflow-managed subjects.
Erasure uses the subject index to find each instance that touches a subject. The framework prunes the
index at termination. The framework supplies `InMemorySubjectIndex`. The durable implementations are
`EfCoreSubjectIndex` and `RavenDbSubjectIndex`.

**`IIdempotencyStore`** — The optional idempotency store interface. It makes sure that an at-least-once
step redelivery has one effect only. Its key is the *idempotency triple*. The framework supplies
`InMemoryIdempotencyStore`. The durable implementation is `RavenDbIdempotencyStore`.

**Idempotency triple / `IdempotencyKey`** — The `(InstanceId, DtoType, Sequence)` key. The framework
removes duplicate effects of a step on this key.

## Erasure

**Termination** — The end of a workflow instance: completion, cancellation, or erasure.
`TerminationCoordinator` (below) is a separate type. It runs the *termination lifecycle* of one
instance.

**Termination lifecycle** — The sequence that runs at termination:

1. Extract the data that you must keep (`OnRetaining`).
2. Crypto-shred the key.
3. Prune the subject index.
4. Run `OnTerminated`. If the extraction fails, run `OnRetentionHeld`.

**Erasure** — Removes the data of a subject. Erasure first extracts the data that you must keep. Then it
does a crypto-shred. The crypto-shred makes the other data unrecoverable.

**`IErasureEvent`** — The interface that a step component hosted in a workflow must implement. You must
choose to implement it. An empty implementation is an explicit choice. Its hooks are `OnRetaining`,
`OnTerminated`, and `OnRetentionHeld`.

**`OnRetaining`** — The extraction hook that runs before the shred. On each termination path, it fires
while the payload is still readable. Write the data that you must keep to a governed store. The hook
must be idempotent on the idempotency key of the context.

**`OnTerminated`** — The hook that runs after termination and after the shred. Use it for PII-free
bookkeeping, for example an audit or the release of locks. It runs at most once. If it throws, the
framework reports the failure and the termination stays complete.

**`OnRetentionHeld` / retention held / quarantine** — The names of the state after an extraction failure
or after a step failure that parks the instance. This state is not final. The key stays. The retries of
the termination stop. After an extraction failure, the re-drive pass tries the extraction again on its
schedule. A parked
instance stays held until an intentional termination. See *Held*.

**Held** — The state of a quarantined instance. `HeldInstance.Kind` gives the cause:

- `RetentionHold`: the `OnRetaining` extraction of the instance failed after the retry limit. The key
  thus stays until an audited re-drive. The framework does not shred the instance before then.
- `Parked`: a step failed after the retry limit. The framework cannot resume the instance. The key thus
  stays until an intentional termination.

The state ("held") and the hook that fires when the instance enters it (`OnRetentionHeld`) are the same
retention obligation. An `IHeldInstanceRegistry` holds the durable record.

**`ErasureCoordinator`** — Runs a "forget subject S" request from start to end:

1. It stamps the deadline.
2. It finds each instance of the subject in the subject index.
3. For each instance, it decides to let it complete naturally or to force-terminate it.
4. It drives the terminations to crypto-shred or to quarantine.
5. It returns a report.

**`TerminationCoordinator`** — Runs the *termination lifecycle* of one instance: crypto-shred, or
quarantine if the extraction fails. It also does the audited re-drive of a held instance.
`GovernedTermination` calls it at the natural end of a flow. `ErasureCoordinator` calls it for each
instance that it force-terminates. `ErasurePlanner` makes the decision to let an instance complete
naturally or to force-terminate it.

**`ErasureRequest`** — A request to forget a subject. Its `ReceivedAt` value starts the statutory clock.

**Statutory deadline / `StatutoryDeadlineClock`** — `StatutoryDeadlineClock` stamps the legal deadline on
an erasure request. If the policy is null, it uses a conservative default window.

**Request-driven re-drive** — The re-drive that a request starts through `ErasureCoordinator.EraseAsync`.
A "forget subject S" request re-drives each instance of that subject to crypto-shred, if the instance is
still indexed and not terminated. This re-drive also closes an instance that was abandoned before its
termination hook ran. Two causes of this are a hard worker death at the time of termination and an admin
terminate or purge.

**Abandoned-instance sweep** — `ErasureCoordinator.SweepAsync(olderThan, resolve)`, the backstop that
runs with no request. It lists the live (unshredded) keys through `IEnumerableInstanceKeyStore`. It
force-terminates these instances:

- Each instance whose **instance lease** ended.
- Each instance with no lease whose key is older than `olderThan`.

The sweep thus crypto-shreds an abandoned instance, also when its subject never sends an erasure request.
`olderThan` is an age limit. It does not check if the instance is live. For an instance with no lease,
`olderThan` must be longer than the longest valid flow duration. `ErasureSweepLoop` runs the sweep at an
interval. The framework does the shred. The consumer sets the interval.

**Instance lease** — The time until which an instance can stay idle. After that time, the
abandoned-instance sweep shreds the instance. Each completed step renews the lease with the idle time
that the step declares. A portable wait with a timeout, or a `Delay`, declares that period plus a
margin. A native step declares `StepContext.Lease`. A step that declares nothing gets the idle default. `IInstanceLeaseRegistry` holds the leases. The termination removes the lease of its
instance.

## Runtimes and durability

**Runtime / backend** — The durable execution engine on which a flow runs: InProc, Durable Task,
Temporal, Elsa, Restate, or Camunda 8 / Zeebe. The docs use the term "runtime". "Backend" occurs only in
code identifiers and fixed names.

**InProc** — The in-memory runtime (`InMemoryWorkflowRuntime` + `WorkflowDriver<I>`). InProc keeps all
state in memory. A restart clears all of the state. InProc has no native runtime. It thus supports the
portable flow only.

**Durable Task (DTFx / DTS)** — The Durable Task Framework / Durable Task Scheduler. Its durability model
is *event-sourced replay*.

**Temporal** — A runtime with event-sourced replay. A native flow on Temporal is a `[Workflow]` type. An
interceptor runs the termination in an activity. That activity is off the replay path.

**Elsa** — A runtime with *checkpoint/resume*. It uses bookmarks, for example in SQLite.

**Restate** — A cross-language runtime. Restate supplies no .NET SDK. A Restate flow thus runs out of
process in a *sidecar*. The portable flow runs in the framework *Restate sidecar* (`restate-sidecar-rs`).
The sidecar calls back into .NET over HTTP. See the
[Restate adapter README](../../src/SoEx.Workflow.Runtime.Restate/README.md).

**Camunda 8 / Zeebe** — A runtime that supports the native flow only. The flow is a BPMN graph that the
broker owns. You draw it in a visual editor. A governed service-task job runs one `GovernedStep`. A
process-end execution-listener job runs the `GovernedTermination` crypto-shred. BPMN does not express a
`WorkflowAction` loop. Camunda 8 / Zeebe thus has no portable flow.

**Event-sourced replay** — A durability model. The runtime replays a journal of events to build the
state again (DTFx, Temporal). The flow code must be deterministic. Work that is not deterministic must
stay off the replay path. An example is the change to the key store at termination.

**Checkpoint/resume** — A durability model. The runtime persists the state at bookmarks. It resumes from
these bookmarks (Elsa).

**Journaled** — A durability model. The runtime records each durable step and result in a journal. The
Restate sidecar uses this model when it runs out of process.

**Broker-journaled** — A durability model. The broker owns the flow as a BPMN graph and journals the
process variables (Camunda 8 / Zeebe).

**Continue-as-new / `Loop`** — Ends the current execution and starts a new one. Typed state goes across
the boundary. The portable `Loop` action does continue-as-new.

## Packaging and testing

**Adapter** — The package for one runtime (`SoEx.Workflow.Runtime.Temporal`, `.DurableTask`, `.Elsa`,
`.Restate`, `.Zeebe`). An adapter connects the *governed core* to that runtime. It contains these parts:

- A `*WorkflowGateway`.
- A *driver* (portable flow), a *termination hook* (native flow), or both.
- A `*WorkflowHost` that builds the worker.

**Sidecar** — A Rust binary that runs a Restate flow out of process. It calls back into .NET over HTTP.
Restate supplies no .NET SDK. The framework sidecar is the *Restate sidecar* (`restate-sidecar-rs`). It
serves the portable flow (`OnboardWorkflow`). The portable flow calls back into `RestateWorkflowHost` on
`/step` and `/terminate`. The framework sidecar also contains one fixed native onboarding flow
(`NativeOnboardWorkflow`) for the tests. You write a native flow as a Restate service in a sidecar that
you build. That flow calls back into your `/gov-step` and `/gov-terminate` host. The PiiMaker example has
a separate sidecar (`examples/PiiMaker/Hosts/Restate/sidecar-rs`).

**Seal** — To serialize a step, wrap it in the workflow envelope, and encrypt the result with the
*per-instance key*. `IInstanceKeyStore` does the AES-GCM encryption on bytes only. The seal is the full
operation: serialize, envelope, and encrypt. The *driver* or `SealStep` seals the data that goes into the
journal.

**Registry / Store / Index** — The name suffixes for durable governance state:

- A **Store** holds keyed lifecycle state on the execution path (`IInstanceKeyStore`, `IIdempotencyStore`).
- An **Index** is a subject↔instance lookup (`ISubjectIndex`).
- A **Registry** is a set of open obligations for maintenance (`IHeldInstanceRegistry`,
  `IErasureRequestRegistry`).

**Tier-1 / Tier-2** — The test tiers. *Tier-1* is the hermetic set that a plain run executes. It needs no
external runtime. It uses InProc, the Temporal time-skipping environment, and Elsa with its in-memory
provider. *Tier-2* is the set of deployment-shaped tests. They are opt-in. Select them by category. The
category `Tier2Hermetic` selects the Tier-2 tests that need no infrastructure. These tests use SQLite
files, for example Elsa on SQLite, or the Temporal time-skipping environment. The other Tier-2 tests need a real runtime or store: Temporal, DTS,
Restate, Camunda 8 / Zeebe, OpenBao, or RavenDB. If its runtime is unreachable, a selected test fails.
See *Verifying locally* in the runtime matrix.
