using SoEx.Workflow;

namespace SoEx.Method.Workflow;

/// <summary>
/// The erasure settings of the <see cref="WorkflowUtility"/>. Each one is optional. Supply them on the utility's
/// ServiceCollection (or to its constructor) with the same values the host gives its governed step and
/// termination, so an erasure through the utility behaves as one through the host.
/// </summary>
public sealed record WorkflowUtilityOptions
{
    /// <summary>
    /// The statutory window of each erasure request. When it is null the utility uses the conservative fallback
    /// of <see cref="StatutoryDeadlineClock"/> (7 days), and each report says so
    /// (<c>UsingDefaultPolicy</c>). Supply the policy that your jurisdiction sets.
    /// </summary>
    public IDeadlinePolicy? DeadlinePolicy { get; init; }

    /// <summary>How close to its deadline an open request escalates. Null = 1 day.</summary>
    public TimeSpan? EscalateWithin { get; init; }

    /// <summary>The clock for receipt times, deadlines, lease expiry and the sweep's age test. Null = the system clock.</summary>
    public TimeProvider? Time { get; init; }

    /// <summary>Records each erased instance, so that a later seal or raise for it is refused. Wire the same
    /// tombstone into the <see cref="WorkflowSealer"/> of each flow.</summary>
    public IErasureTombstone? Tombstone { get; init; }

    /// <summary>The erasure metrics, including <c>soex.workflow.erasure.failures</c>.</summary>
    public WorkflowMetrics? Metrics { get; init; }

    /// <summary>Gets each failure that a pass contained to one instance. See <see cref="ErasureFailure"/>.</summary>
    public Action<ErasureFailure>? OnFailure { get; init; }

    /// <summary>How many times one termination tries <c>OnRetaining</c> before it holds the instance. At least 1.</summary>
    public int MaxRetainingAttempts { get; init; } = 3;

    /// <summary>The wait before each <c>OnRetaining</c> retry, given the attempt number. Null = the
    /// termination's default backoff.</summary>
    public Func<int, Task>? RetainingBackoff { get; init; }
}
