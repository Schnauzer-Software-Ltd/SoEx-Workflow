> [!IMPORTANT]
> This file was LLM generated and is pending editing by the project maintainer.

# How to trigger flows from outside

This guide shows how an external caller starts a flow and raises events on it. An external caller is
code that runs outside the place where you wired the flow. Two examples are the webhook of an identity
provider ("this account was verified") and a payment processor ("this card was updated").

An external caller holds only business identity, for example an org and an email, or a subscriber id.
The caller holds no instance handle. It has no knowledge of the steps of the flow.

You combine three parts into one small operation on your entrypoint:

1. A deterministic instance id.
2. A sealer for the seed.
3. A gateway.

## 1. Derive the instance id from business identity

The runtime journal keeps instance ids in clear text. Do not put PII in an instance id.
`DeterministicInstanceId` derives a PII-free instance id from business identity. It is stateless. The
code that starts the flow and the webhook that continues it months later derive the same id from the same
identity. Each side computes the id from the identity alone.

1. Call `DeterministicInstanceId.For` with a flow prefix and the business identity.

```csharp
string instanceId = DeterministicInstanceId.For("onboard", orgId, email);
// e.g. "onboard-3f9a1c0e7b2d48569f0a1c0e7b2d4856" — 32 hex chars, PII-free by construction
// (the suffix folds in the "onboard" prefix, so the same identity under a different flow gets a different id)
```

> The unkeyed `For` is confirmable. A person who holds a candidate identity can derive the id again. If
> the id must be unguessable, use `DeterministicInstanceId.Keyed(...)`. See
> [Authorize the gateway seam](authorize-the-gateway-seam.md).

## 2. Seal the first step with `WorkflowSealer`

A start needs a sealed seed. The component that reacts to the trigger usually cannot hold the dispatch
endpoint. `WorkflowSealer` does the seal operation only. It uses a key store, a serializer, and the name
of the step operation.

1. Create a `WorkflowSealer` with the key store, the serializer, and the operation name.
2. Call `Seal` with the instance id, the first step DTO, and the ambient bytes.

```csharp
var sealer = new WorkflowSealer(keys, serializer, nameof(IOnboardManager.Run));
byte[] seed = sealer.Seal(instanceId, new OnboardStep.Lookup(email), ambient);
```

## 3. Start and raise events through one interface

`IWorkflowGateway` is the client seam. Each adapter implements it.

1. Select the gateway for your runtime.
2. To submit a new instance, call `StartAsync` with the instance id and the seed.
3. To raise an event on a running instance, call `RaiseEventAsync` with the instance id and an event name.

```csharp
await gateway.StartAsync(instanceId, seed);                       // submit a new instance
await gateway.RaiseEventAsync(instanceId, "account-verified");    // raise a named event at a running one
```

These are the gateways for each runtime:

- `InProcWorkflowGateway<I>`
- `DurableTaskWorkflowGateway`
- `TemporalWorkflowGateway`
- `ElsaWorkflowGateway`
- `RestateWorkflowGateway`
- `ZeebeWorkflowGateway`

The interface is the same on each runtime. Start idempotency is different on each runtime. The behavior
of a raise before a wait is also different on each runtime. Before you use an edge behavior, read the
[per-adapter table in the runtime matrix](../reference/runtime-matrix.md#gateway-semantics).

## Raise an event with no payload

A bare event is an event with no payload. A portable wait can give a bare event its meaning in advance.
The `OnEvent` continuation of an event branch holds this meaning. At wait time, the framework seals the
`OnEvent` step and journals it, as for `OnTimeout`.

1. Give each event branch of `WaitForEvent` an `OnEvent` step.

```csharp
return new WorkflowAction.WaitForEvent(
    [new EventBranch("account-verified", new OnboardStep.Invite(email, reservationId))],  // the bare event arrived
    ttl,
    OnTimeout: new OnboardStep.Release(reservationId));                                    // the timer fired
```

2. Call `gateway.RaiseEventAsync(instanceId, "account-verified")` from the caller.

The wait resumes into the journaled `OnEvent` step. The caller sends the event name only. It needs no
knowledge of the flow and no key material.

If a branch has no `OnEvent`, a bare raise at it fails. The flow gave the bare event no meaning.

If a branch has an `OnEvent`, that step always runs. It runs for a bare raise and for a raise with data.
The step that the flow chose stays the next step.

To send data with the raise:

1. Seal the data with `SealEventData`.
2. Receive the data as a second parameter on your step operation.

See [Receiving data with an event](../reference/workflow-action.md#receiving-data-with-an-event).

If a branch has no `OnEvent`, the raised payload becomes the next step. Seal that step with `Seal`. In
this case only, the caller must know the flow well enough to write that step.

## Let more than one event resume a wait

A waiting instance can resume on more than one event. The wait has one branch for each event. Each branch
names its event and the step that a bare raise of that name starts. All branches race the timer.

1. Add one `EventBranch` for each event name to `WaitForEvent`.

```csharp
return new WorkflowAction.WaitForEvent(
    [
        new EventBranch("invite-accepted", new OnboardStep.Assign(reservationId, email)),
        new EventBranch("resend",          new OnboardStep.Invite(email, reservationId)),
    ],
    TimeSpan.FromHours(72),
    OnTimeout: new OnboardStep.Release(reservationId));
```

2. Order the branches by priority.
3. Raise events from the callers with the same call as before.

The name of the raised event selects the branch. Two callers with different meanings use different event
names. Thus, if an acceptance and a resend arrive together, the flow resumes on the correct branch.
The portable driver keeps the other raise for a later wait on that event name. Elsa is different: the
resume removes the bookmarks of the other branches, and the gateway rejects a later raise for them.

On each runtime that runs the portable flow, if two events can be delivered when the wait starts, the first
declared branch wins.

> [!CAUTION]
> On Restate, add a `Loop` after a repeatable branch. A Restate durable promise is write-once for each
> event name in each generation. Thus a branch fires once, even if callers raise it many times. A resend
> button is the usual example. The branch can fire again only if the flow takes a `Loop` after it handles
> the branch. See the
> [multi-branch row of the runtime matrix](../reference/runtime-matrix.md#gateway-semantics).

To make one raise idempotent:

1. Pass a stable `raiseId` to the raise.

   If you raise through the workflow utility, set `WorkflowEvent.RaiseId`.

The behavior is different on each runtime. See the
[idempotent-raise row of the matrix](../reference/runtime-matrix.md#gateway-semantics).

## Put it together

The trigger seam is an ordinary operation on your entrypoint. Callers give only the business identity.

1. Add a start operation that derives the id, seals the seed, and calls `StartAsync`.
2. Add one operation for each event that derives the id and calls `RaiseEventAsync`.

```csharp
public async Task<string> BeginOnboarding(string orgId, string email)
{
    string id = DeterministicInstanceId.For("onboard", orgId, email);
    await gateway.StartAsync(id, sealer.Seal(id, new OnboardStep.Lookup(email), AmbientFor(email)));
    return id;   // PII-free — safe to log, return, correlate
}

public Task AccountVerified(string orgId, string email) =>
    gateway.RaiseEventAsync(DeterministicInstanceId.For("onboard", orgId, email), "account-verified");
```

The `IMembershipManager` in the examples ([`examples/`](../../examples/README.md)) is the full version of
this seam. It runs on all six runtimes as an interactive web control panel.

## Next

- [Authorize the gateway seam](authorize-the-gateway-seam.md): enforce authorization at the gateway and
  make instance ids unguessable.
- [Triggering reference](../reference/triggering.md): the signatures.
- [The triggering seam](../explanation/the-triggering-seam.md): the design and its guarantees.
