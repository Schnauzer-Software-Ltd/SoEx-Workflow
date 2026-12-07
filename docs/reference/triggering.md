> [!IMPORTANT]
> This file was LLM generated and is pending editing by the project maintainer.

# Reference: triggering

The triggering types start a flow and send events to it. A caller uses the business identity alone.
Namespace: `SoEx.Workflow`. For the procedures, see
[Trigger flows from outside](../how-to/trigger-flows-from-outside.md). For the behavior of each runtime,
see the [gateway-semantics matrix](runtime-matrix.md#gateway-semantics).

## `DeterministicInstanceId`

`DeterministicInstanceId` derives a PII-free instance id from the business identity. It is stateless. The
start side and the continue side derive the same id from the same identity.

```csharp
public static string For(string prefix, params string[] parts);                            // unsalted SHA-256, 128-bit hex
public static string Keyed(ReadOnlySpan<byte> secret, string prefix, params string[] parts); // HMAC-SHA256 under a shared secret
```

| Member | Property | Use when |
|---|---|---|
| `For` | Public and confirmable. A person who has the identity can derive the id again. | The start and continue sides have no shared secret. |
| `Keyed` | Only a holder of the secret can derive or confirm the id. | A person who knows the identity must not be able to guess the id. |

## `WorkflowSealer`

`WorkflowSealer` is a seal-only type. Use it in trigger code that cannot hold the dispatch endpoint.

```csharp
public WorkflowSealer(IInstanceKeyStore keys, IMessageSerializer serializer, string operationName,
    IErasureTombstone? tombstone = null, Type? contract = null);
public byte[] Seal(string instanceId, object stepDto, byte[]? ambientContext = null);
public byte[] SealEventData(string instanceId, object eventData);
```

- `Seal` seals a step DTO. Use it for a seed. Also use it for the next step of a raise at a branch
  without an `OnEvent`.
- `SealEventData` seals event data for a raise at a branch with an `OnEvent`. It needs the entrypoint
  contract. It checks that the operation declares a second parameter of the type of the data.
- If a `tombstone` is wired and the instance was erased, both methods refuse to mint the key.

## `IWorkflowGateway`

`IWorkflowGateway` is the client seam. Each adapter implements it.

```csharp
public interface IWorkflowGateway
{
    Task StartAsync(string instanceId, byte[] sealedSeed);
    Task RaiseEventAsync(string instanceId, string eventName, byte[]? sealedPayload = null, string? raiseId = null);
}
```

- `StartAsync` starts a new instance.
- `RaiseEventAsync` raises a named event at a running instance. A portable wait resumes into the `OnEvent`
  step of the branch. That step receives the data of the raise as event data. At a branch without an
  `OnEvent`, the raised payload becomes the next step.
- A stable `raiseId` makes one specific raise idempotent. Each runtime implements this differently. See the
  matrix.

| Runtime | Gateway | Notes |
|---|---|---|
| InProc | `InProcWorkflowGateway<I>` | Portable flow only. Owns the instance registry. The optional `options` set the step policy, and the optional `time` runs the timers on that clock (with no clock, the timers fire only on `Advance`). `ParkedAsync(id)` completes when the instance waits for an event or a timer, or ends. `CompletionAsync(id)` returns a task that completes with the serialized result of the instance. |
| Durable Task | `DurableTaskWorkflowGateway` | Uses the portable flow by default. For a native orchestration, give its name and an input factory. |
| Temporal | `TemporalWorkflowGateway` | Uses a client and a task queue. `StartAsync` starts the portable flow. A raise sends the `RaiseEvent(name, payload, raiseId)` signal. A native workflow that receives gateway raises exposes a signal with the same name and shape. |
| Elsa | `ElsaWorkflowGateway` | Starts a definition with the instance id as the correlation id. Resumes the parked bookmark by correlation. A `raiseId` needs an `IIdempotencyStore` on the gateway. Without a store, a raise with a `raiseId` throws `NotSupportedException`. If the bookmark store cannot find the bookmark yet, the raise throws `WorkflowRaiseNotDeliveredException`. See [Retry a raise that was not delivered](#retry-a-raise-that-was-not-delivered). |
| Restate | `RestateWorkflowGateway` | Uses the ingress HTTP API. Crosses the language boundary into the Restate sidecar. The sidecar resolves a write-once durable promise for each event name. Thus it delivers only the first raise of an event name in each generation. The `raiseId` is advisory. |
| Camunda 8 / Zeebe | `ZeebeWorkflowGateway` | Native flow only. `StartAsync` creates a BPMN process instance. `StartByMessageAsync` removes a duplicate start by message id within a TTL. `RaiseEventAsync` publishes a correlated message. |

### Retry a raise that was not delivered

`WorkflowRaiseNotDeliveredException` reports a raise with no effect. The instance waits on the event, and
the runtime resumed nothing. A retry of that raise is safe. The gateway records a raise only after it
delivers the raise. The deduplication thus accepts a retry with the same `raiseId`.

On Elsa, the cause is a bookmark store that lags behind the instance. The instance saves its bookmarks when
it parks. Some persistence providers update their bookmark queries a short time after the write. A raise
immediately after a park can then find no bookmark.

Catch the exception. Retry the raise after a short delay:

```csharp
try
{
    await gateway.RaiseEventAsync(instanceId, "account-verified", raiseId: "verified");
}
catch (WorkflowRaiseNotDeliveredException)
{
    // The raise had no effect. Retry it later with the same raise id.
}
```

A Manager calls `SubSystem.IWorkflowUtility` through a proxy. The proxy does not carry the exception to
the Manager. Thus the utility catches `WorkflowRaiseNotDeliveredException` and returns
`RaiseOutcome(Delivered: false)`. Other failures stay exceptions. Read the outcome. Retry the raise after a
short delay:

```csharp
RaiseOutcome outcome = await utility.RaiseEventAsync(
    new WorkflowEvent("onboard", instanceId, "account-verified") { RaiseId = "verified" });
if (outcome.InstanceNotFound)
{
    // Nothing runs under this id. Do not retry.
}
else if (!outcome.Delivered)
{
    // The raise had no effect. Retry it later with the same raise id.
}
```

A running instance has a live key. If the instance has no live key, the utility does not call the gateway,
with or without `Data`. It returns `RaiseOutcome(Delivered: false, InstanceNotFound: true)`. This occurs when
the instance never started, when it finished, or when it was erased. The answer is the same on each runtime.
A retry does not help. A raise with `Data` is sealed under the key of the instance. The seal does not make a
new key for an instance with no key: a new key would never be destroyed. `WorkflowSealer.SealEventData` and
`GovernedStep.SealEventData` throw `WorkflowInstanceNotFoundException` in this case.

## `IGatewayAuthorizer`

`IGatewayAuthorizer` is an optional check. Each gateway calls it before a start or a raise. If it throws,
the gateway rejects the operation. Without an authorizer, the gateway permits all operations.

```csharp
public interface IGatewayAuthorizer
{
    Task AuthorizeStartAsync(string instanceId);
    Task AuthorizeRaiseEventAsync(string instanceId, string eventName);
}
```

See [Authorize the gateway seam](../how-to/authorize-the-gateway-seam.md).

## `GatewaySealGuard`

`GatewaySealGuard` is an optional guard. Each gateway calls it after authorization and before it gives
anything to the runtime. Wire it on each gateway that a network can reach. Without a guard, the gateway
sends the bytes to the runtime unchecked.

```csharp
public GatewaySealGuard(IMessageSerializer serializer, ISubjectIndex index, ISubjectMatcher? matcher = null, Type? contract = null);
public void GuardRaiseId(string instanceId, string? raiseId);
public void RequireSealed(byte[]? bytes, string what);
```

- `RequireSealed` rejects a seed or a raise payload that deserializes as a plaintext workflow envelope.
  This is a shape check. The seal remains the boundary.
- `GuardRaiseId` rejects a raise id that contains a known subject of the instance in the index. The
  runtime journals the raise id in clear text.

## `SubSystem.IWorkflowUtility`

`SubSystem.IWorkflowUtility` is the face through which a Manager drives a flow. A peer component calls it
through a proxy. The utility holds the gateway and the sealer of each flow in a `WorkflowSeam`. Your
composition root connects each flow on that seam. A Manager uses this face only. Namespace:
`SoEx.Method.Workflow.SubSystem`.

```csharp
public interface IWorkflowUtility
{
    Task<StartOutcome> StartAsync(string flowKey, string instanceId, string subject, object firstStep);
    Task<RaiseOutcome> RaiseEventAsync(WorkflowEvent raise);
    Task<string[]> SubjectsForAsync(string instanceId);
    Task<string[]> InstancesForAsync(string flowKey, string subject);
}
```

| Member | Use when |
|---|---|
| `StartAsync` | You start a flow. It seals `firstStep` with the per-instance key. It binds `subject` as the ambient. It returns `AlreadyExists` as data, with no exception. A duplicate start from a derived id is the usual case. The answer must go back through the proxy. |
| `RaiseEventAsync` | You continue a parked flow with a business event. The flow resumes into the continuation that it sealed at wait time. The caller thus needs no knowledge of the flow. A `WorkflowEvent` names the flow, the instance, and the event. [`WorkflowEvent`](#workflowevent) describes its optional parts. It returns `Delivered` and `InstanceNotFound` as data. `Delivered` is `false` when the runtime resumed nothing. `InstanceNotFound` is `true` when no instance runs under the id. The answer must go back through the proxy. |
| `SubjectsForAsync` | You need the subjects that the index still maps to an instance. The main use is a must-retain carve-out in `OnRetaining`. It opens a blob sealed with the per-instance key. After the crypto-shred of the instance, it thus returns no subjects. |
| `InstancesForAsync` | You need the instances of this flow that hold a subject. It is the reverse of `SubjectsForAsync`. |

### `WorkflowEvent`

`WorkflowEvent` is the raise that a Manager sends. The constructor takes the parts that each raise needs.
The optional parts are init properties. Set only the parts that you need.

```csharp
public sealed record WorkflowEvent(string FlowKey, string InstanceId, string Name)
{
    public object? Data { get; init; }
    public string? RaiseId { get; init; }
}

await utility.RaiseEventAsync(new WorkflowEvent("onboard", id, "account-verified") { RaiseId = "verified" });
```

| Member | Use when |
|---|---|
| `FlowKey`, `InstanceId`, `Name` | Always. The runtime journals the name in clear text. The utility thus rejects a `Name` that contains a known subject of the instance in the index. |
| `Data` | The raiser knows a fact that the flow cannot know. The utility seals the data with `SealEventData` under the per-instance key. The step operation of the flow must declare a second parameter for the data. If that parameter is missing, the seal rejects the raise with `InvalidOperationException`, and the raise does not go to the runtime. On an allow-listed serializer, add the type of the data to `KnownTypes`. |
| `RaiseId` | The same event can arrive more than one time, for example from a webhook that retries. A repeat of an id that the instance handled returns with no second resume of the flow. Each route that raises the same event must send the same id. The runtime journals the id in clear text. The utility thus rejects an id that contains a known subject of the instance in the index. Each runtime implements this differently. On Elsa, the gateway needs an `IIdempotencyStore`. On Restate, the id is advisory. See the [idempotent-raise row of the matrix](runtime-matrix.md#gateway-semantics). |

A `RaiseId` removes duplicates of a delivered raise only. It does not change what a runtime does with a raise
that arrives before the instance waits for the event. Some runtimes buffer that raise. Elsa rejects it. See
the [raise-before-the-wait row of the matrix](runtime-matrix.md#gateway-semantics).

### When to use `InstancesForAsync`

Derivation is the primary route to an instance id. `DeterministicInstanceId` derives the id again from the
business identity alone, with no store and no lookup. Use `InstancesForAsync` only when derivation cannot
find the instance. This is the case for a subject that the flow found during its run. See
[`WorkflowAction`](workflow-action.md#enrolling-a-subject-the-step-learned). The id comes from the start
subject of the flow. A derivation from the later subject thus cannot find it.

These rules apply to the scope of `InstancesForAsync`:

- The scope is one flow key. The index holds all flows and all components that share a utility. The scope
  keeps the instances of a peer out of the result.
- The scope uses the `{flowKey}-{hex}` form that `DeterministicInstanceId` mints. The method reads the flow
  of an instance from this form. It omits an instance id of a different form and gives no error. This short
  answer is safe. To include an instance in the results, derive its id with `DeterministicInstanceId`.
- Your composition root must connect the flow on the `WorkflowSeam` (`WorkflowSeam.Connect`). Otherwise the
  method throws `InvalidOperationException`. `StartAsync` and `RaiseEventAsync` have the same admission rule.

`InstancesForAsync` answers after the crypto-shred, until the termination prunes the edges. It matches the
one-way lookup token of the subject. It opens no sealed blob.

The [erasure API](erasure-api.md) describes the operational face: `RequestEraseAsync` and the maintenance
passes.
