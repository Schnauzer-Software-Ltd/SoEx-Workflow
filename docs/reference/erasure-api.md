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
    IInstanceLeaseRegistry? leases = null,
    Action<ErasureFailure>? onFailure = null);
```

Each pass drives its instances one at a time. A failure on one instance stays with that instance:

- An exception from `resolve`, from a store, or from the transport to a Manager does not stop the pass. The
  instance gets the state `Failed`. It keeps its key, and the next pass tries it again.
- The coordinator gives the failure to `onFailure` as an `ErasureFailure(InstanceId, Stage, Error)`.
  `Stage` is the name of the pass: `erase`, `sweep`, `held-redrive`, or `deadline-review`. The
  `soex.workflow.erasure.failures` metric counts it with the same `stage` tag.
- The pass continues with the next instance. Thus one Manager that is down does not stop the erasure of the
  instances of another Manager.
- A cancellation of the pass itself (the `cancellationToken` of `SweepAsync`) still stops the pass.

| Member | Description |
|---|---|
| `Task<ErasureResult> EraseAsync(ErasureRequest request, Func<string, ErasureTarget?> resolve)` | Runs a request from start to end. It finds the instances in the index. It makes a decision for each instance. It drives each termination to crypto-shred or to quarantine. Then it makes a report. `resolve` maps an instance id to its `ErasureTarget`. `resolve` returns `null` for an id that it cannot resolve. |
| `Task<ErasureResult> EraseInstancesAsync(ErasureRequest request, IReadOnlyList<string> instanceIds, Func<string, ErasureTarget?> resolve)` | Erases a set of instance ids that is already resolved. The drain uses it. It makes the same decision for each instance as `EraseAsync`. It records the open request in the same way as `EraseAsync`. |
| `Task<SweepReport> SweepAsync(TimeSpan olderThan, Func<string, ErasureTarget?> resolve, int? maxInstances = null, CancellationToken cancellationToken = default)` | The backstop that runs without a request. It force-terminates each expired live instance. An instance with a lease in `leases` expires when its lease ends. An instance with no lease expires when its key is older than `olderThan`. The pass also removes each lease that has no key. It removes such a lease only if the instance still has no key and the lease did not change since the start of the pass (`IInstanceLeaseRegistry.ForgetIfUnchanged`). Thus a new instance with the same id keeps its lease. `maxInstances` limits the number of expired instances in one pass. The next pass gets the remainder. `null` sets no limit. Requires an `IEnumerableInstanceKeyStore`. |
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
    public int Swept  { get; }   // Outcomes where State == Complete
    public int Held   { get; }   // Outcomes where State == Held
    public int Failed { get; }   // Outcomes where State == Failed
}

// A failure that the erasure machinery contained. Stage: OnRetentionHeld, OnTerminated, lease-renew, erase, sweep,
// held-redrive, or deadline-review.
public sealed record ErasureFailure(string InstanceId, string Stage, Exception Error);
```

`ReDriveReport` and `DeadlineReviewReport` also have a `Failed` count.

- `ErasureRequest.ReceivedAt` is the start time of the statutory clock.
- `SweepReport.LeasesPruned` is the number of leases that the pass removed. The instance of each such
  lease has no key.
- `ErasureAction` has two values:
  - `CompleteNaturally`: the instance is bounded. It erases itself before the deadline.
  - `ForceTerminate`.
- `ErasureState` has five values:
  - `Requested`: the coordinator cannot resolve the instance yet. The instance keeps its key for a later
    pass.
  - `InProgress`.
  - `Complete`: a clean shred.
  - `Held`: the extraction failed. The instance is in quarantine.
  - `Failed`: the pass could not drive the instance (a store fault, or a Manager that does not answer). The
    instance keeps its key for a later pass.
- `DeadlineStatus.EscalateBreachRisk` marks a request that can miss its statutory deadline.

## Collaborators

| Type | Constructor |
|---|---|
| `StatutoryDeadlineClock` | `(IDeadlinePolicy? policy = null, TimeSpan? escalateWithin = null, TimeProvider? time = null)`. If `policy` is null, the clock uses a conservative default window of 7 days (`ConservativeDefaultWindow`). `escalateWithin` is 1 day by default. |
| `ErasurePlanner` | `(TimeProvider? time = null)` |
| `ErasureReporter` | `()` |
| `TerminationCoordinator` | `(IInstanceKeyStore keys, ISubjectIndex index, int maxRetainingAttempts = 3, Func<int, Task>? backoffDelay = null, IHeldInstanceRegistry? heldRegistry = null, ISubjectMatcher? matcher = null, WorkflowMetrics? metrics = null, IErasureTombstone? tombstone = null, IInstanceLeaseRegistry? leases = null, Action<ErasureFailure>? onFailure = null)`. With `leases`, a termination removes the lease of the instance immediately before it destroys the key. `onFailure` receives a failure of `OnTerminated` or `OnRetentionHeld`; see [when a hook fails](erasure-events.md#when-a-hook-fails). |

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
Each operation returns a `MaintenanceOutcome(long Processed, long Failed)`. `Failed` is the number of
instances that the pass could not drive. The runner puts it in `LoopPassHealth.FailedInstances`.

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

## One utility for each Manager

Give each Manager its own `WorkflowUtility`, in its own workflow subsystem. This is the default shape.

- The utility has one `IErasureEvent` client in its SoEx container. It gets that client from
  `SoEx.Proxy.ForService<IErasureEvent>()`. You do not supply a router, and you do not declare a contract
  on the flows. You can declare `IErasureEvent` on every flow with `Connect<IErasureEvent>`. The result is
  the same. See [Declare the erasure contract on each flow](#declare-the-erasure-contract-on-each-flow).
- Each utility has its own key store, subject index and maintenance logs. A Manager can reach only its own
  flows. Another Manager cannot start, raise or read subjects in them.
- Set the sweep threshold and the deadline window for the flows of that Manager only.
- You can upgrade, drain or stop one utility. The other Managers are not affected.

### Erase a subject across Managers

A right-to-erasure request must reach every utility. Your ingress calls `RequestEraseAsync(subject)` on
the `External.IWorkflowUtility` of each utility. Send the request to all utilities. You do not need to
know which Managers hold the subject:

- A utility looks for the subject in its own index. It calls its Manager only for the instances that it
  finds.
- If a utility has no instance for the subject, its drain calls no Manager. The utility records a pending
  request with no instance ids. The next drain marks it as drained. The record holds a hash of the
  subject, not the subject.

## Share one utility between Managers (advanced)

Many Managers can share one `WorkflowUtility`. Use this shape only if all the Managers are in one trust
boundary and one data-residency boundary. The Managers then share these items:

- the key store and the subject index
- the sweep threshold. It must be longer than the longest legitimate flow of all the Managers.
- the deadline window and the maintenance cadence
- the availability and the version of the utility

The utility does not check which Manager calls it. A Manager can start, raise or read subjects in the
flows of another Manager.

> [!WARNING]
> **Always declare the erasure contract on each flow when Managers share a utility.** If no flow declares a
> contract, the utility sends the erasure of every instance to the one `IErasureEvent` client of its
> container. A Manager then gets the erasure calls for the instances of another Manager. No error occurs.

### Give each Manager its own erasure contract

SoEx binds one channel for each contract type. Thus each Manager declares its own erasure contract. The
contract has the same name in the namespace of the Manager. It inherits `IErasureEvent` and adds no
members:

```csharp
namespace Membership.Onboarding;
public interface IErasureEvent : SoEx.Workflow.IErasureEvent;

namespace Membership.Billing;
public interface IErasureEvent : SoEx.Workflow.IErasureEvent;
```

Declare the contract at namespace level. A nested contract type is not a valid SoEx address.

When the host starts, declare each contract in two places:

- as an endpoint of the Manager subsystem, next to the other contracts of the Manager:
  `new InProcBinding<Onboarding.IErasureEvent>("onboarding")`
- as a system client: `new Topology.Client<Onboarding.IErasureEvent> { SubSystem = "onboarding", ... }`

The utility code knows only `SoEx.Workflow.IErasureEvent`. The composition root of the workflow host knows
the contract of each Manager. The workflow host already references the contracts of each Manager, because
it runs the steps of each Manager.

This wiring is tested with the SoEx InProc, gRPC and NATS transports. The tests use one Manager subsystem for
each Manager and one utility subsystem.

### Declare the erasure contract on each flow

Connect each flow with `WorkflowSeam.Connect<TErasure>`. `TErasure` is the erasure contract of the Manager
that owns the flow:

```csharp
seam.Connect<Membership.Onboarding.IErasureEvent>("membership.onboard", onboardGateway, onboardSealer, serializer);
seam.Connect<Membership.Billing.IErasureEvent>("billing.invoice", billingGateway, billingSealer, serializer);

var utility = new WorkflowUtility(seam, keys, index, pending: pending);
```

The utility reads the prefix of each instance id. The prefix is the flow key. The utility sends the
erasure of the instance to the contract of that flow. It resolves the proxy of the contract in its own
request. Thus you write no router.

- Declare the same contract on every flow of one Manager.
- The prefix of an instance id must be the flow key. `DeterministicInstanceId.For(flowKey, ...)` and
  `DeterministicInstanceId.Keyed(secret, flowKey, ...)` mint ids in the form `{flowKey}-{hex}`.
- An instance whose prefix is not a connected flow has no owner. The coordinator reports a not-erased
  outcome. It does not shred with the wrong contract.

The seam has a guard. Either every flow declares an erasure contract, or no flow declares one. If you
connect a flow without a contract and another flow with a contract, `Connect` throws
`InvalidOperationException`. A mix would leave the owner of the undeclared flow unknown.

### Use a router instead

You can give the `resolveErasureFor` parameter of the utility a router instead. Do not use a router and
declared contracts together: the first erasure pass then throws `InvalidOperationException`.

The router reads the prefix of the instance id with `ErasureRouting.PrefixOf`. It returns the proxy of the
Manager that owns the prefix. Resolve the proxy inside the router. `SoEx.Proxy.ForService` resolves from
the scope of the current request of the utility. That scope does not exist when you build the utility.

```csharp
static IErasureEvent? RouteToOwner(string instanceId) => ErasureRouting.PrefixOf(instanceId) switch
{
    "membership.onboard" => SoEx.Proxy.ForService<Membership.Onboarding.IErasureEvent>(),
    "billing.invoice"    => SoEx.Proxy.ForService<Membership.Billing.IErasureEvent>(),
    _                    => null,
};

var utility = new WorkflowUtility(seam, keys, index, resolveErasureFor: RouteToOwner, pending: pending);
```

`ErasureRouting.ByPrefix` makes a router from a map of contract objects. Use it when you already have the
objects, for example in one process without SoEx hosting. The
[multi-manager example](../../examples/MultiManager) does this. An unknown prefix routes to `null`.

The drain terminates each instance synchronously. It calls the `IErasureEvent` of the Manager that owns
that instance.

> [!WARNING]
> **In production, connect or route each deployed flow.** If the prefix of an instance is not a connected
> flow (or is not in the router), the coordinator reports the instance as unresolved. The instance stays
> un-erased. The framework keeps its key. Thus a missing flow keeps a subject unforgotten, and no error
> occurs. Update the wiring when you deploy Managers. Monitor for unresolved outcomes.
>
> Give each Manager a namespace for its flow prefixes, for example `membership.onboard` and
> `billing.invoice`. Then two Managers cannot mint the same instance id into the shared stores. The
> per-instance AAD binds only the instance id. Thus it does not protect two instances that have the same
> id. These instances share one key, and the router sends their erasure to one Manager only. Design your
> prefixes so that a collision cannot occur.

## Utility settings

The last constructor parameter of `WorkflowUtility` is `WorkflowUtilityOptions? options`. When SoEx hosts
the utility, register a `WorkflowUtilityOptions` in the `ServiceCollection` of the utility. Give the utility
the same values that you give the governed step and the termination of the host. Each setting is optional:

| Setting | Use |
|---|---|
| `DeadlinePolicy` | The statutory window of each erasure request. With no policy, the utility uses the 7-day fallback of `StatutoryDeadlineClock`, and each report sets `UsingDefaultPolicy`. Supply the policy of your jurisdiction. |
| `EscalateWithin` | How close to its deadline an open request escalates. The default is 1 day. |
| `Time` | The clock for the receipt time, the deadline, the lease expiry and the sweep age. The default is the system clock. |
| `Tombstone` | Records each erased instance. Give the same `IErasureTombstone` to the `WorkflowSealer` of each flow, so that a later raise with data for an erased instance gets `InstanceNotFound`. |
| `Metrics` | The `WorkflowMetrics`, including `soex.workflow.erasure.failures`. |
| `OnFailure` | Gets each failure that a pass contained to one instance. |
| `MaxRetainingAttempts`, `RetainingBackoff` | How many times one termination tries `OnRetaining` before it holds the instance (default 3), and the wait before each retry. |

`WorkflowSeam.Connect` and `Connect<TErasure>` take an optional `maxRemainingDuration`: the longest time
that an instance of the flow can still run. If an instance can end before the deadline of a request, the
drain lets it complete naturally (`ErasureAction.CompleteNaturally`), and the request stays open in the
open-request registry until the instance ends. With no value, the drain terminates the instance.

```csharp
seam.Connect("onboard", gateway, sealer, serializer, maxRemainingDuration: TimeSpan.FromDays(2));
var utility = new WorkflowUtility(seam, keys, index, requestRegistry: requests, pending: pending,
    options: new WorkflowUtilityOptions { DeadlinePolicy = policy, Tombstone = tombstone, Metrics = metrics });
```

## Right-to-erasure: admit and drain

Erasure is a durable pair of operations on the external face: admit and drain. Erasure has no
synchronous variant.

| Member | Description |
|---|---|
| `Task<string> RequestEraseAsync(string subject)` | Uses the index to find the instances of the subject immediately. It admits those PII-free instance ids to the `IPendingErasureRequests` store with a PII-free request id. Then it returns immediately. The drain does the shred. The method is idempotent for each subject: the request id comes from the subject, and a new admit replaces a pending request with the same id. A new admit keeps the receipt time of the pending request, so the statutory clock runs from the first request. Throws `InvalidOperationException` if no `IPendingErasureRequests` store is wired. |
| `Task<MaintenanceOutcome> DrainEraseRequestsAsync()` | One pass. It drives each admitted instance to crypto-shred through the termination of the Manager that owns it. Each termination is a synchronous call. The pass marks a request drained only when each of its instances has a final state: shredded, held for retention, or left to complete naturally. If an instance failed or has no owner that the utility can resolve, the request stays pending with only those instances, and the next drain tries them again. `Processed` is the number of drained requests. `Failed` is the number of instances that failed. An instance that the pass cannot erase goes to the open-request registry, if one is wired. It is one of the maintenance passes. When you enable the built-in runner, it runs the drain by default. The host sets the schedule. Throws `InvalidOperationException` if no `IPendingErasureRequests` store is wired. |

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
