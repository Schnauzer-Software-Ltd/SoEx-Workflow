> [!IMPORTANT]
> This file was LLM generated and is pending editing by the project maintainer.

# How to run erasure maintenance

Erasure maintenance completes the remaining erasures. The termination hook crypto-shreds an instance on
its normal paths: completion, timeout, and compensation. Maintenance handles these other instances:

- **Abandoned instances.** The termination hook of these instances did not run. Two causes are a hard
  worker death at the instant of termination, and an admin `terminate` or `purge` that skips flow code.
- **Held erasures.** The extraction failed. The erasure went to held state.
- **Erasures with a deadline.** These erasures must complete before a statutory deadline.

Three backstop passes handle these instances over time. A fourth pass, the drain, does the crypto-shred
for each filed erasure request. This guide shows how to run the four passes.

> For a description of each pass and the full API, see the
> [erasure API reference](../reference/erasure-api.md).

## The four passes

Each pass has a one-pass call on two surfaces:

- `ErasureCoordinator` (`SoEx.Workflow`) is the core type. Its calls take a `resolve` function and return
  a report.
- The external face of the workflow utility (`SoEx.Method.Workflow.External.IWorkflowUtility`) wraps the
  coordinator. Its calls take the ages in seconds and return a `MaintenanceOutcome(Processed, Failed)`.
  The built-in runner and a dedicated scheduler call this surface.

`Failed` is the number of instances that the pass could not drive, for example because a store did not
answer or the host of a Manager was down. Each such instance keeps its key, and the next pass tries it
again. The pass still does its work on the other instances. Alert on a `Failed` count that stays above
zero. `Processed` is different for each call:

- `DrainEraseRequestsAsync`: the number of requests that it drained. A request with a failed or unresolved
  instance stays pending for the next drain.
- `SweepAbandonedAsync`: the number of expired instances that it found. This number includes the
  instances that went to held state, the instances that failed, and the instances that it could not
  resolve.
- `ReDriveHeldAsync`: the number of held instances that completed a clean termination.
- `ReviewDeadlinesAsync`: the number of instances that it force-terminated.

| Pass | Closes | `ErasureCoordinator` call | Utility call |
|---|---|---|---|
| Drain | Filed erasure requests that wait for their crypto-shred. | `EraseInstancesAsync(request, instanceIds, resolve)`, one call for each admitted request | `DrainEraseRequestsAsync()` |
| Sweep abandoned | Expired live instances. These are instances that stopped before their termination hook ran. The pass needs no erasure request. | `SweepAsync(olderThan, resolve)` | `SweepAbandonedAsync(olderThanSeconds)` |
| Re-drive held | Erasures in quarantine because `OnRetaining` failed after all retries. The pass skips parked instances (`HeldKind.Parked`). `ReDriveReport.Parked` gives their count. | `ReDriveHeldAsync(resolve)` | `ReDriveHeldAsync()` |
| Review deadlines | Instances of an open erasure request that are still live when the statutory window closes soon. These are instances left to complete naturally, held instances, and instances that the request could not resolve. | `ReviewDeadlinesAsync(escalateWithin, resolve)` | `ReviewDeadlinesAsync(escalateWithinSeconds)` |

A "forget subject S" request drives each indexed instance of that subject that has not terminated. A
filed request therefore completes the erasure of the data of that subject. The three backstop passes
handle the instances with no filed request.

## The sweep

The sweep enumerates the live key set. The live key set holds the keys that the framework has not
shredded. The sweep force-terminates each expired instance:

- An instance with a [lease](#give-each-instance-a-lease) expires when its lease ends.
- An instance with no lease expires when its key is older than `olderThan`.

`ErasureSweepLoop` runs `ErasureCoordinator.SweepAsync` on a timer. Use it when you host the sweep
without the built-in runner.

1. Create an `ErasureSweepLoop` with the coordinator, the `olderThan` age, and the resolver.
2. Call `RunAsync` with the interval and the cancellation token.

```csharp
// sweep every hour: expired leases, and unleased instances older than a day
await new ErasureSweepLoop(coordinator, olderThan: TimeSpan.FromDays(1), resolve)
    .RunAsync(interval: TimeSpan.FromHours(1), cancellation: stoppingToken);
```

> [!WARNING]
> Give your instances leases, or set `olderThan` longer than your longest flow. For an instance with no
> lease, `olderThan` is only an age threshold. The sweep does not check if the instance is alive. If an
> unleased flow runs longer than `olderThan`, the sweep terminates it as an abandoned instance.

The sweep also ends a parked instance. A failed step does not renew the lease, so a parked instance keeps
the lease of the last step that completed. When that lease ends, the sweep terminates the instance and
shreds its key. To keep a parked instance longer for an investigation, set `InstanceLeaseOptions.Idle`
longer than the time that the investigation needs. See
[Recover a held instance](operate-in-production.md#recover-a-held-instance).

The sweep needs an `IEnumerableInstanceKeyStore`. The bundled in-memory, OpenBao, and RavenDB key stores
all implement it. The sweep can run only on a key store that can enumerate its keys.

### Give each instance a lease

A lease sets the expiry of one instance. Each completed step renews the lease of its instance with the
idle time that the step declares. A flow in a 90-day wait keeps a 90-day lease. An abandoned short flow
expires after its short lease.

With `olderThan` alone, one age threshold applies to all instances. A deployment with short flows and
long waits must then set `olderThan` longer than the longest wait. An abandoned short flow then keeps
its key for the same long time.

1. Create one `IInstanceLeaseRegistry`.

   The step workers and the sweep must share it. Use the `Leases` face of `ErasureStores` or
   `RavenErasureStores`. For a single process, you can use `InMemoryInstanceLeaseRegistry`.

   > [!CAUTION]
   > `InMemoryInstanceLeaseRegistry` loses all leases when the process stops. After a restart, an
   > instance has no lease until its next step completes. The sweep then uses `olderThan` for it. A
   > flow that waits for longer than `olderThan` can thus be terminated while it is alive. With durable
   > runtimes or long waits, use a durable registry.
2. Give the registry to each `GovernedStep`, with the `InstanceLeaseOptions` of that binding.
3. Give the registry to each `GovernedTermination`.

   The termination then removes the lease of the instance.
4. Give the registry to the `ErasureCoordinator`, or to the `WorkflowUtility` that runs the sweep.

   When SoEx hosts the utility, SoEx makes the utility from the `ServiceCollection` of its host. Then
   register the registry in that `ServiceCollection`.

```csharp
IInstanceLeaseRegistry leases = stores.Leases;
var options = new InstanceLeaseOptions { Idle = TimeSpan.FromHours(4), WaitMargin = TimeSpan.FromHours(1) };

var step        = new GovernedStep<IOnboardManager>(endpoint, serializer, idem, keys, index,
                                                    leases: leases, leaseOptions: options);
var termination = new GovernedTermination(erasureEvents, keys, index, leases: leases);
var utility     = new WorkflowUtility(seam, keys, index, heldRegistry: held, leases: leases);
```

The lease of a step:

| The step | Lease |
|---|---|
| A portable step that returns `WaitForEvent` with a `Timeout` | The timeout plus `WaitMargin`. The minimum is `Idle`. |
| A portable step that returns `Delay` | The duration plus `WaitMargin`. The minimum is `Idle`. |
| A portable step that returns `WaitForEvent` with no timeout, `RaiseIntoNext`, or `Loop` | `Idle`. |
| A portable step that returns `Complete` | No renewal. The termination removes the lease. |
| A native step | `StepContext.Lease` if the flow sets it. Else `Idle`. |

The defaults of `InstanceLeaseOptions` are `Idle` = 1 day and `WaitMargin` = 1 hour.

These rules apply:

- The framework renews the lease only after a step completes. A failed step and its retries do not keep
  the instance alive.
- A renewal replaces the lease. A lease can therefore become shorter when a long wait ends.
- The framework cannot see a native wait. Set `StepContext.Lease` on the step before a long native wait.
  See [Author a native flow](author-a-native-flow.md#declare-a-lease-before-a-long-wait).
- The lease of a portable wait with no timeout is `Idle`. If such a wait can last longer than `Idle`,
  give it a timeout, or set `Idle` longer than that wait.
- An instance gets its first lease when its first step completes. Before that, the sweep uses
  `olderThan`. An instance that started before you wired leases also uses `olderThan` until its next
  step completes.
- The sweep removes a lease that has no key. This occurs when a step completes while the framework
  terminates its instance. `SweepReport.LeasesPruned` gives the count. The sweep removes a lease only if it
  did not change during the pass, so a new instance that starts with the same id keeps its lease. A
  custom `IInstanceLeaseRegistry` should override `ForgetIfUnchanged` with an atomic compare and delete.

## Right-to-erasure: admit and drain

Erasure is always asynchronous. It has two phases, admit and drain:

- `RequestEraseAsync(subject)` records the erasure request and returns its id immediately. The shred
  occurs later, in the drain.
- `DrainEraseRequestsAsync()` processes the admitted requests. It drives each instance of a request to
  crypto-shred through the `IErasureEvent` of the Manager that owns the instance. The drain is one of the
  four maintenance passes. When you enable the built-in runner, it runs the drain by default. A dedicated
  scheduler must also run it.

The utility uses a `StatutoryDeadlineClock` with no policy. Thus each request that the drain records
gets the default window of 7 days. The utility also resolves each instance as unbounded. Thus the drain
force-terminates each instance that it can resolve.

> [!WARNING]
> Schedule `DrainEraseRequestsAsync` within your statutory deadline. `RequestEraseAsync` only
> acknowledges a request. The framework shreds nothing until a drain runs. If no drain processes an
> admitted request, the framework never honours it.

> [!WARNING]
> Use a durable pending store in production. The erasure utility needs an `IPendingErasureRequests`
> store. The utility has no default store. If you do not wire one, `RequestEraseAsync` and
> `DrainEraseRequestsAsync` throw `InvalidOperationException`. `InMemoryPendingErasureRequests`
> (`SoEx.Workflow.Runtime.InMemory`) works for a single process. A restart clears the requests that the
> drain has not processed. The framework can therefore lose a request that you acknowledged.

The shipped durable store for pending requests is the same store as the request registry below.
`RavenDbErasureRequestRegistry` and `EfCoreErasureRequestRegistry` implement both interfaces. One
connection serves both.

An admitted request excludes each instance that starts for the subject after the admit. For that
instance, the backstops are the sweep and a new request that you file for the subject.

### Monitor the backlog

The backlog shows a drain that has no schedule or that has stopped. Monitor it to find such a drain
before it breaches a deadline.

1. Call `IPendingErasureRequests.Backlog()`.

   It returns the number of requests that the drain has not processed, and the oldest admit time.
2. Compare the age of the oldest request with your statutory window.

   Do this from a health check or from the drain scheduler.

This check is the equivalent of the deadline review for the time before the drain. It is the alarm for a
drain that is too slow.

## Run all passes with the built-in runner

The built-in runner has no dependencies. It runs the four passes, each on a separate schedule. These are
the defaults in `WorkflowMaintenanceOptions`:

| Pass | Switch | Default interval |
|---|---|---|
| Drain | `Drain` | 1 minute (`DrainInterval`) |
| Sweep abandoned | `Sweep` | 15 minutes (`SweepInterval`). `SweepOlderThan` is 1 day. It applies only to an instance with no lease. |
| Re-drive held | `ReDriveHeld` | 5 minutes (`HeldReDriveInterval`) |
| Review deadlines | `ReviewDeadlines` | 5 minutes (`DeadlineReviewInterval`). `EscalateWithin` is 1 day. |

Each switch is on by default. `Enabled` is off by default.

1. Set `Enabled = true` in `WorkflowMaintenanceOptions`.
2. Call `WorkflowMaintenance.RunAsync` with the utility, the options, and the cancellation token.

```csharp
_ = WorkflowMaintenance.RunAsync(utility, new WorkflowMaintenanceOptions { Enabled = true }, stoppingToken);
```

The drain is on by default. The drain crypto-shreds each filed request. Erasure completes only when the
drain runs.

A pass that throws does not stop the runner. The runner tries the pass again at its next interval. To
see the failures, give `RunAsync` an `onError` function. Wire the logs that each pass needs (see
[Wire the maintenance logs](#wire-the-maintenance-logs-to-a-durable-store)), or turn off the switch of
that pass. If you do not wire a pending store, the drain throws at each interval. If you do not wire a
held registry, the re-drive pass throws at each interval.

The runner is in-process. It has no leader election. It is correct for a single instance or for dev. On
several instances, a pass can run more than once. This is safe, because terminations are idempotent.

## Host a dedicated scheduler for production

For production or high availability, use a dedicated scheduler.

1. Keep the built-in runner off.
2. Host a dedicated scheduler as a separate process.

   Examples are Quartz.NET, Hangfire, TickerQ, or the scheduler that you already run.
3. Make the scheduler call the one-pass operations of the utility on a schedule.

   The operations are `DrainEraseRequestsAsync`, `SweepAbandonedAsync`, `ReDriveHeldAsync`, and
   `ReviewDeadlinesAsync`.
4. Make sure that only one node runs each pass.
5. Schedule the drain within your statutory deadline.

   The drain is the erasure path. It is mandatory.

### Wire the maintenance logs to a durable store

The scheduler must see the same state across the fleet. Wire these maintenance logs to a durable store:

- `IHeldInstanceRegistry`: the termination writes to it when an instance goes to held state.
- `IErasureRequestRegistry`: `EraseAsync` and the drain (`EraseInstancesAsync`) write to it. It holds the
  open requests.
- `IPendingErasureRequests`: `RequestEraseAsync` writes to it. It holds the requests that the async front
  door admitted and that wait for a drain. The durable store of the request registry implements it. One
  connection serves both.

The utility and the coordinator have no default log. Each log has an in-memory implementation in
`SoEx.Workflow.Runtime.InMemory`. Each log also has shipped durable implementations for RavenDB and
EF Core. If a log is not wired, the passes behave as follows:

- No `IHeldInstanceRegistry`: the termination does not record held instances. `ReDriveHeldAsync` throws
  `InvalidOperationException`.
- No `IErasureRequestRegistry`: the utility `ReviewDeadlinesAsync` returns 0. The coordinator
  `ReviewDeadlinesAsync` throws `InvalidOperationException`.
- No `IPendingErasureRequests`: `RequestEraseAsync` and `DrainEraseRequestsAsync` throw
  `InvalidOperationException`.

The durable request registries use the same subject protector as the
[durable subject index](make-crypto-shred-durable.md). The registry stores each subject of an erasure
request only as the one-way token of the protector. It keeps no recoverable subject id at rest. A backup,
a tombstone, or a freelist page of the request store therefore cannot show who asked for erasure. The
deadline review routes by instance id. The registry therefore never needs the plaintext subject.

1. Create the `HmacSubjectProtector` with the same secret as the durable index.
2. Pass the protector to the constructor of the durable registry.

```csharp
var protector = new HmacSubjectProtector(subjectTokenSecret); // the same secret the durable index uses
IErasureRequestRegistry requests = new EfCoreErasureRequestRegistry(maintenanceDbOptions, protector);
// or: new RavenDbErasureRequestRegistry(documentStore, protector);
```

The maintenance logs and the [subject index](make-crypto-shred-durable.md) are always wired together. A
bundle keeps all of them in one store. `ErasureStores` uses one EF Core database. `RavenErasureStores`
uses one document store. The bundle gives the held registry (`HeldInstances`), the request registry
(`ErasureRequests`), the subject index (`SubjectIndex`), and the lease registry (`Leases`) over one
connection. See
[Back the index and maintenance from one store](make-crypto-shred-durable.md#optional-back-the-index-and-maintenance-from-one-store).

## Reference

- [Erasure API](../reference/erasure-api.md): `ErasureCoordinator`, the passes, the logs, and
  `WorkflowMaintenance`.
- [Make crypto-shred durable](make-crypto-shred-durable.md): the durable stores that the sweep needs.
