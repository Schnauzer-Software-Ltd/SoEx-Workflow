> [!IMPORTANT]
> This file was LLM generated and is pending editing by the project maintainer.

# Reference: `WorkflowAction`

`WorkflowAction` is the return value of a step operation in the portable flow. The driver maps the action
to the durable primitives of the runtime. You give typed DTOs to the action. The framework puts the step
and result payloads in an envelope and makes the bytes. Namespace: `SoEx.Workflow`.

## Actions

| Action | Meaning |
|---|---|
| `Complete(object? Result)` | The instance is complete. `Result` is your typed result. The journal keeps it in clear text. Keep PII out of it. |
| `RaiseIntoNext(object NextStep)` | Sends the typed `NextStep` DTO to the next step. Use it to move saga state forward. |
| `WaitForEvent(IReadOnlyList<EventBranch> Branches, TimeSpan? Timeout = null, object? OnTimeout = null)` | Parks the instance until a raise of the event of one branch. If you give a `Timeout`, a durable timer races the branches. If the timer wins, the instance resumes into the `OnTimeout` step. If a branch wins, the branch sets the next step. The table in [Resume after a wait](#resume-after-a-wait) shows how. The framework seals each continuation at wait time. The journal keeps it. |
| `EventBranch(string EventName, object? OnEvent = null)` | One event that can resume a wait. It holds the event name and the step that a raise of that name resumes into. |
| `Delay(TimeSpan Duration)` | Parks the instance on a durable timer. |
| `Loop(object CarryState)` | Does a continue-as-new. Carries the typed `CarryState` to the new run. |

Each action also has `Subjects`. `Subjects` holds the persons that this step found during its run. See
[Enrolling a subject the step learned](#enrolling-a-subject-the-step-learned).

## Resume after a wait

At the resume of a `WaitForEvent`, the branch of the raised event sets the next step. If that branch
declares an `OnEvent` step, that step runs. This rule applies to a bare raise and to a raise with data. Your
step operation receives the data as its second argument. If the branch declares no `OnEvent` step, the
raiser gives the next step.

| Branch declared `OnEvent` | Raise carried | What runs |
|---|---|---|
| yes | data | the `OnEvent` step of the branch, with the data |
| yes | nothing | the `OnEvent` step of the branch |
| no | data | the raised payload, as the next step |
| no | nothing | nothing. The resume throws `InvalidOperationException`, because the branch has no step to resume into. |

See [Receiving data with an event](#receiving-data-with-an-event).

## Wait for more than one event

A wait can have many branches, one for each event. Each branch states the next step for a raise of its
event name. Examples:

- An onboarding flow waits for the invitee to accept. It also has a resend button.
- An approval waits for a decision. A user can also cancel or escalate it.

```csharp
return new WorkflowAction.WaitForEvent(
    [
        new EventBranch("invite-accepted", new OnboardStep.Assign(reservationId, email)),
        new EventBranch("resend",          new OnboardStep.Invite(email, reservationId)),
    ],
    TimeSpan.FromHours(72),
    OnTimeout: new OnboardStep.Release(reservationId));   // compensation
```

All branches race each other and the timer. Give each meaning a separate event name. If one event name has
two meanings, the flow must identify the meaning by the presence of a payload. That method fails if both
senders can raise the event bare.

If two or more events are deliverable when the wait arms, the order of the branches sets the winner. The
first declared branch wins on each runtime. Your flow thus sets the winner. The delivery order of the
runtime has no effect.

The branches of one wait must have different event names. On each runtime, the event name is the delivery
key. At resume, the runtime identifies a branch by its name only. The constructor rejects duplicate names.

## Receiving data with an event

A raiser can have data that the flow did not have when it parked. Examples:

- A different person accepts an invite.
- A payment clears for an amount that is different from the quoted amount.

The flow sets the next step. It sealed that step at wait time. The raiser gives only its data.

To receive the data, declare a second parameter on your step operation:

```csharp
public interface IOnboardManager
{
    Task<WorkflowAction> Run(OnboardStep step, InviteAccepted? accepted = null);
}
```

The parameter has a value only on a step that a raise with data resumed into. It keeps the value for that
one dispatch only. Later steps do not receive the data. On the raise side, seal the data with
`SealEventData`. `SealEventData` seals data. `Seal` (or `SealStep` on the governed step) seals a step.
`WorkflowSealer.SealEventData` needs the contract type. Without it, the method throws
`InvalidOperationException`.

```csharp
var sealer = new WorkflowSealer(keys, serializer, nameof(IOnboardManager.Run),
    contract: typeof(IOnboardManager));
await gateway.RaiseEventAsync(instanceId, "invite-accepted",
    sealer.SealEventData(instanceId, new InviteAccepted(whoAccepted)));
```

These rules apply:

- **Use the correct seal.** The framework refuses a sealed step where the flow expects data. That error
  message names both types and tells you to use `SealEventData`. The framework also refuses sealed data
  where the flow expects a step, with `ArgumentException`.
- **Declare the parameter before you raise data at an operation.** If the operation has no second
  parameter, `SealEventData` throws `InvalidOperationException`. Nothing goes to the runtime. But the
  raiser can run a build where the operation has the parameter while the instance runs a build where it
  does not. Then the sealed data reaches an operation without the parameter, and the step fails. The continuation does not run. The
  instance parks, and the framework keeps its key. The framework cannot resume the instance. This is the
  one case where data on an existing raise changes the behavior of an in-flight flow.

Event data carries no ambient context. The subject context of the flow travels from the seed on the
continuation. Event data enrolls no subject. To enroll a subject that the raise tells you about, use
`Subjects`.

## Notes

- `OnEvent` is the branch-level equivalent of `OnTimeout`. With `OnEvent`, a bare event resumes a wait into
  a step that the flow selected before. A bare event has no payload and no key material. See
  [Trigger flows from outside](../how-to/trigger-flows-from-outside.md#raise-an-event-with-no-payload).
- `Loop` carries the logical instance id and the per-instance key to the new run. The framework seals the
  carried state the same as all other journaled payloads.
- A branch without `OnEvent` accepts a payload as the next step. It rejects a bare raise at that name,
  because the flow declared no meaning for it.
- The `OnTimeout` path has no event data, because no raise occurred.
- `WaitForEvent` has one constructor only. The action goes through the message serializer of your host as
  a polymorphic response. The serializer needs one unambiguous constructor to rebuild the value. A
  convenience overload with one name is thus not possible.

## Enrolling a subject the step learned

A flow starts with the subject that its caller knew. A step can find a different subject. Examples:

- A lookup returns the billing contact of the account.
- A claim names a dependant.

The step has this knowledge. The step thus declares the subject on the action that it returns:

```csharp
return new WorkflowAction.RaiseIntoNext(new PolicyStep.Notify(policyId))
    .Enrolling(billingContact);
```

The framework adds those subjects to the subject context of the step. It does this before it flattens the
action for the journal. The enrollment has two results:

- An erasure request for that person finds this instance. This is also true while the instance is parked
  on a wait for many days.
- From this step on, the guard removes the subject from each name that the runtime journals in clear text.
  The guard does the same for the start subject of the flow.

The subject travels on the sealed continuation. Crypto-shred destroys that continuation. The journal never
holds the subject. A runtime records the flattened action. That action holds only the kind, the event
names, and sealed bytes.

Declare the subject on an action that continues the flow: `RaiseIntoNext`, `WaitForEvent`, `Loop`, or
`Complete`. A `Delay` seals no next step for the subject to travel on. The framework thus rejects an
enrollment on a `Delay` as a whole.

Two limits apply:

- The guard applies to names from this step forward. The framework checked earlier names of this instance
  against the subjects that it knew at that time. A new enrollment does not examine these names again.
- On an externally-managed flow (`SubjectContext.External`), your system does the indexing. This also
  applies to its start subject. The framework still carries the subject, so the name guards include it.

`InstancesForAsync` on the subsystem face of the utility reads the enrollment back. It is for a subject
that a flow found during its run. The instance id comes from the start subject of the flow. A derivation
from the later subject thus cannot find the instance.
