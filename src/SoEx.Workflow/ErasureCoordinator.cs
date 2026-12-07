namespace SoEx.Workflow;

/// <summary>
/// What the coordinator needs to act on one targeted instance: its erasure events,
/// the idempotency key for the termination write, and its bounded max-remaining duration
/// (<c>null</c> = unbounded). The consumer resolves this per instance id — only it knows
/// an instance's contracts and how long it may still run.
/// </summary>
public sealed record ErasureTarget(
    string InstanceId,
    IErasureEvent Contracts,
    IdempotencyKey IdempotencyKey,
    TimeSpan? MaxRemainingDuration);

/// <summary>The decision taken and the state reached for one instance under an erasure request.</summary>
public sealed record InstanceErasureOutcome(string InstanceId, ErasureAction Action, ErasureState State);

/// <summary>
/// The result of one abandoned-instance sweep: the per-instance outcomes for the expired
/// instances it drove (instances still within their lease or age window are not listed — they were
/// left untouched).
/// </summary>
/// <param name="Outcomes">One per expired instance the pass drove.</param>
/// <param name="LeasesPruned">Leases the pass removed because their instance no longer has a key.</param>
public sealed record SweepReport(IReadOnlyList<InstanceErasureOutcome> Outcomes, int LeasesPruned = 0)
{
    /// <summary>Aged instances crypto-shredded and pruned this pass.</summary>
    public int Swept => Outcomes.Count(o => o.State == ErasureState.Complete);

    /// <summary>Aged instances that could not shred (retention obligation unmet) and were quarantined.</summary>
    public int Held => Outcomes.Count(o => o.State == ErasureState.Held);

    /// <summary>Aged instances the pass could not drive (a store or transport fault); they keep their keys and the
    /// next pass tries them again.</summary>
    public int Failed => Outcomes.Count(o => o.State == ErasureState.Failed);
}

/// <summary>
/// The result of processing an erasure request end to end: the legal-clock state, the
/// per-instance decisions/outcomes, and the consumer-facing report at its fidelity
/// floor.
/// </summary>
public sealed record ErasureResult(
    ErasureRequest Request,
    DeadlineStatus Deadline,
    ErasureReport Report,
    IReadOnlyList<InstanceErasureOutcome> Outcomes);

/// <summary>
/// The end-to-end erasure pipeline. Given a request it: stamps the statutory clock,
/// fans out across the subject index to every targeted instance (deduped), decides per
/// instance whether to let it complete naturally or force-terminate it, drives the
/// force-terminations through the <see cref="TerminationCoordinator"/> (crypto-shred +
/// index prune, or quarantine on extraction failure), and reports the whole thing at the
/// available fidelity. It composes the existing seams; it adds no new policy.
/// <para>
/// Every pass drives its instances one at a time and contains a failure to the instance it hit: that instance is
/// reported as <see cref="ErasureState.Failed"/> (its key stays, so a later pass retries it), the failure goes to
/// <c>onFailure</c> and <see cref="WorkflowMetrics"/>, and the pass carries on with the next instance. One
/// unreachable Manager therefore cannot stop the erasure of another Manager's instances. Cancellation of the pass
/// itself still ends the pass.
/// </para>
/// </summary>
public sealed class ErasureCoordinator(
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
    Action<ErasureFailure>? onFailure = null)
{
    // Drives one instance and keeps its failure to that instance. Resolution is inside the guard as well: a
    // resolver that throws for one id must not end the pass for the others.
    private async Task<ErasureState> DriveAsync(
        string stage, string instanceId, Func<Task<ErasureState>> drive, CancellationToken cancellation = default)
    {
        try
        {
            return await drive();
        }
        catch (Exception error) when (!(error is OperationCanceledException && cancellation.IsCancellationRequested))
        {
            TerminationCoordinator.ReportFailure(onFailure, metrics, new ErasureFailure(instanceId, stage, error));
            return ErasureState.Failed;
        }
    }

    private static ErasureState StateOf(TerminationOutcome outcome) =>
        outcome == TerminationOutcome.Terminated ? ErasureState.Complete : ErasureState.Held;

    /// <param name="request">The erasure request (its <c>ReceivedAt</c> anchors the legal clock).</param>
    /// <param name="resolve">
    /// Resolves an instance id to its <see cref="ErasureTarget"/>. Returns <c>null</c> for an
    /// instance the consumer cannot resolve — it is reported as still <see cref="ErasureState.Requested"/>
    /// (visible, not silently dropped) and not driven.
    /// </param>
    public Task<ErasureResult> EraseAsync(ErasureRequest request, Func<string, ErasureTarget?> resolve)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(resolve);

        // Fan out across the subject index — one instance may be reached via several subjects.
        List<string> instanceIds = request.Subjects
            .SelectMany(index.InstancesFor)
            .Distinct()
            .ToList();

        return EraseInstancesAsync(request, instanceIds, resolve);
    }

    /// <summary>
    /// Erase a pre-resolved set of instance ids — the path the async front door's drain takes, having admitted
    /// the ids rather than fanning out from subjects. Same per-instance decision, shred/quarantine, and
    /// open-request recording as <see cref="EraseAsync"/>, so a held instance from a drained request is still
    /// recorded for deadline review.
    /// </summary>
    public async Task<ErasureResult> EraseInstancesAsync(
        ErasureRequest request, IReadOnlyList<string> instanceIds, Func<string, ErasureTarget?> resolve)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(instanceIds);
        ArgumentNullException.ThrowIfNull(resolve);

        DeadlineStatus deadline = clock.Evaluate(request);

        List<string> ids = [.. instanceIds.Distinct()];
        var outcomes = new List<InstanceErasureOutcome>(ids.Count);
        var states = new Dictionary<string, ErasureState>(ids.Count);

        foreach (string instanceId in ids)
        {
            ErasureAction action = ErasureAction.ForceTerminate;
            ErasureState state = await DriveAsync("erase", instanceId, async () =>
            {
                if (resolve(instanceId) is not { } target)
                {
                    return ErasureState.Requested; // unresolved — surfaced, never silently dropped
                }

                action = planner.Decide(deadline, target.MaxRemainingDuration);
                if (action == ErasureAction.CompleteNaturally)
                {
                    // Leave it: it self-erases at its natural termination within the window.
                    // Force-terminating a (possibly multi-subject) instance to satisfy one request
                    // would damage co-subjects' still-lawful processing.
                    return ErasureState.InProgress;
                }

                return StateOf(await termination.TerminateAsync(
                    instanceId, target.Contracts, target.IdempotencyKey, TerminationTrigger.ErasureRequest));
            });

            states[instanceId] = state;
            outcomes.Add(new InstanceErasureOutcome(instanceId, action, state));
        }

        // Record the request's not-yet-erased instances so the deadline monitor can re-evaluate them as the
        // statutory window closes (a CompleteNaturally instance trusted to self-erase, or a held one).
        if (requestRegistry is not null)
        {
            List<string> openIds = [.. outcomes.Where(o => o.State != ErasureState.Complete).Select(o => o.InstanceId)];
            if (openIds.Count > 0)
            {
                requestRegistry.Open(new OpenErasureRequest(request.RequestId, deadline.Deadline, openIds, request.Subjects));
            }
        }

        ErasureReport report = reporter.Report(request, deadline, states);
        return new ErasureResult(request, deadline, report, outcomes);
    }

    /// <summary>The result of a held-instance re-drive pass.</summary>
    /// <param name="Outcomes">One per retention hold the pass tried.</param>
    /// <param name="Parked">Parks the pass skipped; they keep their keys until a deliberate termination.</param>
    public sealed record ReDriveReport(IReadOnlyList<InstanceErasureOutcome> Outcomes, int Parked = 0)
    {
        /// <summary>Held instances that re-drove to a clean termination this pass.</summary>
        public int ReDriven => Outcomes.Count(o => o.State == ErasureState.Complete);

        /// <summary>Held instances that still could not extract and remain quarantined.</summary>
        public int StillHeld => Outcomes.Count(o => o.State == ErasureState.Held);

        /// <summary>Held instances the pass could not drive (a store or transport fault); tried again next pass.</summary>
        public int Failed => Outcomes.Count(o => o.State == ErasureState.Failed);
    }

    /// <summary>One instance whose statutory deadline is at risk while it was left to complete naturally.</summary>
    public sealed record DeadlineEscalation(string RequestId, string InstanceId, DateTimeOffset Deadline, TimeSpan Remaining);

    /// <summary>The result of a deadline-review pass.</summary>
    public sealed record DeadlineReviewReport(IReadOnlyList<InstanceErasureOutcome> Escalated)
    {
        /// <summary>Instances force-terminated because their deadline was at risk.</summary>
        public int Forced => Escalated.Count(o => o.State == ErasureState.Complete);

        /// <summary>At-risk instances the pass could not drive (a store or transport fault); tried again next pass.</summary>
        public int Failed => Escalated.Count(o => o.State == ErasureState.Failed);
    }

    /// <summary>
    /// Re-drives every retention hold in the held log: an audited retry of its termination extraction.
    /// One left unresolved (no target) keeps its key for a later pass; one that re-drives to a clean termination
    /// is cleared from the log (by the <see cref="TerminationCoordinator"/>). A park (<see cref="HeldKind.Parked"/>)
    /// is skipped and counted in <see cref="ReDriveReport.Parked"/>: no runtime can resume a parked run, and a
    /// re-drive would shred the journal the park kept. Requires a held log.
    /// </summary>
    public async Task<ReDriveReport> ReDriveHeldAsync(Func<string, ErasureTarget?> resolve)
    {
        ArgumentNullException.ThrowIfNull(resolve);
        if (heldRegistry is null)
        {
            throw new InvalidOperationException("ReDriveHeldAsync requires an IHeldInstanceRegistry to be supplied to the coordinator.");
        }

        var outcomes = new List<InstanceErasureOutcome>();
        int parked = 0;
        foreach (HeldInstance held in heldRegistry.Held())
        {
            if (held.Kind == HeldKind.Parked)
            {
                parked++;
                continue;
            }

            ErasureState state = await DriveAsync("held-redrive", held.InstanceId, async () =>
            {
                if (resolve(held.InstanceId) is not { } target)
                {
                    return ErasureState.Held;
                }

                // Replay under the key the original attempt used (carried on the held entry), not the maintenance
                // target's generic ("terminal", 0): a consumer's OnRetaining is keyed by it, so re-driving under a
                // different key would write the retention a second time. The target supplies only the contracts/bound.
                return StateOf(await termination.ReDriveAsync(held.InstanceId, target.Contracts, held.IdempotencyKey));
            });
            outcomes.Add(new InstanceErasureOutcome(held.InstanceId, ErasureAction.ForceTerminate, state));
        }

        return new ReDriveReport(outcomes, parked);
    }

    /// <summary>
    /// Re-evaluates open erasure requests against the advancing statutory clock. An instance whose key is
    /// already gone (it self-erased) is resolved off its request; a request with none left is closed. An
    /// instance still live within <paramref name="escalateWithin"/> of its deadline — one trusted to complete
    /// naturally that hasn't — is escalated (optional hook) and <b>force-terminated</b> to meet the deadline.
    /// Requires both an erasure-request log and the key store (for the liveness check).
    /// </summary>
    public async Task<DeadlineReviewReport> ReviewDeadlinesAsync(
        TimeSpan escalateWithin, Func<string, ErasureTarget?> resolve, Func<DeadlineEscalation, Task>? onEscalate = null)
    {
        ArgumentNullException.ThrowIfNull(resolve);
        if (requestRegistry is null)
        {
            throw new InvalidOperationException("ReviewDeadlinesAsync requires an IErasureRequestRegistry to be supplied to the coordinator.");
        }

        if (liveInstances is null)
        {
            throw new InvalidOperationException("ReviewDeadlinesAsync requires the key store (IEnumerableInstanceKeyStore) for the liveness check.");
        }

        DateTimeOffset now = (time ?? TimeProvider.System).GetUtcNow();
        var escalated = new List<InstanceErasureOutcome>();

        foreach (OpenErasureRequest open in requestRegistry.Open())
        {
            foreach (string instanceId in open.OpenInstanceIds)
            {
                if (!liveInstances.Has(instanceId))
                {
                    requestRegistry.Resolve(open.RequestId, instanceId); // it self-erased / terminated.
                    continue;
                }

                if (open.Deadline - now > escalateWithin)
                {
                    continue; // still comfortably within the statutory window.
                }

                string requestId = open.RequestId;
                DateTimeOffset deadline = open.Deadline;
                ErasureState state = await DriveAsync("deadline-review", instanceId, async () =>
                {
                    if (onEscalate is not null)
                    {
                        await onEscalate(new DeadlineEscalation(requestId, instanceId, deadline, deadline - now));
                    }

                    if (resolve(instanceId) is not { } target)
                    {
                        return ErasureState.Requested;
                    }

                    return StateOf(await termination.TerminateAsync(
                        instanceId, target.Contracts, target.IdempotencyKey, TerminationTrigger.ErasureRequest));
                });
                if (state == ErasureState.Complete)
                {
                    requestRegistry.Resolve(open.RequestId, instanceId);
                }

                escalated.Add(new InstanceErasureOutcome(instanceId, ErasureAction.ForceTerminate, state));
            }
        }

        return new DeadlineReviewReport(escalated);
    }

    /// <summary>
    /// The abandoned-instance backstop. Where <see cref="EraseAsync"/> is driven by a subject's
    /// request and reaches instances through the subject index, this enumerates the live
    /// (un-terminated) instances the key store still holds and force-terminates every one that has
    /// expired — crypto-shredding instances that were abandoned before their termination hook ran and
    /// would otherwise retain their key (and decryptable payload) indefinitely, even though no erasure
    /// request ever names them.
    /// <para>
    /// An instance expires when its <see cref="InstanceLease"/> runs out. Each completed governed step renews
    /// the lease with the idle period that step declared, so a flow in a months-long wait keeps a months-long
    /// lease while an abandoned short flow expires within its short one. An instance with no lease (no lease
    /// registry is wired, or no step has completed yet, or it started before leases were wired) expires when its
    /// key was minted longer than <paramref name="olderThan"/> ago. That fallback is an age threshold, not a
    /// liveness probe: it must exceed the longest legitimate unleased flow, or a still-running instance is
    /// mistaken for an abandoned one and shredded mid-flight.
    /// </para>
    /// <para>
    /// The pass also removes a lease whose instance no longer has a key (a step renewed it while the instance
    /// was being terminated), and reports the count in <see cref="SweepReport.LeasesPruned"/>.
    /// The framework owns the shred; the consumer owns the cadence (schedule this on a timer/cron — see
    /// <see cref="ErasureSweepLoop"/>).
    /// </para>
    /// <para>
    /// Compares leases and key ages against the <see cref="TimeProvider"/> wall-clock, so it assumes a
    /// <b>monotonically-advancing</b> clock. A sustained backward skew (a large NTP correction,
    /// a VM migration) can defer an abandoned instance's shred past where it would otherwise fire — until the
    /// clock recovers or a later erasure request re-drives the still-indexed instance. The termination is
    /// idempotent, so a deferred-then-resumed sweep never double-shreds; the only effect of skew is a delay.
    /// </para>
    /// </summary>
    /// <param name="olderThan">Minimum age (since key mint) before an un-terminated instance <b>with no lease</b> is swept.</param>
    /// <param name="resolve">
    /// Resolves a live instance id to its <see cref="ErasureTarget"/>. An instance the consumer
    /// cannot resolve is reported (<see cref="ErasureState.Requested"/>) and left for a later pass,
    /// never silently dropped — its key survives until it can be resolved and driven.
    /// </param>
    /// <param name="maxInstances">
    /// Bounds one pass to at most this many expired instances (resolved or unresolved), so a fleet-scale backlog is
    /// drained over several passes instead of one unbounded pass that could itself become an incident. The
    /// remainder is picked up next pass. Null = no bound (drain everything this pass).
    /// </param>
    /// <param name="cancellationToken">Stops the sweep between instances — the work already done stands and is reported.</param>
    public async Task<SweepReport> SweepAsync(
        TimeSpan olderThan, Func<string, ErasureTarget?> resolve, int? maxInstances = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(resolve);
        if (liveInstances is null)
        {
            throw new InvalidOperationException(
                "SweepAsync requires an IEnumerableInstanceKeyStore (the live-instance set) to be supplied to the coordinator.");
        }

        DateTimeOffset now = (time ?? TimeProvider.System).GetUtcNow();
        DateTimeOffset cutoff = now - olderThan;

        // Read the leases BEFORE the live set. A step renews only after its key was minted, so every lease in this
        // snapshot belongs to an instance that already had a key; one missing from the later live set has been
        // terminated, and its lease can go. Read the other way round, an instance minted between the two reads
        // would look like an orphan and lose a lease it had just been given.
        Dictionary<string, InstanceLease> leased = [];
        foreach (InstanceLease lease in leases?.Leases() ?? [])
        {
            leased[lease.InstanceId] = lease;
        }

        IReadOnlyCollection<LiveInstance> live = liveInstances.LiveInstances();
        var outcomes = new List<InstanceErasureOutcome>();

        foreach (LiveInstance instance in live)
        {
            cancellationToken.ThrowIfCancellationRequested();

            bool expired = leased.TryGetValue(instance.InstanceId, out InstanceLease lease)
                ? lease.ExpiresAt < now
                : instance.MintedAt < cutoff;
            if (!expired)
            {
                // still within its lease (or, with none, its age window) — a running flow, not an abandoned one
                continue;
            }

            if (maxInstances is { } cap && outcomes.Count >= cap)
            {
                // bounded batch spent — leave the rest of the expired set for the next pass rather than run the
                // whole backlog (and every synchronous store round-trip it entails) in a single unbounded pass.
                break;
            }

            // unresolved — surfaced as Requested, never silently dropped; the key survives for a later pass
            ErasureState state = await DriveAsync("sweep", instance.InstanceId, async () =>
                resolve(instance.InstanceId) is not { } target
                    ? ErasureState.Requested
                    : StateOf(await termination.TerminateAsync(
                        target.InstanceId, target.Contracts, target.IdempotencyKey, TerminationTrigger.ErasureRequest)),
                cancellationToken);
            outcomes.Add(new InstanceErasureOutcome(instance.InstanceId, ErasureAction.ForceTerminate, state));
            metrics?.Swept(state);
        }

        // Termination forgets a lease before it destroys the key, so an orphan only appears when a step finished
        // and renewed while its instance was being terminated. Prune those against the full live set read above
        // (not the part of it this pass got through).
        int pruned = 0;
        if (leases is not null)
        {
            HashSet<string> liveIds = [.. live.Select(l => l.InstanceId)];
            foreach (InstanceLease orphan in leased.Values.Where(l => !liveIds.Contains(l.InstanceId)))
            {
                cancellationToken.ThrowIfCancellationRequested();

                // Compare-and-forget: the snapshot is from the start of the pass. A generation started under the same
                // id since then has a key and a newer lease, and both must survive.
                if (liveInstances.Has(orphan.InstanceId))
                {
                    continue;
                }

                leases.ForgetIfUnchanged(orphan);
                pruned++;
            }
        }

        return new SweepReport(outcomes, pruned);
    }
}
