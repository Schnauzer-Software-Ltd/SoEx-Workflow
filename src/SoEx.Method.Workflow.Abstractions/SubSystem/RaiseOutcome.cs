namespace SoEx.Method.Workflow.SubSystem;

/// <summary>
/// The result of a raise submitted through <see cref="IWorkflowUtility.RaiseEventAsync"/>: whether the runtime
/// resumed the waiting instance. Carried as <b>data</b> because a caller reaches the utility across a proxy
/// boundary that decouples exceptions — a raise that resumed nothing, which a runtime adapter detects deep down,
/// cannot be conveyed as an exception, so it is returned as a value.
/// <para>A record (not a bare bool or an enum), like <see cref="StartOutcome"/>, so it round-trips the proxy
/// channel cleanly.</para>
/// </summary>
/// <param name="Delivered"><c>true</c> when the runtime accepted the raise. <c>false</c> when the instance waits
/// on the event but the runtime resumed nothing (for example, the Elsa bookmark store lags the instance store
/// just after a park). The raise then had no effect: retry it after a short delay, with the same
/// <see cref="WorkflowEvent.RaiseId"/>. A raise that was not delivered is not recorded as applied, so the retry
/// is not deduped away.</param>
/// <param name="InstanceNotFound"><c>true</c> when the raise carried data and the instance is not running: it never
/// started, it already finished, or it was erased. <see cref="Delivered"/> is then <c>false</c> and a retry does
/// not help. The framework sees this only for a raise with data; a raise without data at such an instance is
/// reported by the runtime.</param>
public sealed record RaiseOutcome(bool Delivered, bool InstanceNotFound = false);
