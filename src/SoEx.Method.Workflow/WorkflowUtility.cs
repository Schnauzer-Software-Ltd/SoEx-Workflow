using SoEx.Method.Workflow.External;
using SoEx.Workflow;

namespace SoEx.Method.Workflow;

/// <summary>
/// The Workflow utility implementation — a reusable IDesign Method component that owns the consumer-side
/// durable/persistent workflow plumbing. It serves two distinct faces of itself: the
/// <see cref="SubSystem.IWorkflowUtility"/> a peer entry component (e.g. a manager) proxies to
/// (start/raise-event/recover) and the <see cref="External.IWorkflowUtility"/> the host calls as a system client
/// (erase/sweep). It holds the durable stores (key store, subject index — supplied on its ServiceCollection,
/// read back by the host to wire the governed step/termination) and the host-wired <see cref="WorkflowSeam"/>.
/// It reaches the entry component's erasure termination through the framework <see cref="IErasureEvent"/>
/// proxy via <see cref="SoEx.Proxy.ForService{I}"/> — a cross-subsystem call (the entry component is in another
/// subsystem, possibly another host); it resolves from the same channel the host's termination uses, so the
/// utility adds no second registration on that type.
/// <para>
/// When more than one entry component (manager) shares this one utility and runtime, each owns a distinct
/// erasure termination, and the single by-type framework proxy can no longer name which one to drive. The
/// optional <paramref name="resolveErasureFor"/> supplies that routing: given an instance id, it returns the
/// owning manager's <see cref="IErasureEvent"/> (or <c>null</c> when the owner can't be resolved, which the
/// coordinator surfaces rather than silently shredding against the wrong contract). When it is not supplied
/// the utility keeps the single-manager behaviour, resolving the one framework proxy.
/// </para>
/// </summary>
public sealed class WorkflowUtility(
    WorkflowSeam seam,
    IInstanceKeyStore keys,
    ISubjectIndex index,
    IHeldInstanceRegistry? heldRegistry = null,
    IErasureRequestRegistry? requestRegistry = null,
    Func<string, IErasureEvent?>? resolveErasureFor = null,
    IPendingErasureRequests? pending = null,
    IInstanceLeaseRegistry? leases = null,
    WorkflowUtilityOptions? options = null)
    : SubSystem.IWorkflowUtility, External.IWorkflowUtility
{
    private readonly WorkflowUtilityOptions _options = options ?? new WorkflowUtilityOptions();
    private TimeProvider Time => _options.Time ?? TimeProvider.System;

    // ---- SubSystem face: what the manager proxies to -------------------------------------------------

    public async Task<SubSystem.StartOutcome> StartAsync(string flowKey, string instanceId, string subject, object firstStep)
    {
        // The instance id is journaled in clear by the backend the moment Start is called and survives the
        // shred, so reject one that carries the start subject here — at the consumer-facing seam, before the
        // gateway journals it. The gateway itself can't do this (it only sees the sealed seed); the blessed id
        // is a DeterministicInstanceId, PII-free by construction, so a clean caller never trips this.
        RuntimeVisibleName.Require(instanceId, [subject]);

        WorkflowSeam.FlowSeam flow = seam.For(flowKey);
        byte[] seed = flow.Sealer.Seal(instanceId, firstStep,
            WorkflowEnvelope.AmbientFor(flow.Serializer, SubjectContext.Managed(subject)));
        try
        {
            await flow.Gateway.StartAsync(instanceId, seed);
            return new SubSystem.StartOutcome(AlreadyExists: false);
        }
        catch (WorkflowInstanceAlreadyExistsException)
        {
            // A run already owns this id. The seal above re-derives the existing instance's key (get-or-create),
            // so nothing is minted or overwritten — reporting the outcome as data is the whole point: it must
            // survive the proxy boundary back to the manager, where an exception would be decoupled to a generic
            // fault the caller can't act on.
            return new SubSystem.StartOutcome(AlreadyExists: true);
        }
    }

    public async Task<SubSystem.RaiseOutcome> RaiseEventAsync(SubSystem.WorkflowEvent raise)
    {
        ArgumentNullException.ThrowIfNull(raise);

        // The event name and the raise id are journaled in clear by the backend (signal name / promise key /
        // bookmark / handled-id set) and survive the shred, so reject one carrying a known subject before it
        // reaches the gateway — the raise-side analogue of the step seam's name guard. Subjects come from the
        // still-live subject index.
        IReadOnlyCollection<string> subjects = index.SubjectsFor(raise.InstanceId);
        RuntimeVisibleName.Require(raise.Name, subjects);
        if (raise.RaiseId is not null)
        {
            RuntimeVisibleName.Require(raise.RaiseId, subjects);
        }

        WorkflowSeam.FlowSeam flow = seam.For(raise.FlowKey);

        // A running instance has a live key: the seal of its seed minted it, and only its end or its erasure
        // destroys it. No key means nothing runs under this id (it never started, it finished, or it was
        // erased), so the gateway is not called. Each runtime would answer that differently, and most with a
        // fault, where the caller needs one answer it can act on.
        if (!keys.Has(raise.InstanceId))
        {
            return new SubSystem.RaiseOutcome(Delivered: false, InstanceNotFound: true);
        }

        // Sealed as event DATA, not as a step: the flow's own continuation still decides what runs next, and
        // this only supplies what the raiser knows. The seal refuses here if the flow's operation has no
        // parameter to receive it, so the caller is told at the raise rather than the instance parking later.
        byte[]? payload;
        try
        {
            payload = raise.Data is null ? null : flow.Sealer.SealEventData(raise.InstanceId, raise.Data);
        }
        catch (WorkflowInstanceNotFoundException)
        {
            // Nothing is running under this id, so the gateway is not called: reported as data for the same
            // reason as a raise that was not delivered.
            return new SubSystem.RaiseOutcome(Delivered: false, InstanceNotFound: true);
        }

        try
        {
            await flow.Gateway.RaiseEventAsync(raise.InstanceId, raise.Name, payload, raise.RaiseId);
            return new SubSystem.RaiseOutcome(Delivered: true);
        }
        catch (WorkflowRaiseNotDeliveredException)
        {
            // The runtime resumed nothing, so the raise had no effect and can be retried. Reported as data
            // because it must survive the proxy boundary back to the manager, where an exception would be
            // decoupled to a generic fault the caller can't tell apart from a real failure.
            return new SubSystem.RaiseOutcome(Delivered: false);
        }
    }

    public Task<string[]> SubjectsForAsync(string instanceId) =>
        Task.FromResult<string[]>([.. index.SubjectsFor(instanceId)]);

    public Task<string[]> InstancesForAsync(string flowKey, string subject)
    {
        // Scoped, never raw. The index is one global subject→instance map shared by every flow and by every
        // manager wired to this utility, so handing back its answer unfiltered would tell one caller which
        // instances of a PEER's flows a subject is in. Requiring the flow to be wired is the same admission
        // start/raise make (and keeps a caller from probing flows this host does not serve); the prefix filter
        // then keeps the answer inside the flow asked for.
        seam.For(flowKey);

        // ErasureRouting owns the {prefix}-{32 hex} shape, so the scope here and the erasure owner-routing read
        // an id the same way. Exact match, so an id NOT minted by DeterministicInstanceId (its flow is then
        // unreadable) is left out rather than guessed at — a silent omission is the safe failure here, since
        // the alternative is returning an instance the caller may not own.
        return Task.FromResult<string[]>(
            [.. index.InstancesFor(subject).Where(id => ErasureRouting.PrefixOf(id) == flowKey)]);
    }

    // ---- External face: what the host calls ----------------------------------------------------------

    public Task<string> RequestEraseAsync(string subject)
    {
        // Async front door: resolve the subject to its instances NOW (a cheap index lookup), admit those
        // PII-free instance ids durably, and return at once. The shred is NOT done here — a drain pass runs it
        // later. Resolving at admit keeps the durable record PII-free (no recoverable subject at rest); a
        // crash between this call and the drain still leaves the admitted ids to process (accept-before-ack).
        // The request id is a PII-free, stable handle, so a duplicate "forget S" collapses to one request. A
        // duplicate keeps the receipt time of the first: the statutory clock runs from the first request, and a
        // resend must not restart it.
        if (pending is null)
        {
            throw new InvalidOperationException(
                "RequestEraseAsync requires an IPendingErasureRequests store to be supplied to the utility.");
        }

        string requestId = DeterministicInstanceId.For("erase", subject);
        IReadOnlyList<string> instanceIds = [.. index.InstancesFor(subject)];
        DateTimeOffset receivedAt = pending.Pending().Where(p => p.RequestId == requestId)
            .Select(p => (DateTimeOffset?)p.ReceivedAt).FirstOrDefault() ?? Time.GetUtcNow();
        pending.Admit(new PendingErasureRequest(requestId, receivedAt, instanceIds));
        return Task.FromResult(requestId);
    }

    public async Task<External.MaintenanceOutcome> DrainEraseRequestsAsync()
    {
        // One pass: drive each admitted request's instances to crypto-shred through the coordinator (the same
        // per-instance decision, per-manager shred, and held/open-request recording the request path uses), so
        // a held instance from a drained request is still recorded for deadline review. A request is drained only
        // when every instance reached a final state; one with a failed or unresolved instance stays pending and the
        // next pass re-drives it (a re-drain of an already-shredded instance is a no-op).
        if (pending is null)
        {
            throw new InvalidOperationException(
                "DrainEraseRequestsAsync requires an IPendingErasureRequests store to be supplied to the utility.");
        }

        RequireOneErasureRouting();
        ErasureCoordinator coordinator = Coordinator();
        long drained = 0;
        long failed = 0;
        foreach (PendingErasureRequest request in pending.Pending())
        {
            ErasureResult result = await coordinator.EraseInstancesAsync(
                new ErasureRequest(request.RequestId, request.ReceivedAt, []), request.InstanceIds, Target);
            failed += result.Outcomes.Count(o => o.State == ErasureState.Failed);
            List<string> open = [.. result.Outcomes
                .Where(o => o.State is ErasureState.Failed or ErasureState.Requested)
                .Select(o => o.InstanceId)];
            if (open.Count == 0)
            {
                pending.Drained(request.RequestId);
                drained++;
            }
            else
            {
                // Keep only what is still open, under the same id and receipt time, so the next pass does not
                // re-run the instances that already reached a final state (and their hooks).
                pending.Admit(request with { InstanceIds = open });
            }
        }

        return new External.MaintenanceOutcome(drained, failed);
    }

    public async Task<External.MaintenanceOutcome> SweepAbandonedAsync(long olderThanSeconds)
    {
        // The request-independent backstop (one pass): force-terminate the live instances whose lease ran out (or,
        // with no lease, whose key is older than the threshold) — abandoned before their termination hook ran. The sweep logic is owned here; the host owns the cadence.
        RequireOneErasureRouting();
        SweepReport report = await Coordinator().SweepAsync(TimeSpan.FromSeconds(olderThanSeconds), Target);
        return new External.MaintenanceOutcome(report.Outcomes.Count, report.Failed);
    }

    public async Task<External.MaintenanceOutcome> ReDriveHeldAsync()
    {
        // One pass: audited retry of every quarantined instance's termination extraction.
        RequireOneErasureRouting();
        ErasureCoordinator.ReDriveReport report = await Coordinator().ReDriveHeldAsync(Target);
        return new External.MaintenanceOutcome(report.ReDriven, report.Failed);
    }

    public async Task<External.MaintenanceOutcome> ReviewDeadlinesAsync(long escalateWithinSeconds)
    {
        // One pass: force-terminate instances whose statutory deadline is at risk (trusted to self-erase but
        // still live within the window). Needs the request log; with none wired, there is nothing to review.
        if (requestRegistry is null)
        {
            return new External.MaintenanceOutcome(0, 0);
        }

        RequireOneErasureRouting();
        ErasureCoordinator.DeadlineReviewReport report =
            await Coordinator().ReviewDeadlinesAsync(TimeSpan.FromSeconds(escalateWithinSeconds), Target);
        return new External.MaintenanceOutcome(report.Forced, report.Failed);
    }

    // The resolve callback every maintenance pass shares: the owning entry component's erasure termination,
    // keyed by the termination idempotency key. Unbounded (the utility does not know an instance's bound).
    // With one manager this is the single framework proxy. When the flows declare their erasure contracts, the
    // contract of the instance's flow (by prefix); with a resolveErasureFor router, whatever it names. A null contract (owner unresolved) returns a null target, which the coordinator
    // surfaces as a not-erased outcome — never a silent drop and never a shred against the wrong contract.
    private ErasureTarget? Target(string instanceId)
    {
        RequireOneErasureRouting();
        IErasureEvent? contracts = resolveErasureFor is not null ? resolveErasureFor(instanceId)
            : seam.DeclaresErasure ? seam.ErasureFor(instanceId)
            : SoEx.Proxy.ForService<IErasureEvent>();
        return contracts is null
            ? null
            : new ErasureTarget(instanceId, contracts, new IdempotencyKey(instanceId, "terminal", 0), seam.MaxRemainingFor(instanceId));
    }

    // A configuration error, so it fails the whole pass at its start. Inside the per-instance resolve it would be
    // contained to each instance like a transport fault, and the pass would report failed instances instead.
    private void RequireOneErasureRouting()
    {
        if (resolveErasureFor is not null && seam.DeclaresErasure)
        {
            throw new InvalidOperationException(
                "the flows declare their erasure contracts and a resolveErasureFor router is also supplied. Use one of them.");
        }
    }

    // A fresh coordinator per call — the planner/clock/reporter are stateless; the durable state is the shared
    // index, key store, and (optional) maintenance logs and leases. SweepAsync needs the enumerable key set.
    private ErasureCoordinator Coordinator() => new(
        index, new StatutoryDeadlineClock(_options.DeadlinePolicy, _options.EscalateWithin, Time), new ErasurePlanner(Time),
        new TerminationCoordinator(keys, index, Math.Max(1, _options.MaxRetainingAttempts), _options.RetainingBackoff,
            heldRegistry, metrics: _options.Metrics, tombstone: _options.Tombstone, leases: leases, onFailure: _options.OnFailure),
        new ErasureReporter(), keys as IEnumerableInstanceKeyStore, Time, heldRegistry, requestRegistry,
        _options.Metrics, leases, _options.OnFailure);
}
