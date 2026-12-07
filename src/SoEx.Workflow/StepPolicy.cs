namespace SoEx.Workflow;

/// <summary>
/// The serializable part of <see cref="WorkflowStepOptions"/>: what a replay-based runtime (Durable Task,
/// Temporal) carries in the instance's own input, so each instance keeps the step policy it started with and
/// every replay reads the same one. <see cref="WorkflowStepOptions.IsTerminal"/> is code, not data, so it does
/// not travel: on these runtimes every step failure retries up to the attempt limit.
/// </summary>
public sealed record StepPolicy(
    int MaxAttempts, TimeSpan FirstRetryDelay, double BackoffCoefficient, TimeSpan MaxRetryDelay, TimeSpan? StepTimeout)
{
    /// <summary>The policy of <paramref name="options"/>; <c>null</c> when <paramref name="options"/> is null.</summary>
    public static StepPolicy? From(WorkflowStepOptions? options) => options is null
        ? null
        : new(options.MaxAttempts, options.FirstRetryDelay, options.BackoffCoefficient, options.MaxRetryDelay, options.StepTimeout);

    /// <summary>The step options this policy describes (with no terminal-exception rule).</summary>
    public WorkflowStepOptions ToOptions() => new()
    {
        MaxAttempts = MaxAttempts,
        FirstRetryDelay = FirstRetryDelay,
        BackoffCoefficient = BackoffCoefficient,
        MaxRetryDelay = MaxRetryDelay,
        StepTimeout = StepTimeout,
    };
}
