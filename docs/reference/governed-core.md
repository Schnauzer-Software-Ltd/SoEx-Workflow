> [!IMPORTANT]
> This file was LLM generated and is pending editing by the project maintainer.

# Reference: the governed core

The governed core is the set of `SoEx.Workflow` types that both consumption models use. The types are in
three namespaces:

- `SoEx.Workflow`: the core types.
- `SoEx.Workflow.Runtime.InMemory`: the in-memory implementations.
- `SoEx.Transport.Workflow`: the workflow binding, transport, channel, endpoint, and `WorkflowListeners`.
  The `SoEx.Transport.Workflow` package holds this namespace. It is one of the `SoEx.Transport.*`
  transports.

## `GovernedStep<I>`

`GovernedStep<I>` dispatches your step component one time through the SoEx pipeline. The path is: endpoint
pipeline → `DefaultDispatcher` → `component.<op>(typedDto)`. For each step, `GovernedStep<I>` does these
operations:

- It mints the per-instance key.
- It indexes the subject.
- If you wire an idempotency store, it applies each step effect one time for each
  `(InstanceId, DtoType, Sequence)` triple. An at-least-once redelivery thus causes one effect.
- If you wire a lease registry, it renews the lease of the instance after the step completes. If the
  renewal fails, the step result stands: the step ran, and a retry would run its effect again. The
  framework reports the failure to `onFailure` (stage `lease-renew`) and to the
  `soex.workflow.erasure.failures` metric. The instance keeps its earlier lease until the next step
  renews it, so the sweep can end a long wait early. Alert on the metric.

```csharp
public GovernedStep<I>(
    IWorkflowDispatch endpoint,
    IMessageSerializer serializer,
    IIdempotencyStore? idempotency,
    IInstanceKeyStore keys,
    ISubjectIndex index,
    string? operationName = null,
    ISubjectMatcher? subjectMatcher = null,
    bool clearJournalResult = false,
    WorkflowMetrics? metrics = null,
    IErasureTombstone? tombstone = null,
    IInstanceLeaseRegistry? leases = null,
    InstanceLeaseOptions? leaseOptions = null,
    TimeProvider? time = null,
    Action<ErasureFailure>? onFailure = null) where I : class;
```

| Member | Description |
|---|---|
| `Task<TResult> ExecuteAsync<TResult>(StepContext ctx, object stepDto, byte[]? sealedEventData = null)` | Dispatches one governed step. Returns the typed result `TResult` of the component. A non-generic overload returns `Task<object?>`. A native flow gives the sealed event data here after it receives an event. The second parameter of the step operation receives that data. |
| `byte[] SealStep(string instanceId, object stepDto, byte[]? ambientContext = null)` | Mints the key on first use. Seals a step DTO with that key. Returns the sealed seed or payload. |
| `byte[] SealEventData(string instanceId, object eventData)` | Seals raise-time event data with the key of a live instance. It does not mint a key. If the instance was erased, or has no live key (it never started, or it finished), it throws `WorkflowInstanceNotFoundException`. A raiser uses this form to give data to the continuation that the flow declared. If the step operation has no parameter for event data, or the data is not of the declared type, the method throws `InvalidOperationException`. |
| `bool AcceptsEventData` | Is `true` if the step operation declares the second parameter. |
| `T UnsealStep<T>(string instanceId, byte[] sealedEnvelope)` | Decrypts a sealed payload to a typed DTO. The key must be live. |
| `byte[]? AmbientOf(string instanceId, byte[] sealedEnvelope)` | Gets the ambient bytes from a sealed payload. After the crypto-shred of the key, it throws. The shipped key stores throw `InvalidOperationException`. |
| `byte[]? EnrollSubjects(string instanceId, byte[]? ambient, WorkflowAction action)` | Adds the subjects that an action declared to the subject context of the step. Indexes them immediately. Returns the ambient bytes that seal each continuation after this step. A portable driver calls this method after the step returns. The call comes before the driver guards or flattens the action. See [`WorkflowAction`](workflow-action.md#enrolling-a-subject-the-step-learned). |
| `IMessageSerializer Serializer` | The serializer of this step. |

`operationName` selects the step operation of a contract with more than one operation. Omit it for a
contract with one operation. If you omit it and the contract has more than one operation, the constructor
throws `InvalidOperationException`. `subjectMatcher` replaces the default clear-text guard. See
[Customize PII detection](../how-to/customize-pii-detection.md).

`clearJournalResult` controls a business result that is not `null`. A native step operation returns a
business result, and the runtime journals that result in clear text. The default is `false`: the step
throws `InvalidOperationException` if it returns a business result that is not `null`. Set it to `true`
only after you make sure that the result contains no PII. The guard then scans the result for known
subjects. A `WorkflowAction` is not a business result, so this setting has no effect on the portable flow.

`leases` and `leaseOptions` set the lease that each completed step gives its instance. The default of
`leaseOptions` is `InstanceLeaseOptions.Default`: `Idle` is 1 day and `WaitMargin` is 1 hour. `time` is the
clock for the lease. `onFailure` gets a lease renewal that failed (see above). A native step can set its own lease with
[`StepContext.Lease`](#stepcontext). See [Give each instance a lease](../how-to/run-erasure-maintenance.md#give-each-instance-a-lease).

A step operation has one or two parameters. The first parameter is the step DTO. The optional second
parameter is the event data that a raise can carry. The framework builds an argument array with these two
slots. The constructor of `GovernedStep` rejects a step operation with a different number of parameters.
This check occurs when you build the `GovernedStep`, before the first step of a live instance.

`IGovernedStep` is the non-generic facet of `GovernedStep<I>`. It holds these members:

- `OperationName` and `AcceptsEventData`
- the guards for the instance id, the result, and the visible names
- `SealStep`
- `SealEventData`
- `AmbientOf`, `UnsealStep`, and `SubjectIds`
- `EnrollSubjects`
- `KeyFor` and `DispatchGovernedAsync`
- `Serializer`

The shipped host builders accept `IGovernedStep`. A host that drives many entrypoints can thus keep all of
them as one type.

### Scope of the guard

The default matcher finds a known subject id that occurs literally as a substring. It examines
runtime-visible names and serialized results. The scan ignores case. It thus finds an id in a different
case also. The scan of serialized bytes ignores ASCII case only. These limits apply to the default matcher:

- If a serializer escapes characters as `\uXXXX`, the literal byte match fails. For a result, a second
  pass decodes `\uXXXX`, normalizes the text (NFKC), and scans it again.
- The matcher finds known subjects only. An unknown PII value or a value derived from PII stays undetected.

For stricter detection, give a stricter `subjectMatcher`, for example a regex, NER, or a denylist. The
[runtime matrix](runtime-matrix.md) lists the clear-text values that the guard examines on each adapter.
These values include the instance id, the workflow result, and the event names of a portable wait. A
portable timer (`Delay` or a `WaitForEvent` timeout) has a duration and no name. The guard thus has no
timer value to examine. In a native flow, your orchestrator names its own events and timers. The guard
does not see these names. For the full list, see
[what is sealed vs guarded](../explanation/crypto-shred-and-erasure.md#what-is-sealed-vs-guarded).

## `GovernedTermination`

`GovernedTermination` runs the termination lifecycle for erasure. The sequence is:

1. `OnRetaining`.
2. Remove the lease of the instance, if you wired a lease registry.
3. Record the tombstone, for an erasure, if you wired a tombstone.
4. Destroy the key (crypto-shred).
5. Prune the subject index.
6. Clear the held entry of the instance, if you wired a held registry.
7. `OnTerminated`.

If `OnRetaining` fails three times, the lifecycle goes from `OnRetaining` to `OnRetentionHeld`. The
framework keeps the key. A throw from `OnTerminated` or `OnRetentionHeld` does not change the recorded
outcome. `onFailure` receives it. See [when a hook fails](erasure-events.md#when-a-hook-fails).

```csharp
public GovernedTermination(
    IErasureEvent? contracts,
    IInstanceKeyStore keys,
    ISubjectIndex index,
    IHeldInstanceRegistry? heldRegistry = null,
    WorkflowMetrics? metrics = null,
    IErasureTombstone? tombstone = null,
    IInstanceLeaseRegistry? leases = null,
    Action<ErasureFailure>? onFailure = null);

public Task<TerminationOutcome> TerminateAsync(string instanceId, IdempotencyKey key, TerminationTrigger trigger);
public Task<TerminationOutcome> QuarantineAsync(string instanceId, IdempotencyKey key, int attempts, Exception error);
```

`QuarantineAsync` parks a failed instance. It keeps the key and does not crypto-shred. It records the
instance as held (`HeldKind.Parked`) and calls `OnRetentionHeld`. A driver calls it when a step fails. If
the instance is already held for retention (its run ended and `OnRetaining` failed), `QuarantineAsync`
keeps that retention hold. The re-drive can finish a retention hold; it skips a park.

`contracts` is a SoEx client of `IErasureEvent`. Resolve the client from the host. The client sends each
erasure event into the host of your component as a request. Inside that request, an erasure event can call
the components of your component through their proxies. The [wiring sequence](#the-wiring-sequence) shows
the client.

`TerminationTrigger` gives the cause of the termination: `NaturalCompletion` or `ErasureRequest`.
`TerminationOutcome` has two values:

- `Terminated`: the framework destroyed the key and pruned the index.
- `Held`: the retention extraction failed after the retry limit, or a step failed and the framework
  parked the instance. The framework keeps the key. A retention hold waits for an audited re-drive. A
  parked instance waits for an intentional termination.

## `StepContext`

`StepContext` is the durable identity of a step. `ExecuteAsync` receives it.

```csharp
public readonly record struct StepContext(string InstanceId, long Sequence, byte[]? AmbientContext = null)
{
    public TimeSpan? Lease { get; init; }
}
```

`InstanceId` and `Sequence` come from the context of the runtime. `(InstanceId, Sequence)` is also part of
the idempotency triple. A redelivered step thus applies its effect one time.

`Lease` is the idle time of the instance after this step completes. If `Lease` is `null`, the step gets the
`Idle` value of the `leaseOptions` of the `GovernedStep` (1 day by default). The framework uses `Lease` only
when you wire a lease registry. Its value must be more than zero. If it is not, `ExecuteAsync` throws
`ArgumentOutOfRangeException`.

## `StepMetadata`

`StepMetadata` holds the step facts that the framework uses. The framework reads these facts from the
envelope. Your payload stays opaque to the framework. The facts are `InstanceId`, `Sequence`, `DtoType`,
`SubjectIds`, `WorkflowManaged`, and the `IdempotencyKey` triple.

## Hosting types

| Type | Description |
|---|---|
| `WorkflowBinding<I>(string subSystem)` | A standard SoEx binding that hosts your step component. Put it in your topology. |
| `WorkflowListeners` | Collects the endpoints when the host starts. `ForAddress(binding.Transport.Address.Uri)` returns the bound `IWorkflowDispatch`. |
| `WorkflowRegistration.RequireErasureEvent(Type)` | Throws at wiring time if the component does not implement `IErasureEvent`. |
| `WorkflowEnvelope.AmbientFor(IMessageSerializer, SubjectContext?)` | Makes the ambient bytes that carry a subject. Returns `byte[]?`. |
| `WorkflowKnownTypes.Framework` | The framework types to declare to the serializer of the host, together with your step DTOs. See [choose a serializer](../how-to/choose-a-serializer.md). |

## The wiring sequence

The wiring sequence has six parts. Do them in this order:

1. Make sure that the component implements `IErasureEvent`, with `WorkflowRegistration.RequireErasureEvent`.
2. Host the component on `WorkflowBinding<I>` and on `InProcBinding<IErasureEvent>`. Add a client of
   `IErasureEvent` to the system.
3. Start the host.
4. Resolve the endpoint, the serializer, and the `IErasureEvent` client.
5. Build the `GovernedStep`.
6. Build the `GovernedTermination` on the client.

```csharp
IInstanceKeyStore keys  = new InMemoryInstanceKeyStore();
ISubjectIndex     index = new InMemorySubjectIndex();
IIdempotencyStore idem  = new InMemoryIdempotencyStore();
IInstanceLeaseRegistry leases = new InMemoryInstanceLeaseRegistry();   // optional: share it with the sweep

WorkflowRegistration.RequireErasureEvent(typeof(OnboardManager));     // fail fast, before the host starts

var listeners = new WorkflowListeners();
var binding   = new WorkflowBinding<IOnboardManager>("onboarding");   // the governed steps arrive here
var erasure   = new InProcBinding<IErasureEvent>("onboarding");      // the erasure events arrive here
var services  = new ServiceCollection();
services.AddSingleton(listeners);
services.AddSingleton<IContextFlowPolicy, SubjectContextFlowPolicy>();

var topology = new SoEx.Topology.System   // qualified — `Host` below is Microsoft's host builder
{
    Defaults = new DefaultPipeline(),
    SubSystems =
    [
        new SoEx.Topology.SubSystem
        {
            Name = "onboarding",
            EntryPoint = new SoEx.Topology.Host
            {
                Implementation = typeof(OnboardManager),
                Endpoints = [binding, erasure], Proxies = [], ServiceCollection = services,
            },
            Components = [],
        },
    ],
    Clients = [new SoEx.Topology.Client<IErasureEvent> { SubSystem = "onboarding", Service = erasure }],
};
var knownTypes = new KnownTypes([.. WorkflowKnownTypes.Framework /* , your step DTOs */]);
var builder = Host.CreateApplicationBuilder();
InProcExtensions.InProcClientWithSpan(builder.Services, services);
builder.SoEx(topology, knownTypes);
IHost host = builder.Build();
host.Start();                                                          // endpoint registers as the host starts

IWorkflowDispatch endpoint = listeners.ForAddress(binding.Transport.Address.Uri);   // resolve AFTER Start
var serializer = host.Services.GetRequiredService<IMessageSerializer>();
IErasureEvent erasureEvents = host.Services.GetRequiredService<IErasureEvent>();   // the SoEx client

var step        = new GovernedStep<IOnboardManager>(endpoint, serializer, idem, keys, index,
                                                    leases: leases);           // optional: instance leases
var termination = new GovernedTermination(erasureEvents, keys, index, leases: leases);
```

Resolve the endpoint only after `host.Start()`. The endpoint registers in `WorkflowListeners` when the
host starts. The snippet is the full composition. It includes the `RequireErasureEvent` guard. You can put
this composition into a helper that returns `(step, termination)`.

The snippet sets `Defaults` to the stock `DefaultPipeline`. The serializer of that pipeline is
System.Text.Json. The snippet thus gives the known types. For a different serializer, set `Defaults` to a
pipeline with that serializer. See [choose a message serializer](../how-to/choose-a-serializer.md).

## Related pages

- [Governance services](governance-services.md): `IInstanceKeyStore`, `ISubjectIndex`,
  `IIdempotencyStore`.
- [Erasure events](erasure-events.md): `IErasureEvent` and its context types.
- [`WorkflowAction`](workflow-action.md): the return value of the portable flow.
