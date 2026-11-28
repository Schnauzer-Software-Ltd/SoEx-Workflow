> [!IMPORTANT]
> This file was LLM generated and is pending editing by the project maintainer.

# Reference: erasure API

The erasure API contains the types that run a "forget subject S" request. It also contains the
maintenance passes that close gaps over time. Namespace: `SoEx.Workflow`. For the procedures, see
[Run erasure maintenance](../how-to/run-erasure-maintenance.md).

## `ErasureCoordinator`

`ErasureCoordinator` runs erasure requests and the maintenance passes.

```csharp
public ErasureCoordinator(
    ISubjectIndex index,
    StatutoryDeadlineClock clock,
    ErasurePlanner planner,
    TerminationCoordinator termination,
    ErasureReporter reporter,
    IEnumerableInstanceKeyStore? liveInstances = null,
    TimeProvider? time = null,
    IHeldInstanceRegistry? heldRegistry = null,
    IErasureRequestRegistry? requestRegistry = null,
    WorkflowMetrics? metrics = null,
    IInstanceLeaseRegistry? leases = null);
```

| Member | Description |
|---|---|
| `Task<ErasureResult> EraseAsync(ErasureRequest request, Func<string, ErasureTarget?> resolve)` | Runs a request from start to end. It finds the instances in the index. It makes a decision for each instance. It drives each termination to crypto-shred or to quarantine. Then it makes a report. `resolve` maps an instance id to its `ErasureTarget`. `resolve` returns `null` for an id that it cannot resolve. |
| `Task<ErasureResult> EraseInstancesAsync(ErasureRequest request, IReadOnlyList<string> instanceIds, Func<string, ErasureTarget?> resolve)` | Erases a set of instance ids that is already resolved. The drain uses it. It makes the same decision for each instance as `EraseAsync`. It records the open request in the same way as `EraseAsync`. |
| `Task<SweepReport> SweepAsync(TimeSpan olderThan, Func<string, ErasureTarget?> resolve, int? maxInstances = null, CancellationToken cancellationToken = default)` | The backstop that runs without a request. It force-terminates each expired live instance. An instance with a lease in `leases` expires when its lease ends. An instance with no lease expires when its key is older than `olderThan`. The pass also removes each lease that has no key. `maxInstances` limits the number of expired instances in one pass. The next pass gets the remainder. `null` sets no limit. Requires an `IEnumerableInstanceKeyStore`. |
| `Task<ReDriveReport> ReDriveHeldAsync(Func<string, ErasureTarget?> resolve)` | One pass over the retention holds. It tries their extraction again. The framework cannot resume a parked instance (`HeldKind.Parked`). The pass skips each parked instance and counts it in `ReDriveReport.Parked`. Requires an `IHeldInstanceRegistry`. |
| `Task<DeadlineReviewReport> ReviewDeadlinesAsync(TimeSpan escalateWithin, Func<string, ErasureTarget?> resolve, Func<DeadlineEscalation, Task>? onEscalate = null)` | One pass over the open requests whose statutory window closes soon. It force-terminates each instance that would breach the deadline. Requires an `IErasureRequestRegistry` and an `IEnumerableInstanceKeyStore`. |

## Request and result types

```csharp
public sealed record ErasureRequest(string RequestId, DateTimeOffset ReceivedAt, IReadOnlyList<string> Subjects)
{
    public static ErasureRequest For(string requestId, DateTimeOffset receivedAt, params string[] subjects);
}

public sealed record ErasureTarget(
    string InstanceId,
    IErasureEvent Contracts,
    IdempotencyKey IdempotencyKey,
    TimeSpan? MaxRemainingDuration);   // null = unbounded → force-terminate

public sealed record InstanceErasureOutcome(string InstanceId, ErasureAction Action, ErasureState State);

public sealed record ErasureResult(
    ErasureRequest Request,
    DeadlineStatus Deadline,
    ErasureReport Report,
    IReadOnlyList<InstanceErasureOutcome> Outcomes);

public sealed record SweepReport(IReadOnlyList<InstanceErasureOutcome> Outcomes, int LeasesPruned = 0)
{
    public int Swept { get; }   // Outcomes where State == Complete
    public int Held  { get; }   // Outcomes where State == Held
}
```

- `ErasureRequest.ReceivedAt` is the start time of the statutory clock.
- `SweepReport.LeasesPruned` is the number of leases that the pass removed. The instance of each such
  lease has no key.
- `ErasureAction` has two values:
  - `CompleteNaturally`: the instance is bounded. It erases itself before the deadline.
  - `ForceTerminate`.
- `ErasureState` has four values:
  - `Requested`: the coordinator cannot resolve the instance yet. The instance keeps its key for a later
    pass.
  - `InProgress`.
  - `Complete`: a clean shred.
  - `Held`: the extraction failed. The instance is in quarantine.
- `DeadlineStatus.EscalateBreachRisk` marks a request that can miss its statutory deadline.

## Collaborators

| Type | Constructor |
|---|---|
| `StatutoryDeadlineClock` | `(IDeadlinePolicy? policy = null, TimeSpan? escalateWithin = null, TimeProvider? time = null)`. If `policy` is null, the clock uses a conservative default window of 7 days (`ConservativeDefaultWindow`). `escalateWithin` is 1 day by default. |
| `ErasurePlanner` | `(TimeProvider? time = null)` |
| `ErasureReporter` | `()` |
| `TerminationCoordinator` | `(IInstanceKeyStore keys, ISubjectIndex index, int maxRetainingAttempts = 3, Func<int, Task>? backoffDelay = null, IHeldInstanceRegistry? heldRegistry = null, ISubjectMatcher? matcher = null, WorkflowMetrics? metrics = null, IErasureTombstone? tombstone = null, IInstanceLeaseRegistry? leases = null)`. With `leases`, a termination removes the lease of the instance immediately before it destroys the key. |

## `ErasureSweepLoop`

`ErasureSweepLoop` runs `SweepAsync` on a timer.

```csharp
public ErasureSweepLoop(
    ErasureCoordinator coordinator,
    TimeSpan olderThan,
    Func<string, ErasureTarget?> resolve,
    TimeProvider? time = null);

public Task RunAsync(
    TimeSpan interval,
    Func<SweepReport, Task>? onPass = null,
    Func<Exception, LoopPassHealth, Task>? onError = null,
    int? maxInstancesPerPass = null,
    CancellationToken cancellation = default);
```

> `olderThan` applies to an instance with no lease. For such an instance, `olderThan` is an age limit.
> The sweep does not examine if the instance is live. Give your instances
> [leases](../how-to/run-erasure-maintenance.md#give-each-instance-a-lease), or set `olderThan` to a
> value that is longer than your longest valid flow.

## Maintenance runner

The built-in runner drives four passes on separate schedules:

- the drain
- the sweep
- the re-drive of held instances
- the deadline review.

`utility` is a `WorkflowUtility` (`SoEx.Method.Workflow`). `WorkflowUtility` is the consumer-side
component that owns the durable stores and the maintenance passes. It has two faces:

- `SoEx.Method.Workflow.SubSystem.IWorkflowUtility`: a Manager calls it through a proxy.
- `SoEx.Method.Workflow.External.IWorkflowUtility`: the host calls it through a SoEx client.

In a deployment, SoEx hosts `WorkflowUtility` as the entry point of a separate subsystem, with an
endpoint for each face. SoEx makes the utility from the `ServiceCollection` of that host. The stores
that you register there fill the constructor parameters. The PiiMaker example
(`examples/PiiMaker/Hosts/Common/MembershipSystem.cs`) shows this wiring. The runner takes the external
face:

```csharp
WorkflowMaintenance.RunAsync(utility, new WorkflowMaintenanceOptions { Enabled = true }, cancellationToken);
```

The runner runs in-process. It has no leader election. It calls the one-pass operations of the external
face: `DrainEraseRequestsAsync`, `SweepAbandonedAsync`, `ReDriveHeldAsync`, and `ReviewDeadlinesAsync`.

The production pattern is a dedicated scheduler that calls these methods. Each utility operation calls
the matching `ErasureCoordinator` method. The drain calls `EraseInstancesAsync` for each admitted
request.

For each call, the utility makes an `ErasureCoordinator` with a `StatutoryDeadlineClock` that has no
policy. Thus each request gets the default window of 7 days. The utility resolves each instance with
`MaxRemainingDuration: null`. Thus each pass force-terminates each instance that it can resolve.

## Maintenance state logs

The passes keep durable state in these logs. The utility and the coordinator have no default log. You
must wire each log. In-memory implementations are in `SoEx.Workflow.Runtime.InMemory`. RavenDB and
EF Core implementations are also shipped. If a log is not wired, the pass that needs it throws
`InvalidOperationException`. One exception applies: with no `IErasureRequestRegistry`, the utility
`ReviewDeadlinesAsync` returns 0.

| Log | Written by | Holds |
|---|---|---|
| `IHeldInstanceRegistry` | the termination | the instances that the termination put in quarantine |
| `IErasureRequestRegistry` | `EraseAsync` and `EraseInstancesAsync` (thus the drain) | the open erasure requests. The log stores each subject as a one-way `ISubjectProtector` token only. The log keeps no recoverable plaintext at rest. |
| `IPendingErasureRequests` | `RequestEraseAsync` | the admitted requests that the drain has not processed. This log is the durable intake of the asynchronous front door. |

## Multiple managers on one utility

Many Managers (different entrypoints) can share one `WorkflowUtility`. Each Manager has a separate
`IErasureEvent`. Thus the utility needs a route from each instance to the contract of its Manager. Give
the `resolveErasureFor` parameter of the utility a router for each instance. `ErasureRouting`
(`SoEx.Method.Workflow`) makes a router from the prefix of the instance id:

```csharp
Func<string, IErasureEvent?> routing = ErasureRouting.ByPrefix(new Dictionary<string, IErasureEvent>
{
    ["onboarding"] = onboardingErasure,   // instance ids minted as "onboarding-…"
    ["billing"]    = billingErasure,       // "billing-…"
});
var utility = new WorkflowUtility(seam, keys, index, resolveErasureFor: routing, pending: pending);
```

The [multi-manager example](../../examples/MultiManager) makes the utility with `new`, as above. With a
router, the utility does not need a SoEx proxy to find the contracts. Without a router, the utility gets
the contract from `SoEx.Proxy.ForService<IErasureEvent>()`. That call works only when SoEx hosts the
utility.

- `PrefixOf(instanceId)` reads the flow prefix of an id.
- `DeterministicInstanceId` mints ids in the form `{prefix}-{hex}`.
- An unknown prefix routes to `null`. The coordinator then reports a not-erased outcome. It does not
  shred with the wrong contract.
- If you do not set the router, the utility uses the single-Manager behavior. It uses the one
  `IErasureEvent` client of the SoEx container for each instance.

The drain terminates each instance synchronously. It calls the `IErasureEvent` of the Manager that owns
that instance.

> [!WARNING]
> **In production, map each deployed flow in the routing map.** If the prefix of an instance is not in
> the map, the coordinator reports the instance as unresolved. The instance stays un-erased. The
> framework keeps its key. Thus a missing entry keeps a subject unforgotten, and no error occurs.
> Update the map when you deploy Managers. Monitor for unresolved outcomes.
>
> Give each Manager a namespace for its flow prefixes, for example `membership.onboard` and
> `billing.invoice`. Then two Managers cannot mint the same instance id into the shared stores. The
> per-instance AAD binds only the instance id. Thus it does not protect two instances that have the same
> id. These instances share one key, and the router sends their erasure to one Manager only. Design your
> prefixes so that a collision cannot occur.

## Right-to-erasure: admit and drain

Erasure is a durable pair of operations on the external face: admit and drain. Erasure has no
synchronous variant.

| Member | Description |
|---|---|
| `Task<string> RequestEraseAsync(string subject)` | Uses the index to find the instances of the subject immediately. It admits those PII-free instance ids to the `IPendingErasureRequests` store with a PII-free request id. Then it returns immediately. The drain does the shred. The method is idempotent for each subject: the request id comes from the subject, and a new admit replaces a pending request with the same id. Throws `InvalidOperationException` if no `IPendingErasureRequests` store is wired. |
| `Task<long> DrainEraseRequestsAsync()` | One pass. It drives each admitted instance to crypto-shred through the termination of the Manager that owns it. Each termination is a synchronous call. Then the pass marks the request drained. Returns the number of drained requests. An instance that the pass cannot erase goes to the open-request registry, if one is wired. It is one of the maintenance passes. When you enable the built-in runner, it runs the drain by default. The host sets the schedule. Throws `InvalidOperationException` if no `IPendingErasureRequests` store is wired. |

### Backlog monitoring

`IPendingErasureRequests.Backlog()` returns a `PendingBacklog(int Count, DateTimeOffset? OldestReceivedAt)`:

- `Count` is the number of admitted requests that are not drained.
- `OldestReceivedAt` is the oldest admit time. It is `null` when the store is empty.

Use `Backlog()` for monitoring. The admit path does not use it. Compare the age of the oldest request
with your statutory window. Then you can send an alert before an unscheduled or stopped drain breaches a
deadline.

### Facts about the admit

The request intake is asynchronous. The shred is the synchronous call that
[Why the sequence runs synchronously](../explanation/crypto-shred-and-erasure.md) describes. These facts
apply to the admit:

- The admit stores PII-free instance ids. It does not store the subject. Thus a durable pending store
  holds no recoverable subject at rest.
- If a request is lost before the drain, the start of erasure is late. The sweep is the backstop for
  this case. The deadline review reads only the open-request registry. A request that the drain did not
  process is not in that registry.
- The admit does not include an instance that starts for the subject after the admit. The sweep and a
  new request for the subject are the backstops for this instance.
- A durable `IPendingErasureRequests` keeps the admit after a crash before the drain
  (accept-before-acknowledge).
- The durable pending store is the same store as the erasure-request registry.
  `RavenDbErasureRequestRegistry` and `EfCoreErasureRequestRegistry` implement both interfaces. One
  connection serves the open-request registry and the pending intake.

### Subject protection in the registry

The durable `IErasureRequestRegistry` implementations require an `ISubjectProtector`. The durable
[subject index](../how-to/make-crypto-shred-durable.md) uses the same `ISubjectProtector`. The registry
persists the subjects of a request as the one-way token of the protector only. Thus no recoverable
subject of a person who requests erasure is at rest. The deadline review routes by instance id. It does
not need the plaintext.
