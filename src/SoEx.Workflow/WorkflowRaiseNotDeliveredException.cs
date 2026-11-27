namespace SoEx.Workflow;

/// <summary>
/// Thrown by an <see cref="IWorkflowGateway"/> when a raise reached the runtime but the runtime resumed nothing.
/// The instance was waiting on the event, but the runtime could not yet find the wait to resume. For example, the
/// Elsa bookmark store can lag the instance store just after the instance parks. The raise had no effect, so it
/// is safe to retry. A retry with the same raise id is not deduped, because a raise that was not delivered is not
/// recorded as applied.
/// <para>It derives from <see cref="InvalidOperationException"/> so callers that catch that base keep working.
/// Catch this type to tell a raise that can be retried apart from other invalid operations.</para>
/// </summary>
public sealed class WorkflowRaiseNotDeliveredException(string instanceId, string eventName)
    : InvalidOperationException(
        $"the raise of '{eventName}' to workflow instance '{instanceId}' resumed nothing; the raise can be retried")
{
    /// <summary>The instance id the raise was sent to.</summary>
    public string InstanceId { get; } = instanceId;

    /// <summary>The event name that was raised.</summary>
    public string EventName { get; } = eventName;
}
