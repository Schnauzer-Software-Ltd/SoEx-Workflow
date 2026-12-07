using SoEx.Abstractions;
using SoEx.Workflow;

namespace SoEx.Method.Workflow;

/// <summary>
/// The workflow seam the host wires into the <see cref="SubSystem.IWorkflowUtility"/> after composing the system, keyed
/// by a string <c>flowKey</c> (the same string the manager passes to start/raise). Per flow: the
/// engine-agnostic <see cref="IWorkflowGateway"/> (start + raise on whatever runtime the host chose), the
/// <see cref="WorkflowSealer"/> for that flow's governed operation (seal-side only — a component cannot hold
/// the dispatch endpoint, which dispatches <i>into</i> it), and the serializer for ambient subject bytes.
/// Deferred and settable because the gateways can only be built after the system is composed; a start/raise on
/// an unwired flow fails with a clear message. This is the live, non-serializable wiring the utility holds —
/// it never crosses the proxy.
/// </summary>
public sealed class WorkflowSeam
{
    /// <summary>One flow's wiring: how to start/raise events on it and how to seal its steps.
    /// <paramref name="Erasure"/> resolves the erasure contract of the Manager that owns the flow, when the host
    /// declared one with <see cref="Connect{TErasure}"/>; <c>null</c> when it did not.</summary>
    /// <paramref name="MaxRemainingDuration"/> is the longest an instance of the flow can still run; an erasure
    /// request lets an instance that ends before its statutory deadline complete naturally. <c>null</c> = unbounded
    /// (the erasure always terminates it).</summary>
    public sealed record FlowSeam(
        IWorkflowGateway Gateway, WorkflowSealer Sealer, IMessageSerializer Serializer, Func<IErasureEvent>? Erasure = null,
        TimeSpan? MaxRemainingDuration = null);

    private readonly Dictionary<string, FlowSeam> _flows = new(StringComparer.Ordinal);

    /// <summary>Wires (or rewires) one flow with no declared erasure contract. The utility then reaches the one
    /// <see cref="IErasureEvent"/> client of its container for every instance — the default of one utility per
    /// Manager. Called by the host at startup, before any start/raise is served. <paramref name="maxRemainingDuration"/>:
    /// see <see cref="FlowSeam"/>.</summary>
    /// <exception cref="InvalidOperationException">Another flow on this seam declares an erasure contract.</exception>
    public void Connect(
        string flowKey, IWorkflowGateway gateway, WorkflowSealer sealer, IMessageSerializer serializer,
        TimeSpan? maxRemainingDuration = null) =>
        Wire(flowKey, new FlowSeam(gateway, sealer, serializer, MaxRemainingDuration: maxRemainingDuration));

    /// <summary>
    /// Wires (or rewires) one flow and declares the erasure contract of the Manager that owns it. The utility
    /// routes the erasure of each instance to the contract of its flow (the instance-id prefix is the flow key),
    /// resolved as a SoEx proxy in the utility's request. Declare the same contract on every flow of one
    /// Manager. When Managers share a utility, each declares its own contract: an interface in its own namespace
    /// that inherits <see cref="IErasureEvent"/>, registered as the Manager's endpoint and as a system client.
    /// </summary>
    /// <exception cref="InvalidOperationException">Another flow on this seam declares no erasure contract. Either
    /// every flow declares one or none does: a flow without one leaves the owner of its instances unknown.</exception>
    public void Connect<TErasure>(
        string flowKey, IWorkflowGateway gateway, WorkflowSealer sealer, IMessageSerializer serializer,
        TimeSpan? maxRemainingDuration = null)
        where TErasure : class, IErasureEvent =>
        Wire(flowKey, new FlowSeam(gateway, sealer, serializer, static () => SoEx.Proxy.ForService<TErasure>(), maxRemainingDuration));

    /// <summary>The wiring for a flow, or a clear failure if this host did not wire it (e.g. a native-only flow
    /// on a portable runtime).</summary>
    public FlowSeam For(string flowKey) =>
        _flows.TryGetValue(flowKey, out FlowSeam? flow) ? flow
            : throw new InvalidOperationException($"the '{flowKey}' flow is not wired to a workflow runtime on this host");

    /// <summary><c>true</c> when the flows declare their erasure contracts (then every flow does).</summary>
    internal bool DeclaresErasure => _flows.Values.Any(f => f.Erasure is not null);

    /// <summary>The erasure contract of the flow that owns <paramref name="instanceId"/>, by its prefix; <c>null</c>
    /// when no wired flow has that prefix (the owner is unresolved). Only meaningful when
    /// <see cref="DeclaresErasure"/>.</summary>
    internal IErasureEvent? ErasureFor(string instanceId) =>
        _flows.TryGetValue(ErasureRouting.PrefixOf(instanceId), out FlowSeam? flow) ? flow.Erasure?.Invoke() : null;

    /// <summary>The <see cref="FlowSeam.MaxRemainingDuration"/> of the flow that owns <paramref name="instanceId"/>,
    /// by its prefix; <c>null</c> when no wired flow has that prefix.</summary>
    internal TimeSpan? MaxRemainingFor(string instanceId) =>
        _flows.TryGetValue(ErasureRouting.PrefixOf(instanceId), out FlowSeam? flow) ? flow.MaxRemainingDuration : null;

    // The guard: either every flow declares its erasure contract or none does. A mix would leave the instances of
    // an undeclared flow with no owner, or send them to whichever contract the container happens to hold.
    private void Wire(string flowKey, FlowSeam flow)
    {
        bool declares = flow.Erasure is not null;
        string? other = _flows
            .Where(f => f.Key != flowKey && (f.Value.Erasure is not null) != declares)
            .Select(f => f.Key)
            .FirstOrDefault();
        if (other is not null)
        {
            throw new InvalidOperationException(declares
                ? $"the '{flowKey}' flow declares an erasure contract but the '{other}' flow does not. Declare the erasure contract on every flow, or on none."
                : $"the '{flowKey}' flow declares no erasure contract but the '{other}' flow does. Declare the erasure contract on every flow, or on none.");
        }
        _flows[flowKey] = flow;
    }
}
