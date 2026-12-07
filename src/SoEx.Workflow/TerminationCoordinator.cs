namespace SoEx.Workflow;

public enum TerminationOutcome
{
    Terminated,
    Held,
}

/// <summary>
/// A failure the erasure machinery contained instead of rethrowing, so one instance cannot stall a pass and an
/// observability hook cannot undo a durable record. <see cref="Stage"/> names where it happened:
/// <c>OnRetentionHeld</c> or <c>OnTerminated</c> (a hook that threw after its outcome was durably recorded), or
/// the pass that was driving the instance (<c>erase</c>, <c>sweep</c>, <c>held-redrive</c>,
/// <c>deadline-review</c>), or <c>lease-renew</c> (a governed step whose lease renewal failed after the step ran). <see cref="Error"/> is the raw exception: it can carry personal data, so treat it as
/// you treat the consumer's own logs, not as telemetry.
/// </summary>
public sealed record ErasureFailure(string InstanceId, string Stage, Exception Error);

/// <summary>
/// Drives the termination lifecycle the three contracts encode:
/// <c>OnRetaining</c> (while the key is live) → destroy the key (crypto-shred) →
/// prune the subject index → <c>OnTerminated</c>; or, when <c>OnRetaining</c> fails
/// past the retry boundary, → <c>OnRetentionHeld</c> with the key <b>retained</b>
/// (non-final). A held instance recovers via the audited <see cref="ReDriveAsync"/>.
/// <para>
/// <c>OnRetentionHeld</c> and <c>OnTerminated</c> run after the outcome they announce is durably recorded (the
/// held log entry, or the shred, tombstone and held-log clear). A throw from either is contained: it is counted
/// on <see cref="WorkflowMetrics"/> and handed to <c>onFailure</c>, and the outcome stands. Both hooks are
/// therefore at-most-once: a hook that failed is not run again.
/// </para>
/// </summary>
public sealed class TerminationCoordinator(
    IInstanceKeyStore keys, ISubjectIndex index, int maxRetainingAttempts = 3, Func<int, Task>? backoffDelay = null,
    IHeldInstanceRegistry? heldRegistry = null, ISubjectMatcher? matcher = null, WorkflowMetrics? metrics = null,
    IErasureTombstone? tombstone = null, IInstanceLeaseRegistry? leases = null, Action<ErasureFailure>? onFailure = null)
{
    public async Task<TerminationOutcome> TerminateAsync(
        string instanceId, IErasureEvent contracts, IdempotencyKey idempotencyKey, TerminationTrigger trigger)
    {
        // Idempotent re-entry: if the key is already gone, a prior termination completed OnRetaining +
        // crypto-shred. Re-running would re-extract against an unreadable (shredded) payload, so treat
        // a redelivered termination as the success it already is. A held instance still has its key, so
        // an audited re-drive falls through and retries.
        if (!keys.Has(instanceId))
        {
            // Re-prune the index too: the key destroy and the index prune below are two writes, so a crash
            // between them leaves a key-less instance whose subject→instance edge still lingers. Re-entry
            // is the only path that ever revisits it, and RemoveInstance is idempotent, so prune here as
            // well — otherwise that edge survives forever and a later erasure reports Complete while the
            // personal-data linkage persists.
            index.RemoveInstance(instanceId);
            leases?.Forget(instanceId); // and any lease a step renewed after the key was gone.
            heldRegistry?.Clear(instanceId); // it terminated (here or elsewhere) — drop any stale held entry.
            RecordErasureTombstone(instanceId, trigger); // a redelivered erasure still tombstones (idempotent).
            return TerminationOutcome.Terminated;
        }

        int attempts = 0;
        while (true)
        {
            attempts++;
            try
            {
                await contracts.OnRetaining(new RetainingContext(instanceId, idempotencyKey, trigger));
                break;
            }
            catch (Exception error)
            {
                if (attempts >= maxRetainingAttempts)
                {
                    // Quarantine: the retention obligation is unmet, so the key is NOT
                    // destroyed; auto-retry stops and the instance is flagged.
                    // The hold is recorded before the hook runs, so a hook that throws cannot lose it.
                    string safeError = SafeHeldError(instanceId, error);
                    heldRegistry?.Record(new HeldInstance(
                        instanceId, idempotencyKey, attempts, DateTimeOffset.UtcNow, safeError));
                    metrics?.ShredHeld();
                    await RunHookAsync(instanceId, nameof(IErasureEvent.OnRetentionHeld),
                        () => contracts.OnRetentionHeld(new RetentionHeldContext(instanceId, attempts, safeError)));
                    return TerminationOutcome.Held;
                }

                if (backoffDelay is not null)
                {
                    await backoffDelay(attempts);
                }
            }
        }

        // Forget the lease BEFORE the key goes. A crash between the two then leaves a live key with no lease, which
        // the sweep ages by its mint time (the safe direction) and a re-entry finishes. The other order would leave
        // a lease with no key, which a later generation of the same instance id could inherit.
        // The tombstone goes first: a crash after it leaves a live key that refuses raises, and the re-entry above
        // finishes the shred. Everything the termination owes is recorded before OnTerminated runs, so the hook is
        // a notification only and its failure cannot lose any of it.
        leases?.Forget(instanceId);
        RecordErasureTombstone(instanceId, trigger);
        keys.Destroy(instanceId);
        index.RemoveInstance(instanceId);
        heldRegistry?.Clear(instanceId); // a re-drive that finally succeeded clears the quarantine.
        metrics?.ShredCompleted();
        await RunHookAsync(instanceId, nameof(IErasureEvent.OnTerminated),
            () => contracts.OnTerminated(new TerminatedContext(instanceId, trigger)));
        return TerminationOutcome.Terminated;
    }

    // Runs a hook whose outcome is already durable. The throw is reported, not rethrown: rethrowing would make the
    // caller treat a recorded outcome as a failed step or a failed pass.
    private async Task RunHookAsync(string instanceId, string hook, Func<Task> run)
    {
        try
        {
            await run();
        }
        catch (Exception error)
        {
            ReportFailure(onFailure, metrics, new ErasureFailure(instanceId, hook, error));
        }
    }

    // A failure callback must not turn a contained failure back into a thrown one.
    internal static void ReportFailure(Action<ErasureFailure>? onFailure, WorkflowMetrics? metrics, ErasureFailure failure)
    {
        metrics?.ErasureFailed(failure.Stage);
        try
        {
            onFailure?.Invoke(failure);
        }
        catch
        {
            // swallowed on purpose: reporting is best effort.
        }
    }

    // A tombstone is recorded only for an ERASURE (a subject request or the abandoned-instance sweep, both
    // TerminationTrigger.ErasureRequest) so a raise arriving after that shred cannot re-mint and resurrect the
    // flow. A natural completion does NOT tombstone — a completed logical id may legitimately be re-onboarded as
    // a fresh generation. No-op when no tombstone is wired.
    private void RecordErasureTombstone(string instanceId, TerminationTrigger trigger)
    {
        if (trigger == TerminationTrigger.ErasureRequest)
        {
            tombstone?.Record(instanceId);
        }
    }

    /// <summary>The audited human override: re-drive a retention hold back into <c>OnRetaining</c>. On a park this
    /// is a deliberate termination: it runs <c>OnRetaining</c> and then shreds.</summary>
    public Task<TerminationOutcome> ReDriveAsync(string instanceId, IErasureEvent contracts, IdempotencyKey idempotencyKey)
        => TerminateAsync(instanceId, contracts, idempotencyKey, TerminationTrigger.ErasureRequest);

    /// <summary>
    /// Park a <b>failing</b> (not completing) instance instead of terminating it — the step-failure analogue of
    /// the retention-obligation hold. The key is <b>retained</b>, the instance is recorded held with the
    /// scrubbed failure, and <c>OnRetentionHeld</c> fires. No crypto-shred runs, so a transient step failure can
    /// never destroy the sealed journal. The entry is recorded as <see cref="HeldKind.Parked"/>: no runtime can
    /// resume a parked run, so the maintenance re-drive skips it, and recovery is a deliberate termination (which
    /// then shreds). Idempotent: if the instance already terminated (completed/erased) its key is gone, so there is
    /// nothing to park and any stale held entry is cleared.
    /// </summary>
    public async Task<TerminationOutcome> QuarantineAsync(
        string instanceId, IErasureEvent contracts, IdempotencyKey idempotencyKey, int attempts, Exception error)
    {
        if (!keys.Has(instanceId))
        {
            heldRegistry?.Clear(instanceId);
            return TerminationOutcome.Terminated;
        }

        // A run that ended and is held for its retention extraction stays a retention hold. The re-drive can still
        // finish that one; recording it as a park would take it out of the re-drive for good.
        if (heldRegistry is not null
            && heldRegistry.Held().Any(h => h.InstanceId == instanceId && h.Kind == HeldKind.RetentionHold))
        {
            return TerminationOutcome.Held;
        }

        // Record the hold first, as on the termination path: a hook that throws cannot lose it.
        string safeError = SafeHeldError(instanceId, error);
        heldRegistry?.Record(new HeldInstance(
            instanceId, idempotencyKey, attempts, DateTimeOffset.UtcNow, safeError, HeldKind.Parked));
        metrics?.ShredHeld();
        await RunHookAsync(instanceId, nameof(IErasureEvent.OnRetentionHeld),
            () => contracts.OnRetentionHeld(new RetentionHeldContext(instanceId, attempts, safeError)));
        return TerminationOutcome.Held;
    }

    // The held log is durable and survives the shred, so a raw exception message carrying a subject id would
    // outlive the key that could shred it. Pass it through the same substring guard the framework applies to
    // every other in-clear name (the key is still live here, so the subjects are derivable from the index);
    // a message free of every known subject passes through for diagnosability, one that carries a subject is
    // replaced with a fixed string — the held-log analogue of the adapters' incident-message scrub.
    //
    // Deliberately scans-and-stores `error.Message` (the top-level message), because `error.Message` is the
    // ONLY thing persisted to the held log (HeldInstance.LastError). The scan therefore covers exactly what is
    // stored. This differs from GovernedStepFailure.IsJournalSafe, which scans `error.ToString()` — there the
    // backend journals the whole exception (the full chain), so the full chain must be scanned. Scanning
    // `ToString()` here would over-withhold: a clean outer message would be replaced whenever any nested inner
    // exception merely mentioned a subject, losing diagnosability for no gain (the inner text is never stored).
    private string SafeHeldError(string instanceId, Exception error)
    {
        try
        {
            return RuntimeVisibleName.Require(error.Message, index.SubjectsFor(instanceId), matcher);
        }
        catch (ArgumentException)
        {
            return "retention failed; detail withheld to keep the held log PII-free";
        }
    }
}
