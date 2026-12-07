namespace SoEx.Workflow.Runtime.InMemory;

/// <summary>
/// The in-memory, null-durability runtime — the Tier-1 baseline runtime. State, the
/// step sequence, driver-owned events, and a time-skipping clock all live in process
/// memory; nothing survives a restart (by design). The clock is advanced explicitly
/// (<see cref="Advance"/>) so durable timers fire instantly under test.
/// </summary>
public sealed class InMemoryWorkflowRuntime(string instanceId, TimeProvider? time = null) : IWorkflowRuntime
{
    // Parked: the driver waits for a raise or a timer. Set by Parking, cleared when a raise or a timer resumes
    // the driver. _parkedSignal completes at the next park. A raise resumes the driver only for a name it waits on
    // (an earlier wait can leave a waiter registered for another name), and a timer only if the driver set it for
    // this park (_resumes counts the resumes; each timer records the count when it was set).
    private bool _isParked;
    private HashSet<string> _parkedOn = [];
    private long _resumes;
    private TaskCompletionSource _parkedSignal = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private readonly Dictionary<string, object?> _state = [];
    private long _sequence;

    // Events and timers are reached from outside the driver's own flow (a gateway raises events,
    // a test advances time, while the driver runs concurrently), so guard them with one lock.
    private readonly Lock _gate = new();
    private readonly Dictionary<string, TaskCompletionSource<byte[]>> _waiters = [];
    // Raises that arrived before a wait took them, in arrival order for each event name. Each raise is a
    // business event, so a second raise of one name waits behind the first instead of replacing it.
    private readonly Dictionary<string, Queue<byte[]>> _delivered = [];

    // Raise ids already handled for this instance — the per-instance dedup state for idempotent raises.
    // A re-raise carrying a handled id is dropped; ids persist across generations (an id is a business
    // idempotency token, not a per-generation one), so a retried raise stays a no-op.
    private readonly HashSet<string> _handledRaiseIds = [];

    private readonly List<PendingTimer> _timers = [];
    private TimeSpan _clock;

    public string InstanceId { get; } = instanceId;

    public long NextSequence() => _sequence++;

    public Task DelayAsync(TimeSpan delay)
    {
        if (time is not null)
        {
            // A real timer on the supplied clock (Advance does not move it).
            long setAt;
            lock (_gate) { setAt = _resumes; }
            return Task.Delay(delay, time).ContinueWith(
                _ => { lock (_gate) { if (setAt == _resumes) { Resumed(); } } },
                CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }

        lock (_gate)
        {
            var timer = new PendingTimer(_clock + delay, _resumes);
            _timers.Add(timer);
            return timer.Task;
        }
    }

    public Task<byte[]> WaitForEventAsync(string eventName)
    {
        lock (_gate)
        {
            if (_delivered.TryGetValue(eventName, out Queue<byte[]>? buffered))
            {
                byte[] first = buffered.Dequeue();
                if (buffered.Count == 0)
                {
                    _delivered.Remove(eventName);
                }

                return Task.FromResult(first);
            }

            if (!_waiters.TryGetValue(eventName, out TaskCompletionSource<byte[]>? waiter))
            {
                _waiters[eventName] = waiter = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
            }

            return waiter.Task;
        }
    }

    public Task RaiseEventAsync(string instanceId, string eventName, byte[] payload, string? raiseId = null)
    {
        if (instanceId == InstanceId)
        {
            TaskCompletionSource<byte[]>? waiter;
            lock (_gate)
            {
                // Idempotent raise: a re-raise carrying an already-handled id is dropped, so it cannot
                // satisfy a wait twice. A raise with no id (or a new id) falls through and delivers.
                if (raiseId is not null && !_handledRaiseIds.Add(raiseId))
                {
                    return Task.CompletedTask;
                }

                if (_waiters.Remove(eventName, out waiter))
                {
                    if (_parkedOn.Contains(eventName))
                    {
                        Resumed();
                    }
                }
                else
                {
                    if (!_delivered.TryGetValue(eventName, out Queue<byte[]>? queue))
                    {
                        _delivered[eventName] = queue = new Queue<byte[]>();
                    }

                    queue.Enqueue(payload);
                }
            }

            waiter?.SetResult(payload);
        }

        return Task.CompletedTask;
    }

    /// <summary>Advances the in-memory clock, firing any timers whose deadline has passed (each fires once).</summary>
    public void Advance(TimeSpan by)
    {
        List<PendingTimer> due;
        lock (_gate)
        {
            _clock += by;
            due = [.. _timers.Where(t => t.TryClaim(_clock))];
            if (due.Any(t => t.SetAt == _resumes))
            {
                // Before the timers complete: the driver they resume may park again at once.
                Resumed();
            }
        }

        foreach (PendingTimer timer in due)
        {
            timer.Fire();
        }
    }

    /// <inheritdoc />
    public void Parking(IReadOnlyCollection<string> eventNames)
    {
        TaskCompletionSource signal;
        lock (_gate)
        {
            _isParked = true;
            _parkedOn = [.. eventNames];
            signal = _parkedSignal;
        }

        signal.TrySetResult();
    }

    /// <summary>Completes when the driver is parked: at once if it is parked now, otherwise at its next park.</summary>
    public Task ParkedAsync()
    {
        lock (_gate)
        {
            return _isParked ? Task.CompletedTask : _parkedSignal.Task;
        }
    }

    // Call under _gate: a raise or a timer resumed the driver, so the next ParkedAsync waits for the next park.
    private void Resumed()
    {
        _resumes++;
        if (_isParked)
        {
            _isParked = false;
            _parkedSignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }

    public T? GetState<T>(string key) => _state.TryGetValue(key, out object? value) ? (T?)value : default;

    public void SetState<T>(string key, T value) => _state[key] = value;

    public bool ShouldContinueAsNew { get; private set; }

    public byte[]? CarryState { get; private set; }

    public void ContinueAsNew(byte[] carryState)
    {
        ShouldContinueAsNew = true;
        CarryState = carryState;
    }

    private sealed class PendingTimer(TimeSpan fireAt, long setAt)
    {
        public long SetAt => setAt;

        private readonly TaskCompletionSource _tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private bool _fired;

        public Task Task => _tcs.Task;

        // Call under the runtime's lock: true once, when the timer is due.
        public bool TryClaim(TimeSpan now)
        {
            if (_fired || fireAt > now)
            {
                return false;
            }

            _fired = true;
            return true;
        }

        public void Fire() => _tcs.TrySetResult();
    }
}
