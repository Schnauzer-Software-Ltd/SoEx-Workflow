namespace SoEx.Workflow;

/// <summary>Why a termination transition is happening — both paths fire <c>OnRetaining</c>.</summary>
public enum TerminationTrigger
{
    NaturalCompletion,
    ErasureRequest,
}

/// <summary>Passed to <see cref="IErasureEvent.OnRetaining"/> while the key is still live.</summary>
public sealed record RetainingContext(string InstanceId, IdempotencyKey IdempotencyKey, TerminationTrigger Trigger);

/// <summary>Passed to <see cref="IErasureEvent.OnTerminated"/> after the key is destroyed. PII-free.
/// <paramref name="Trigger"/> is why the instance ended: it completed, or an erasure request (or the sweep) ended it.
/// A sender older than this member omits it, and it then reads as <see cref="TerminationTrigger.NaturalCompletion"/>.</summary>
public sealed record TerminatedContext(string InstanceId, TerminationTrigger Trigger = TerminationTrigger.NaturalCompletion);

/// <summary>Passed to <see cref="IErasureEvent.OnRetentionHeld"/> when extraction has failed past retry.
/// <paramref name="LastError"/> is the scrubbed failure message (the same subject-free string the held log
/// records), not the live exception — so it crosses the subsystem boundary and carries no PII past the shred.</summary>
public sealed record RetentionHeldContext(string InstanceId, int Attempts, string LastError);

/// <summary>
/// The three mandatory consumer contracts a subsystem entrypoint hosted on a workflow binding
/// must implement — the one deliberate opt-in. A deliberate no-op is a visible,
/// explicit choice, never an accidental omission. The shared <i>Retaining</i> root
/// on the first and third is two faces of one retention obligation; <i>Terminated</i>
/// means the lifecycle actually finished.
/// </summary>
public interface IErasureEvent
{
    /// <summary>
    /// Pre-shred extract. Fires on every termination path (natural completion and
    /// erasure alike) while the payload is still readable. Writes must-retain data
    /// outward to a governed store; must be idempotent on the idempotency key.
    /// </summary>
    Task OnRetaining(RetainingContext context);

    /// <summary>Post-termination, post-shred PII-free bookkeeping: prune the index, audit, release locks.</summary>
    Task OnTerminated(TerminatedContext context);

    /// <summary>
    /// Quarantine (non-final) after a failed extraction or a parked step failure: the key is retained, auto-retry
    /// stopped, and the instance recorded in the held log. A failed extraction is retried by the audited re-drive;
    /// a park stays held until a deliberate termination.
    /// </summary>
    Task OnRetentionHeld(RetentionHeldContext context);
}
