namespace SoEx.Workflow;

/// <summary>
/// Drives the termination erasure lifecycle for a backend-native flow:
/// <c>OnRetaining</c> → destroy key (crypto-shred) → prune index → <c>OnTerminated</c> (clean),
/// or → <c>OnRetentionHeld</c> (held; key retained). A per-backend governed-workflow base calls
/// this from its termination hook (completion/failure/cancel). Delegates to the unchanged
/// <see cref="TerminationCoordinator"/>.
/// <para>
/// The key store and subject index are <b>required</b> — termination always crypto-shreds and prunes,
/// so an unwired store can never silently skip it. Erasure <i>contracts</i> are optional: an
/// instance with no retention obligation still has its key destroyed (a no-op extract that always
/// succeeds), so the key never outlives the instance.
/// </para>
/// <para>
/// Pass the contracts as the host's SoEx client of <see cref="IErasureEvent"/>, not the component object.
/// The client sends each hook into the component's host as a request, so a hook can call the component's
/// own components through their proxies; a hook called on the bare object runs outside any request scope.
/// </para>
/// </summary>
public sealed class GovernedTermination
{
    private readonly IErasureEvent _contracts;
    private readonly TerminationCoordinator _termination;

    public GovernedTermination(
        IErasureEvent? contracts, IInstanceKeyStore keys, ISubjectIndex index,
        IHeldInstanceRegistry? heldRegistry = null, WorkflowMetrics? metrics = null, IErasureTombstone? tombstone = null,
        IInstanceLeaseRegistry? leases = null, Action<ErasureFailure>? onFailure = null)
    {
        ArgumentNullException.ThrowIfNull(keys);
        ArgumentNullException.ThrowIfNull(index);

        _contracts = contracts ?? NoErasureEvent.Instance;
        // heldRegistry lets the maintenance backstop find and re-drive a hold that happened on the natural
        // termination path (not just the erasure/sweep path); null = no held-instance tracking (back-compat).
        // tombstone (when wired) makes an erasure final — a re-mint after the shred is refused at the sealer.
        // leases (when wired) is the registry the governed steps renew; termination forgets the instance's lease.
        // onFailure receives a hook failure the coordinator contained (OnRetentionHeld / OnTerminated).
        _termination = new TerminationCoordinator(
            keys, index, heldRegistry: heldRegistry, metrics: metrics, tombstone: tombstone, leases: leases,
            onFailure: onFailure);
    }

    public Task<TerminationOutcome> TerminateAsync(string instanceId, IdempotencyKey key, TerminationTrigger trigger) =>
        _termination.TerminateAsync(instanceId, _contracts, key, trigger);

    /// <summary>
    /// Park a failing instance with its key retained (park-before-shred) instead of crypto-shredding it on the
    /// failure path. A driver's failure catch calls this — a transient step failure must not destroy the sealed
    /// journal; the instance is quarantined (held, <see cref="HeldKind.Parked"/>) until a deliberate terminate.
    /// </summary>
    public Task<TerminationOutcome> QuarantineAsync(string instanceId, IdempotencyKey key, int attempts, Exception error) =>
        _termination.QuarantineAsync(instanceId, _contracts, key, attempts, error);

    /// <summary>The default for an instance with no retention obligation: extract is a no-op that always succeeds, so termination still shreds the key.</summary>
    private sealed class NoErasureEvent : IErasureEvent
    {
        public static readonly NoErasureEvent Instance = new();
        public Task OnRetaining(RetainingContext context) => Task.CompletedTask;
        public Task OnTerminated(TerminatedContext context) => Task.CompletedTask;
        public Task OnRetentionHeld(RetentionHeldContext context) => Task.CompletedTask;
    }
}
