namespace SoEx.Method.Workflow.External;

/// <summary>
/// The result of one maintenance pass run through <see cref="IWorkflowUtility"/>. A record, like the sub-system
/// outcomes, so it round-trips the proxy channel cleanly.
/// </summary>
/// <param name="Processed">What the pass reports as done: requests fully drained, aged instances driven,
/// holds re-driven to a clean termination, or instances force-terminated. Each operation says which.</param>
/// <param name="Failed">Instances the pass could not drive (a store or transport fault, an unreachable Manager).
/// They keep their keys and the next pass tries them again. The pass still completed the rest of its work, so a
/// non-zero count is not a thrown error: alert on it.</param>
public sealed record MaintenanceOutcome(long Processed, long Failed);
