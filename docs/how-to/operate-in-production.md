> [!IMPORTANT]
> This file was LLM generated and is pending editing by the project maintainer.

# Operate in production

This guide gives the metrics to monitor, the alerts to set, and the recovery procedures for SoEx-Workflow
under real traffic. Use it after you go live. Use it with two other guides:

- [Secure a PII deployment](secure-a-pii-deployment.md): the checklist before production.
- [Run erasure maintenance](run-erasure-maintenance.md): the maintenance runner.

## Wire the metrics

The framework emits a `System.Diagnostics.Metrics` meter with the name `SoEx.Workflow`.

1. Subscribe to the meter from your telemetry stack. This example uses OpenTelemetry.

```csharp
builder.Services.AddOpenTelemetry().WithMetrics(m => m.AddMeter(WorkflowMetrics.MeterName));
```

2. Create one `WorkflowMetrics` at the composition root.
3. Pass it to each governed component that emits metrics.

   The governed step, the termination, and the erasure coordinator each take an optional
   `WorkflowMetrics`.
4. Call `TrackBacklog(pendingStore)` one time.

   The backlog gauges then read your live pending-erasure store.

The names of the instruments are a stable contract. You can build dashboards on them.

| Instrument | Kind | Meaning |
|---|---|---|
| `soex.workflow.steps.executed` | counter | Governed steps that dispatched successfully. It counts each attempt. |
| `soex.workflow.steps.failed` | counter | Governed step dispatches that threw. It counts each attempt. The count includes retries. |
| `soex.workflow.shreds` | counter, tag `outcome=complete\|held` | Terminations that crypto-shredded (`complete`). Terminations that went to held state, and parked step failures (`held`). A held instance keeps its key. |
| `soex.workflow.sweep.instances` | counter, tag `state=complete\|held\|failed\|unresolved` | Instances that a pass of the abandoned-instance sweep handled. |
| `soex.workflow.erasure.failures` | counter, tag `stage=OnTerminated\|OnRetentionHeld\|erase\|sweep\|held-redrive\|deadline-review` | Failures that the framework contained. A hook stage is a hook that threw after its outcome was recorded. A pass stage is an instance that the pass could not drive; it keeps its key, and the next pass tries it again. |
| `soex.workflow.erasure.deadline_escalations` | counter | Erasure requests with an escalated statutory deadline. No framework component increments this counter yet. To see escalations, use the `onEscalate` callback of `ErasureCoordinator.ReviewDeadlinesAsync`. |
| `soex.workflow.erasure.backlog.count` | gauge | Open erasure requests that wait for a drain. |
| `soex.workflow.erasure.backlog.oldest_age.seconds` | gauge | The age of the oldest erasure request that the drain has not processed. |

## What to alert on

- **Backlog age.** This is the most important alert. It fires before you breach a deadline. If
  `erasure.backlog.oldest_age.seconds` increases past a fraction of your statutory deadline, the
  maintenance runner is too slow or has stopped.
- **Held count.** If `shreds{outcome=held}` or `sweep.instances{state=held}` increases, instances go to
  held state with their erasure incomplete. Each held instance keeps its key. Each one needs an operator.
  A retention hold needs an audited re-drive. A parked instance needs an intentional termination.
- **Contained failures.** If `erasure.failures` increases for a pass stage, a store or the host of a
  Manager does not answer. The other instances still progress, but the failed instances are not erased.
  If it increases for a hook stage, your hook fails. The framework does not call the hook again.
- **Unresolved sweeps.** `sweep.instances{state=unresolved}` counts aged instances that your resolver
  could not map to a target. Their keys stay until you resolve them. Investigate each one.
- **Step failure rate.** A sustained `steps.failed` rate shows a poison step that retries, or a
  dependency that is down.

## Monitor the maintenance loops

The erasure sweep and the maintenance loop continue to run after a transient failure. They report a
failure only through a hook that you wire. Each loop takes two callbacks:

- `onError` receives the exception and the current `LoopPassHealth`. `LoopPassHealth` holds the number of
  consecutive failures and the timestamp of the last success. On the maintenance loop, `onError` also
  receives the name of the pass.
- `onPass` runs after each pass that succeeds. On `ErasureSweepLoop`, it receives the `SweepReport`. On
  the maintenance loop, it receives the name of the pass and the `LoopPassHealth`.
  `LoopPassHealth.FailedInstances` is the number of instances that the pass could not drive. A pass with
  failed instances still succeeds, because it did its work on the others.

Only the cancellation of the loop itself stops a loop. A cancellation from inside a pass, for example the
timeout of an HTTP client or a store client, is a failed pass: `onError` receives it, and the next tick
runs the pass again.

1. Wire `onError` and `onPass` to your logging and alerting.
2. Alert on `LoopPassHealth.ConsecutiveFailures`, on a stale `LastSuccessUtc`, or on
   `FailedInstances` above zero for more than one pass.
3. Run the maintenance runner on one instance only.
4. Monitor that instance from outside.

These alerts find a backstop that stopped with no report, for example after its credentials expired.

## Recover a held instance

A held instance keeps its key. The held registry records it. `HeldInstance.Kind` gives the kind of hold.

1. Enumerate the held registry.
2. Investigate the recorded failure reason.

   The reason contains no subject.
3. For a `HeldKind.RetentionHold`, re-drive the instance with `ReDriveAsync` on the termination
   coordinator.

   `ReDriveAsync` runs the retention extraction again. If the extraction succeeds, it completes the
   shred. The held re-drive pass does this step on its schedule.
4. For a `HeldKind.Parked`, terminate the instance intentionally when you have the data that you need.

   The framework cannot resume a parked instance. An erasure request is one way to terminate it. The
   termination runs the retention extraction and then shreds the instance.

The held re-drive pass skips parked instances. The abandoned-instance sweep terminates a parked instance
when its lease ends. If the parked instance has no lease, the sweep terminates it when it is older than
`olderThan`. A failed step does not renew the lease. The park therefore keeps the lease of the last step
that completed. To keep a parked instance longer for an investigation, set `InstanceLeaseOptions.Idle`
longer than the time that the investigation needs. For a native step, you can also set a longer
`StepContext.Lease`.

The same procedure repairs a crash between `Destroy` and the prune of the index. The termination runs
again. It finds that the key is already gone, and prunes the dangling edge again.

### Upgrade to a version that records the kind of hold

A version before `HeldInstance.Kind` records each held instance with no kind. Each of these entries
reads as a `HeldKind.RetentionHold`. A parked instance from such a version therefore has no park mark.
The held re-drive pass re-drives it. The re-drive shreds it. The new version marks only the parks that it
records.

During a rolling upgrade, each node of the old version continues to record parks with no kind.

Do these steps:

1. Before the upgrade, set `WorkflowMaintenanceOptions.ReDriveHeld` to `false` on all nodes.

   Keep the re-drive off until step 8.
2. If your scheduler calls `ReDriveHeldAsync`, stop those calls.
3. If you use the EF Core held registry, add the `Kind` column before you start a node of the new
   version.

   See [packages](../reference/packages.md).
4. Upgrade all nodes.
5. Enumerate the held registry.
6. Get the status of each entry from its runtime. Do this for each entry recorded before the last old
   node stopped.

   Only the portable flow parks an instance. Each entry of a native flow is a retention hold, also when
   its run failed. For a portable entry, a parked instance has failed in its runtime. The runtime rethrows the step failure after the park. A
   retention hold has not failed. Its termination came from a completion or an erasure request.
7. Decide what to do now with each parked instance.

   When you have the data that you need from it, terminate it intentionally. If it must stay, keep step
   8 for later.
8. Set `ReDriveHeld` to `true` again, or start the calls of your scheduler again.

   From this point, the re-drive shreds each remaining entry that has no kind.

The abandoned-instance sweep does not use the kind. It terminates each expired instance, and this
includes parked instances. An instance expires when its lease ends. An instance with no lease expires
when it is older than `SweepOlderThan`. If you must keep a parked instance during the upgrade, make sure
that the sweep does not reach it.

Restate and Zeebe do not write a failed step to the held registry. This procedure does not apply to
them. See the failure rows in the [runtime matrix](../reference/runtime-matrix.md).

## Validate configuration at start

1. Remove all dev defaults before you ship.
2. Supply each endpoint and each secret explicitly.
3. Fail fast when a value is missing. Do not use a built-in default in its place.
4. Give the OpenBao token rights on the Transit mount only.
5. Keep the RavenDB master KEK in a KMS or an HSM. Do not keep it in the app configuration.

The example host requires an explicit OpenBao token (`PIIMAKER_OPENBAO_TOKEN`). If the token is missing,
the host fails at start. It never uses `root` as a default.

## Known operational limits

The project discloses these limits and keeps them open. Include them in your runbook.

- **Unpublished code.** The packages are not on nuget.org. The repository has no git tags and no CI
  pipeline. The projects set no release version. Consume the code by project reference at a pinned
  commit. Run the attestation again locally. See [packages](../reference/packages.md).
- **Unbounded Restate step retry.** On Restate, the Restate server retries a failed step under its own
  retry policy. The sidecar sets no bound. A failed step does not go to held state. Wire external alerting for stuck instances on Restate. See the
  failure row in the [runtime matrix](../reference/runtime-matrix.md#step-failure-retry-and-poison).
- **OpenBao shred finality.** Snapshot retention limits the finality of a shred on OpenBao. A storage
  snapshot from before a destroy still contains the Transit key. If you restore that snapshot, the key
  comes back and the shred is reversed. The client holds no KEK to rotate. Keep snapshot retention shorter than your erasure deadline. Protect the custody of the unseal
  keys. See [Make crypto-shred durable](make-crypto-shred-durable.md).
