> [!IMPORTANT]
> This file was LLM generated and is pending editing by the project maintainer.

# Reference — runtime matrix

This page maps the SoEx model to each runtime. It also gives the trigger behavior of each runtime. The
governed core is the same on each runtime. It has one pipeline, one key mint, one subject index, one
idempotency model, and one termination lifecycle. The flow and the edge behaviors change from runtime to
runtime. For the reasons, see [Runtimes and durability](../explanation/runtimes-and-durability.md).

## Guards on visible values

The framework guards the values that a runtime can see. A guard keeps known subjects out of a visible
value. The consumption model sets which values the framework guards.

- **Portable flow.** The portable flow controls each value that the runtime can see. The framework
  guards all of these values automatically: the instance id, each step result, the event name of each
  wait branch, and the final return value. A timer has no name.
- **Native flow.** You write the flow. On each runtime, the framework guards the values that go through
  `GovernedStep`: the instance id and each step result. You own the return value of the orchestration
  and each wait name or event name that you choose. Keep PII out of these values, or pass them through
  `IGovernedStep.GuardVisibleName(...)`. The drivers use the same method. The Zeebe host applies it to
  the instance id and to the messages of its incidents.

Keep PII out of the exception messages of your steps. Before a failure message goes into the durable
state of the runtime, the framework checks it for known subjects. If the message contains a known
subject, the framework replaces the full message with a fixed message. By default, the check is a
substring match on known subjects. It does not detect all PII. See
[Customize PII detection](../how-to/customize-pii-detection.md).

### Deploy-time check on Camunda 8 / Zeebe

Camunda 8 / Zeebe checks your part of this work at deploy time. A BPMN flow is a declarative artifact.
At deploy time, `ZeebeWorkflowHost.DeployAsync` runs `ZeebeWorkflowHost.ValidateResource` on each diagram
and returns the warnings. The check gives a warning if an output io-mapping of a governed service task
copies a framework variable (`seed` or `instanceId`) into another process variable. The warnings are
advisory. The deploy continues.

On the other native runtimes, the flow is imperative code. Imperative code has no declarative surface to
scan. It also has no replay-deterministic point at which the framework can guard the return value of the
flow. These runtimes thus have no deploy-time check. The `GovernedStep` guards apply to the instance id
and each step result on each runtime. You own the other values. If you move a flow from Zeebe to another
runtime, the `GovernedStep` guards stay. The deploy-time warning is available on Zeebe only. See the
*Native PII-guard tooling* row below.

## How the model maps (native flow)

The `.Enrolling(...)` method belongs to the `WorkflowAction` of the portable flow. A native flow uses no
`WorkflowAction`, so this method does not apply to it. The author of a native flow owns the
`StepContext`, and thus owns the ambient bytes.

In the portable flow, the enrollment of a subject that a step learned works the same on all five
portable runtimes. Each driver adds the declared subjects before it flattens the action. The subject goes
into the sealed continuation. It never goes into the journal. The cross-runtime conformance suite covers
this behavior. The table below thus has no row for it.

| Concept | DTFx | Temporal | Elsa | Restate | Camunda 8 / Zeebe |
|---|---|---|---|---|---|
| **Flow (you write it)** | `GovernedTaskOrchestrator.Flow` (CallActivity + WaitForExternalEvent) | `[Workflow]` (ExecuteActivity + WaitConditionAsync) | registered Elsa workflow (activities + bookmarks) | a Rust Restate service in a sidecar that you build (`ctx.run` + durable promise) | BPMN diagram (service tasks + message-catch events). The broker owns it. |
| **Governed step** | step activity → `GovernedStep.ExecuteAsync` | `[Activity]` → same | activity → same | `POST /gov-step` → same | service-task job worker → same |
| **Step dispatch** | `WorkflowEndpoint<I>` → `EndpointPipeline.ServicePipeLine<I>` → `DefaultDispatcher` → `component.<op>(typedDto)` | ← same | ← same | ← same (over HTTP) | ← same (through the job worker) |
| **Termination hook** | base orchestrator → `GovernedTerminationActivity` | `GovernedTerminationInterceptor` → termination activity | `GovernedTerminationActivity` | `POST /gov-terminate` → `GovernedTermination` | process-end execution-listener job → `GovernedTermination` |
| **Durability model** | event-sourced replay | event-sourced replay | checkpoint/resume (bookmarks) | journaled (sidecar out of process) | journaled by the broker (process variables) |
| **Native PII-guard tooling** | None. You guard the values. The `GovernedStep` guards apply. | None. Same as DTFx. | None. Same as DTFx. | None. Same as DTFx. | deploy-time lint of BPMN io-mappings (`ValidateResource`) |
| **Subject learned in the flow** | Make a new `SubjectContext.Managed(...)` ambient. Pass it on the `StepContext`. | ← same | ← same | ← same | ← same |

The *Step dispatch* row is the same on each runtime. The SoEx endpoint pipeline calls the component in
the same way on each runtime. Your step code is thus the same on each runtime. Only the flow around it
changes.

On Restate, a native flow is Rust code. You write it as a Restate service in a sidecar that you build. The
PiiMaker example does this in `examples/PiiMaker/Hosts/Restate/sidecar-rs`. The framework sidecar
(`restate-sidecar-rs`) serves the portable flow (`OnboardWorkflow`). It also contains one fixed native
onboarding flow (`NativeOnboardWorkflow`) for the Tier-2 tests.

## Availability

| Runtime | Native flow | Portable flow |
|---|---|---|
| InProc | — (InProc has no native runtime) | Yes (always portable) |
| Durable Task | Yes | Yes |
| Temporal | Yes | Yes |
| Elsa | Yes | Yes. Durable timers need a resumer that you host (see below). |
| Restate | Yes | Yes |
| Camunda 8 / Zeebe | Yes | — (native flow only) |

### Portable durable timers on Elsa

On Elsa, a portable durable timer needs a resumer that you host. On the other runtimes, a portable
`WorkflowAction.Delay` or a wait with a timeout fires on the clock of the runtime. The InProc clock is
virtual: a timer fires when the host calls `Advance` (for example `InProcWorkflowGateway.Advance`). On
Elsa, the driver
suspends the instance on a `__timer` bookmark. The bookmark holds its due time (`dueAt`) and the sealed
step to resume. The bookmark thus records all the data that a resumer needs.

The framework hosts no scheduler for Elsa. In an Elsa deployment with no added scheduler, no component
fires the timer. You must host the resumer. Until you do, a portable timer on Elsa stays parked for an
indefinite time. Do one of these:

- Run a background resumer in the production Elsa host. The resumer scans the due `__timer` bookmarks
  and resumes them. Give each resume the payload and event data from `ElsaEventPayload.ResolveTimer(bookmark)`.
  A `Delay` keeps the event data of the step that it re-runs, and the bookmark holds that data.
- Configure the scheduling feature of Elsa.

For a portable flow that uses durable timers, we recommend Temporal.

## Gateway semantics

The `IWorkflowGateway` interface is the same on each runtime. The normal path behaves the same on each
runtime. A shared gateway conformance suite in the private test repository checks this. The suite
asserts the same start→raise behavior on InProc, Durable Task, Temporal, Elsa, and Restate. It also
checks the rejection of a duplicate start on these five runtimes. On Elsa, the suite uses a small probe
workflow with no governed step. Other tests run the governed driver on Elsa. Zeebe is not in this suite.

If an adapter detects a duplicate start, it raises `WorkflowInstanceAlreadyExistsException`. A caller
thus catches one type on each runtime. The example shows this exception as an HTTP 409. Five adapters
detect a duplicate start. The Zeebe adapter cannot detect it on plain `StartAsync`.

The edge behaviors are different between runtimes. The table below gives six edge behaviors. Design your
caller for the runtime that you use.

| Behavior | InProc | Durable Task | Temporal | Elsa | Restate | Zeebe |
|---|---|---|---|---|---|---|
| **Duplicate start** (same id two times) | `WorkflowInstanceAlreadyExistsException` while the instance runs. A completed id becomes free. You can onboard it again. | `WorkflowInstanceAlreadyExistsException` while the instance is live. A completed id becomes free. | `WorkflowInstanceAlreadyExistsException` (from `WorkflowAlreadyStartedException`) while a run with that id is open. With the default id-reuse policy of Temporal, a closed id becomes free. | `WorkflowInstanceAlreadyExistsException` while a running (or suspended) instance has that correlation id. A completed id becomes free. | `WorkflowInstanceAlreadyExistsException`. A key runs one time only. A completed key thus stays taken. | Plain `StartAsync`: **the adapter cannot detect it**. The broker makes the key. The caller owns start idempotency. `StartByMessageAsync` removes duplicates by message id within a TTL. |
| **Raise before the wait is armed** | buffered (one slot for each event name) | buffered (each raise is a separate event) | buffered (durable signal, one slot for each event name) | rejected with `InvalidOperationException` (no bookmark yet) | resolves the durable promise. The wait reads it when it arms. | buffered by the broker for the message TTL |
| **Second raise of one event name** (no `raiseId`) | delivered to the next wait on that name. Each raise stays in the queue. | delivered to the next wait on that name. Each raise stays in the queue. | delivered to the next wait on that name. Each raise stays in the queue. | resumes only if the flow armed a new bookmark with that name. Otherwise, `InvalidOperationException`. | dropped with no error in the same generation (write-once promise). After a `Loop`, a raise goes to the new generation. | a separate message. The broker correlates it to an open message-catch event, or buffers it for the TTL. |
| **Multi-branch wait** (named events that race the timer) | All branches park at the same time. Declared order breaks a tie. | one external-event receiver for each branch | one signal name for each branch, checked in declared order | one bookmark for each branch. Resume burns the other bookmarks. | one durable promise for each branch. All promises race together. Each name is write-once in each generation. | portable flow not available (native BPMN only) |
| **Statechart-backed step** ([how-to](../how-to/drive-a-flow-with-a-statechart.md)) | yes | yes | yes | yes. A machine with an `after(...)` timer needs the timer resumer above. | yes. A wait lists only the events that the current state can take. Exception: a machine that the SAME event name resumes two times in one generation (write-once promise), which includes a raised timer guard. | not available (no portable flow) |
| **Idempotent raise** (`raiseId`) | removes duplicates (a set of handled ids for each instance, for the life of the instance) | removes duplicates (portable flow, for each generation. The set resets at continue-as-new.) | removes duplicates (portable flow, for each generation. The set resets at continue-as-new.) | removes duplicates if you configure an `IIdempotencyStore`. Otherwise, `NotSupportedException`. | removes duplicates by design (write-once promise). `raiseId` is advisory. | removes duplicates by broker message id within the TTL |

Results for the caller:

- On InProc, Durable Task, Temporal, and Elsa, you can start a completed id again as a new instance. On
  Restate, a key runs one time only. Follow the rule of the runtime that you target.
- On Elsa, a raise goes to the running instance with that correlation id. A completed instance with the
  same id does not get it. If two running instances have one correlation id, the raise fails with
  `InvalidOperationException`.
- On Elsa, arm the wait before you raise, or retry the raise. A raise with no correlated instance, or
  with no bookmark for the event name in the saved instance, gets `InvalidOperationException`. The
  bookmark store of Elsa is separate from the instance store, and it can lag. If the resume finds no
  bookmark there, the gateway raises `WorkflowRaiseNotDeliveredException`. Retry the raise. For idempotent
  raises on Elsa, configure an `IIdempotencyStore` on the gateway. Without the store, a raise with a
  `raiseId` gets `NotSupportedException`. Elsa drives workflow definitions that you write. The Elsa
  gateway thus resolves the raise in the host. The other adapters resolve the raise in the flow.
- On InProc, Durable Task, Temporal, and Elsa, two raises of one event name are two business events. The
  framework does not remove duplicates by event name. A raise of an event that the instance already
  handled runs its `OnEvent` continuation again, under a new sequence. To make one raise idempotent, give
  it a `raiseId`. On InProc, Durable Task and Temporal, raises of one name that arrive before a wait takes
  them stay in a queue. Each later wait on that name takes the next raise, in arrival order. Restate is
  different: see the multi-branch item below.
- On Temporal and Durable Task, the `raiseId` set covers one generation. It resets at continue-as-new. A
  retried raise that crosses a `Loop` (CAN) boundary can thus arrive two times. If a raise must occur one
  time only across a CAN boundary, control it with a durable effect. The in-memory set does not cover
  this case.
- At a `Loop` (CAN) boundary, Durable Task and Temporal do not carry a raise that the old generation got
  but did not consume. Durable Task does continue-as-new with `preserveUnprocessedEvents: false`. It
  **drops** a raise that arrives in the continue-as-new transition window. This behavior is intentional.
  Buffered events that go forward would reset the removal of duplicates for each generation. The
  Temporal driver keeps the raises that it got in the workflow run, and the next run starts with none. On
  both runtimes, a raise that arrives after the next generation starts gets to it. If a raise near a `Loop`
  must not be lost, make it re-drivable. Raise it again until the flow acknowledges it.
- On InProc, a `Loop` stays in the same runtime, so a buffered raise stays. On Restate, the sidecar
  sends a raise that arrives at a completed generation to the next generation.
- For a single active start on Zeebe, use `StartByMessageAsync`. The broker removes duplicates for the
  TTL. Plain `StartAsync` gives no protection against a duplicate start. With plain `StartAsync`, start
  from a `DeterministicInstanceId` and control re-entry at the seam.
- On Elsa, the gateway finds a running instance first and then creates the new one. It does the two
  operations under a lock on the id, from the `IDistributedLockProvider` of the Elsa host. The lock
  reaches as far as that provider. The default provider of Elsa is a file lock, so it covers the hosts on
  one machine. Gateways on more than one machine can start the same id. In that case, register a
  distributed lock provider in the Elsa host, for example a database or Redis lock. With no provider, the
  lock covers one process.
- A multi-branch wait behaves the same on each portable runtime, with one exception. On Restate, a
  durable promise is write-once for each event NAME for the life of a generation. A Restate branch thus
  delivers only the first raise that it gets. A resend button is an example of a branch with more than
  one raise. To get the next raise, the flow must take a `Loop` after it handles the first raise. The
  `Loop` starts a new generation with new promises. The other runtimes consume the delivery and arm the
  branch again. On these runtimes, a repeated raise at one branch works.
- On Elsa, a raise can arrive for a branch after another branch resumed the wait. Resume burns the
  bookmarks. Elsa thus rejects the raise with `InvalidOperationException`. It does not buffer it. The
  caller sees the rejection. This case is the same as the "raise before the wait is armed" row above.
- The Zeebe raise TTL is the time for which the broker buffers a message. If the message does not
  correlate in that time, the broker drops it with no error. The default is 5 minutes. You can set it on
  the gateway (`raiseTtl`). If a flow arms its wait slowly, set the TTL to the worst-case time to arm the
  wait.

## In-flight evolution

This section gives the result for in-flight instances when you deploy a changed flow. Each row is one
runtime. For the full reasons and the pin-and-drain pattern, see
[Versioning and evolution](../explanation/versioning-and-evolution.md). The pin-and-drain pattern needs
no store.

| Runtime | Portable flow | Native flow | Tool for a breaking change |
|---|---|---|---|
| InProc | State is in memory. A restart clears it. In-flight instances do not continue after a deploy. | — | not applicable |
| Durable Task | safe (the step is an activity). In-flight instances roll forward. | The runtime replays the orchestrator. Durable Task has no in-code patch API. | Give the new version a new orchestration name. Drain the old version. |
| Temporal | safe (the step is an activity). In-flight instances roll forward. | The runtime replays the `[Workflow]`. A control-flow change can throw a non-determinism error. | `Workflow.Patched` / `Workflow.DeprecatePatch`, or Worker Build-ID versioning |
| Elsa | Elsa versions definitions natively. In-flight instances stay pinned. | ← same | Publish a new definition version. To hold new starts back, pin a specific version. |
| Restate | Restate versions deployments natively. In-flight invocations stay pinned. | ← same | Deploy a new sidecar deployment. |
| Camunda 8 / Zeebe | — (native flow only) | Zeebe versions BPMN definitions natively. In-flight instances stay pinned. | a new BPMN version, or Camunda process-instance migration |

The portable flow rolls forward on each runtime that runs it. Your step code is off the replay path. A
backward-compatible change thus needs only a new deploy. If old instances must never run new code, give
the new version a separate instance-id space. Put a version token in the `DeterministicInstanceId`
prefix. Then drain the old instances. For the procedure, see
[Evolve a running flow](../how-to/evolve-a-running-flow.md).

## Step failure, retry, and poison

This section gives the result when a governed step of the portable flow throws an exception. The Zeebe
column gives the native BPMN flow, because Zeebe has no portable flow. On InProc, Durable Task, Temporal,
and Elsa, the default is **park-before-shred**: the framework parks the instance after a bounded retry.
A transient failure cannot destroy the sealed journal. Restate and Zeebe are different. The table and
the caution below give their behavior.

`WorkflowStepOptions` sets the retry. It holds the maximum number of attempts, the backoff, the timeout
for each step, and the predicate for a terminal exception (`IsTerminal`). The InProc and Elsa drivers
apply all of these options. Durable Task and Temporal map the attempts and the backoff to the activity
retry policy of the runtime. Temporal also maps the step timeout. Neither of these two maps `IsTerminal`.
The Restate sidecar and the Zeebe host do not use `WorkflowStepOptions`. The InProc, Durable Task,
Temporal, and Elsa drivers use one park path (`GovernedTermination.QuarantineAsync`).

The failure path is separate from the erasure path. On the four drivers that park, the failure path has
these stages:

1. If a step fails, the framework **retries** it, up to the bound.
2. When the attempts are used, or when the failure is terminal, the framework **parks** the instance.
3. A parked instance keeps its key. The framework records the key in the held registry. It fires
   `OnRetentionHeld`. It does *not* crypto-shred the instance.
4. The framework cannot resume a parked instance. The held registry records it as `HeldKind.Parked`. The
   held re-drive skips it. To end it, terminate it intentionally. The termination then shreds it.

In the portable flow, the framework destroys the key only on an intentional termination. An intentional
termination is a natural completion, or an erasure or force-terminate through the coordinator. The
failure path never destroys the key. For a native flow, see
[Failure in a native flow](#failure-in-a-native-flow).

| Behavior | InProc | Durable Task | Temporal | Elsa | Restate | Zeebe |
|---|---|---|---|---|---|---|
| **Retry** | driver loop (bounded exponential backoff) | activity `RetryPolicy` (`TaskOptions`) | activity `RetryPolicy` | driver loop | Restate retries the failed `ctx.run` (see the caution below) | broker job retries. Each failure removes one retry. |
| **When the retries are used** | park (key kept, held) | park (quarantine activity) | park (quarantine activity) | park (key kept, held) | no park path (see the caution below) | broker incident (key kept) |
| **Default** | 3 attempts, 1s → 2s backoff | ← same | ← same | ← same | the retry policy of the Restate server. The sidecar sets no bound. | BPMN task `retries`, then incident |
| **Settings for each binding** | `WorkflowStepOptions` on the driver | `WorkflowStepOptions` on the gateway (`stepOptions`) | ← same | `WorkflowStepOptions` on the activity | none in the sidecar | BPMN `retries` attribute |
| **`StepTimeout`** | the driver stops waiting for the step | the activity stops waiting for the step | activity start-to-close timeout | the driver stops waiting for the step | not used. The sidecar has one HTTP timeout for all steps (`STEP_TIMEOUT_SECS`, default 60 s). | job timeout of the step worker (`options` of `OpenStepWorker`) |

Earlier versions had two destructive defaults. The current versions remove them:

- Durable Task and Elsa did a crypto-shred of the instance key on the **first** failure. A transient
  database fault thus erased the flow permanently.
- Temporal had no retry policy. The server default thus retried a failed step **forever, with no
  signal**.

Durable Task, Elsa, and Temporal now park the instance after a bounded retry.

> [!CAUTION]
> Configure external alerts for stuck instances on Restate. When a step throws, the .NET step host
> returns an HTTP error to the sidecar. The `ctx.run` of the step then fails, and the Restate runtime
> retries it under its own retry policy. The sidecar sets no bound on this retry. It also does not drive
> the park path. A poison step on Restate thus does not park. It retries until the retry policy of the
> Restate server stops it. A bound on the sidecar retry and park-before-shred on the sidecar are a
> tracked follow-up.

### Options for each binding on the replay runtimes

On Durable Task and Temporal, the SDK constructs the orchestration or workflow on the replay path, so it
cannot take options from the host. Give the options to the gateway instead:
`new TemporalWorkflowGateway(client, taskQueue, stepOptions: options)` or
`new DurableTaskWorkflowGateway(client, stepOptions: options)`. The gateway puts them in the input of the
instance (`StepPolicy`). Each instance thus keeps the options it started with, on every replay and
across `Loop` (continue-as-new). An instance that started before this change has no options in its input
and uses `WorkflowStepOptions.Default`.

`IsTerminal` is code, not data, so it does not go in the input. On these two runtimes, each step failure
retries up to `MaxAttempts`.

### Step timeout

A step that runs longer than `StepTimeout` fails with a `TimeoutException`. The failure retries like any
other failure, and the instance parks when the attempts are used. SoEx has no cancellation, so the
framework cannot stop the step. On InProc, Elsa and Durable Task, the framework stops waiting for it, and
the step can still complete its effect after the retry started. Make a slow step idempotent, or wire an
idempotency store. Set `StepTimeout` to `null` for no limit.

### Failure in a native flow

In a native flow, you set the retry of your own activities. The termination hook sets what happens when
the flow fails:

- On Durable Task and Temporal, the termination hook also runs when the flow fails or is cancelled. A
  failed native instance is thus crypto-shredded, not parked.
- On Elsa, `GovernedTerminationActivity` is the last step of the flow. A faulted flow does not get to
  it, so the key stays. A later erasure request for the subject, or `ErasureCoordinator.SweepAsync`,
  closes the instance.
- On Zeebe, the broker job retries apply. When they are used, the broker raises an incident and the key
  stays.

## Verifying locally

The tests run each runtime against the real runtime. Full verification thus needs each runtime to be
available. A test run always reports its true coverage. The suite has these sets:

- **The hermetic set.** A plain run executes this set. It uses InProc, the in-memory stores, the
  time-skipping environment of Temporal, and Elsa with its in-memory provider. It needs no
  infrastructure. On a bare machine, it passes with zero skipped cases.
- **The hermetic Tier-2 set.** These tests use SQLite files, for example Elsa on SQLite, or the Temporal
  time-skipping server. They need no infrastructure. They are opt-in. Select them with the category
  `Tier2Hermetic`.
- **The runtime-bound set.** Each test that needs a real runtime is opt-in. Select these tests by
  category. The filter of a run thus states which runtimes the run covers.

If a selected test cannot reach its runtime, the test fails. It does not skip. Each test is thus in one
of two states:

- The run did not select the test. The test is absent from the results.
- The run selected the test. The test passed or failed against a live runtime.

A failed build of the Restate sidecar is also a hard failure. A sidecar that is present but broken
certifies nothing.

Before you select the runtime-bound tests, start the runtimes that they use:

- Temporal, on port 7233.
- The Durable Task Scheduler (DTS) emulator, on port 8080.
- restate-server, on ports 8088 (ingress) and 9070 (admin). The Restate tests also need `cargo` to build
  the sidecar.
- Camunda 8 / Zeebe, on ports 26500 (gRPC) and 8090 (REST).
- OpenBao, on port 8200, for the key-store tests.

The RavenDB tests use an embedded RavenDB server. They need the RavenDB.Embedded server binaries on the
machine. `examples/dev/piimaker.sh provision-only` starts these runtimes in Docker.

For the full setup and for the timing traps that can give false results, see
[Verify it yourself](../how-to/verify-it-yourself.md).

## See also

- [Triggering reference](triggering.md) — the gateway, the sealer, and the id types.
- [Author a native flow](../how-to/author-a-native-flow.md) — the procedure for each runtime.
- [Versioning and evolution](../explanation/versioning-and-evolution.md) — the reasons for the
  in-flight evolution summary above.
