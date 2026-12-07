namespace PiiMaker.Manager.Membership.Interface;

/// <summary>
/// The outcome of a <see cref="IMembershipManager.Trigger"/> call: the PII-free instance id the trigger
/// targeted, whether a <b>start</b> was deduplicated because a run already owns that id, and whether a
/// <b>raise</b> resumed nothing. A caller (the HTTP seam) turns <see cref="AlreadyStarted"/> into a meaningful
/// "already onboarded — bump the attempt to restart" response, and <see cref="RaiseNotDelivered"/> into a
/// "try again shortly" response. Both are data because the manager learns them across the workflow utility's
/// proxy, which does not carry exceptions. Event triggers always report <see cref="AlreadyStarted"/> =
/// <c>false</c>; start triggers always report <see cref="RaiseNotDelivered"/> = <c>false</c>.
/// </summary>
/// <param name="InstanceId">The PII-free instance id the trigger derived.</param>
/// <param name="AlreadyStarted"><c>true</c> when a start found a run that already owns the id.</param>
/// <param name="RaiseNotDelivered"><c>true</c> when a raise reached the runtime but resumed nothing (the Elsa
/// bookmark store can lag a park). The raise had no effect; fire the same trigger again shortly.</param>
/// <param name="InstanceNotFound"><c>true</c> when no instance runs under the id: it never started, it finished,
/// or it was erased. The raise had no effect, and sending it again does not help.</param>
public sealed record TriggerResult(
    string InstanceId, bool AlreadyStarted, bool RaiseNotDelivered = false, bool InstanceNotFound = false);
