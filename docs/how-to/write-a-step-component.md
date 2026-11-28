> [!IMPORTANT]
> This file was LLM generated and is pending editing by the project maintainer.

# How to write a step component

A step component is a SoEx component. It does the work of one step at a time. Both consumption models
use a step component. This guide shows the parts that are the same in the two models:

- make the step DTOs
- write the component
- attach the subjects
- implement the erasure events

The two models differ in one part of the component: the return type of the step operation.

- In the portable flow, the step operation returns a
  [`WorkflowAction`](../reference/workflow-action.md).
- In a native flow, the step operation returns a business result. The runtime journals that result in
  clear text. Thus `GovernedStep` refuses a business result that is not `null`, unless you build it with
  `clearJournalResult: true`. See [the governed core](../reference/governed-core.md#governedstepi).

## 1. Model the steps as DTOs

1. Make one DTO for each step.

   A step DTO holds the data for one step. The driver or the runtime sets the order of the steps.
2. Put the DTOs in a sealed hierarchy.

   With a sealed hierarchy, the dispatch covers all the step types.

```csharp
public abstract record OnboardStep
{
    public sealed record Lookup(string Email) : OnboardStep;
    public sealed record Invite(string Email, string ReservationId) : OnboardStep;
    public sealed record Assign(string ReservationId, string User) : OnboardStep;
    public sealed record Release(string ReservationId) : OnboardStep;   // compensation
}
```

## 2. Write the component

1. Define a contract with one step operation. The operation takes your step DTO.

   You choose the name of the operation. The framework finds the operation in the contract.

```csharp
using SoEx.Workflow;

public sealed record StepOutcome(string Step, int Effect);

public interface IOnboardManager
{
    Task<StepOutcome> Run(OnboardStep step);   // native: a business result (needs clearJournalResult: true)
    // (portable model: Task<WorkflowAction> Run(OnboardStep step); — everything else is identical)
}
```

2. If an event can resume a step, and the raiser has data for that step, add a second parameter.

   Examples of such data: the person who accepted an invite, or the amount that cleared.

```csharp
Task<StepOutcome> Run(OnboardStep step, InviteAccepted? accepted = null);
```

When a raise with data resumes the step, the second parameter holds that data. The value applies to
that one dispatch. In all other calls, the value is null.

A step operation has one of two shapes:

- the step DTO
- the step DTO, then its event data

When you build the `GovernedStep`, its constructor refuses all other shapes with
`InvalidOperationException`. See
[Receiving data with an event](../reference/workflow-action.md#receiving-data-with-an-event).

> [!CAUTION]
> Declare the event-data parameter before you raise data at the operation. If the operation has no
> parameter for it, `SealEventData` throws. If data sealed by a build that has the parameter reaches
> an instance that runs a build without it, the step fails and the instance parks. The instance keeps
> its key. The framework cannot resume it.

3. Implement the contract as a usual component.

   SoEx calls your operation by name with the typed step. SoEx reads and makes the envelopes.

```csharp

public sealed class OnboardManager : IOnboardManager, IErasureEvent
{
    public Task<StepOutcome> Run(OnboardStep step)
    {
        // Each arm does this step's work in-process (calling collaborators if it has any)
        // and returns a business result. No flow, no envelope.
        return Task.FromResult(new StepOutcome(step.GetType().Name, Effect: 1));
    }

    // … IErasureEvent (step 4) …
}
```

A step component is a usual SoEx component. It has zero or more dependencies. Inject collaborators,
such as accessors and engines, through the constructor. This is the same as for all SoEx components.
Call the collaborators in-process inside a step.

## 3. Attach the subject

The subject is the person whose PII (personally identifiable information) a step uses. SoEx indexes
each subject. SoEx sends the erasure requests for a subject to the correct instances.

1. Make a `SubjectContext` for the subject.

   ```csharp
   SubjectContext.Managed("invitee@example.com");    // SoEx indexes + erases this subject
   SubjectContext.External("invitee@example.com");   // subject handling stays with your own system
   ```

2. Make the ambient bytes one time from the `SubjectContext` with `WorkflowEnvelope.AmbientFor`.
3. Give the ambient bytes to `SealStep` when you seal the first step.

   The sealed step carries the ambient bytes. In the portable flow, the driver carries them to each
   next step. In a native flow, give them to each step on its `StepContext`.

```csharp
byte[] ambient = WorkflowEnvelope.AmbientFor(step.Serializer,
    SubjectContext.Managed("invitee@example.com"))!;

byte[] seed = step.SealStep(instanceId, new OnboardStep.Lookup("invitee@example.com"), ambient);
```

The subjects of an instance accumulate. The ambient bytes name the subject at the start of the flow.

4. In the portable flow, if a step learns about a new person, declare that person on the action that
   the step returns.

   SoEx indexes the new subject and carries it to the subsequent steps.

```csharp
return new WorkflowAction.RaiseIntoNext(nextStep).Enrolling(billingContact);
```

See [`WorkflowAction`](../reference/workflow-action.md#enrolling-a-subject-the-step-learned).

## 4. Implement the erasure events

1. Implement `IErasureEvent` on each component that a workflow binding hosts.

   This declaration is mandatory. The wiring calls `WorkflowRegistration.RequireErasureEvent(...)`. If
   the declaration is missing, this call throws an exception at wiring time. Wiring time is when the
   composition root runs and composes the host. The compiler does not find a missing declaration.

2. Give `GovernedTermination` the `IErasureEvent` client from the host.

   The client sends each hook into the host of your component as a request. A hook can then call your
   other components through their proxies. The [wiring sequence](../reference/governed-core.md#the-wiring-sequence)
   shows the client.

```csharp
public sealed class OnboardManager : IOnboardManager, IErasureEvent
{
    // … Run(OnboardStep) …

    // Pre-shred extract: fires while the payload is still readable, on every termination path.
    // Write must-retain data outward to your own store, never into the result (it's journaled in
    // clear) and never PII. Must be idempotent on context.IdempotencyKey.
    public Task OnRetaining(RetainingContext context)
        => Proxy.ForComponent<IRetainedRecordAccess>(this).RetainAsync(context.IdempotencyKey.ToString(), mustRetainRecord);

    // Post-termination, post-shred, PII-free bookkeeping (audit, release locks).
    public Task OnTerminated(TerminatedContext context) => Task.CompletedTask;

    // Quarantine (non-final) after a failed extraction or a parked step: the key is kept, retry
    // stopped, the instance recorded held (HeldInstance.Kind says which).
    public Task OnRetentionHeld(RetentionHeldContext context) => Task.CompletedTask;
}
```

The [erasure events reference](../reference/erasure-events.md) gives the exact context types.
[Crypto-shred and erasure](../explanation/crypto-shred-and-erasure.md) gives the reason that retained
data must go to your store.

## Keep PII out of clear-text values

> [!WARNING]
> Keep PII out of names and out of the workflow result. SoEx writes these values to the journal in
> clear text.

These are the two types of clear-text values:

- **Names.** These are the instance id and the event names. In a native flow, the timer names that
  your orchestrator sets are names too. Make instance ids with
  [`DeterministicInstanceId`](trigger-flows-from-outside.md). Name events and timers by a kind that
  contains no PII.
- **The workflow result.** SoEx returns the result and writes it to the journal in clear text. Return
  a handle or a kind as the result. Keep subjects out of the result. In `OnRetaining`, write the data
  that you must keep to your store.

SoEx scans the instance id and the result for known subject ids. In the portable flow, SoEx also scans
the event names of each wait. A portable timer has no name. SoEx does not scan the event and timer names
that a native orchestrator sets. This scan finds known subject ids only. You can
[make the scan stricter](customize-pii-detection.md). Design your names and results to contain no PII.

## Next

- Portable flow: [Run the portable flow](run-the-portable-flow.md).
- Native flow: [Author a native flow](author-a-native-flow.md).
- Wiring details: [The governed core reference](../reference/governed-core.md).
