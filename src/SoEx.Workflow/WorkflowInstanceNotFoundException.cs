namespace SoEx.Workflow;

/// <summary>
/// Thrown when event data is sealed for an instance that has no live key: it never started, it already finished
/// (its key was shredded at the termination), or it was erased. A raise for such an instance can have no effect,
/// and sealing it would mint a fresh key that nothing ever terminates, so the seal refuses instead.
/// <para>It derives from <see cref="InvalidOperationException"/> so callers that catch that base keep working.
/// Unlike <see cref="WorkflowRaiseNotDeliveredException"/>, retrying does not help.</para>
/// </summary>
public sealed class WorkflowInstanceNotFoundException(string instanceId, string reason)
    : InvalidOperationException($"workflow instance '{instanceId}' {reason}")
{
    /// <summary>The instance id the seal was refused for.</summary>
    public string InstanceId { get; } = instanceId;
}
