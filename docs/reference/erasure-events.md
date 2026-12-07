> [!IMPORTANT]
> This file was LLM generated and is pending editing by the project maintainer.

# Reference: erasure events

`IErasureEvent` is the interface for the termination hooks of a step component. Implement it on each
step component on a workflow binding. Only the opt-in wiring-time check below enforces this rule. The
namespace is `SoEx.Workflow`.

```csharp
public interface IErasureEvent
{
    Task OnRetaining(RetainingContext context);
    Task OnTerminated(TerminatedContext context);
    Task OnRetentionHeld(RetentionHeldContext context);
}
```

## The wiring-time check

`WorkflowRegistration.RequireErasureEvent(...)` enforces this rule at wiring time, when the composition
root runs. It is an opt-in check. If the component does not implement `IErasureEvent`, the check throws.

`GovernedTermination` accepts null contracts. Thus the compiler accepts a component with no
`IErasureEvent` implementation. With null contracts, the three hooks do nothing. The termination still
destroys the key and prunes the subject index. But no hook writes the data that you must retain, and no
error occurs. To get the guarantee, call `RequireErasureEvent(...)` at composition.

## Hooks

| Hook | When it fires | What you do |
|---|---|---|
| `OnRetaining(RetainingContext)` | Before the shred, while the payload is readable. It fires on each termination path: natural completion and erasure. | Extract the data that you must keep. Write it to your store. Make the hook idempotent on `context.IdempotencyKey`. Never write PII into the result. |
| `OnTerminated(TerminatedContext)` | After the termination and after the shred. The tombstone, the clear of the held log, and the prune of the subject index are complete before the hook runs. | Do bookkeeping that contains no PII, for example audit or lock release. |
| `OnRetentionHeld(RetentionHeldContext)` | The extraction failed after the retry boundary, or a step failed and the framework parked the instance. This state is not final. | The framework keeps the key. The termination stops its own retries of `OnRetaining`. If a held registry is wired, the framework records the instance in it before it calls the hook. A failed extraction is a retention hold: the re-drive pass tries it again on each `HeldReDriveInterval` (5 minutes by default). A parked instance stays held until an intentional termination; the re-drive pass skips it. Record or alert as necessary. |

### When a hook fails

`OnTerminated` and `OnRetentionHeld` run after the framework has recorded the outcome that they announce.
If one of these hooks throws, the outcome stays:

- The framework does not throw the exception again. The step, the termination, or the maintenance pass
  continues as if the hook had succeeded.
- The framework counts the failure on the `soex.workflow.erasure.failures` metric with the tag
  `stage=OnTerminated` or `stage=OnRetentionHeld`.
- The framework gives the failure to the `onFailure` callback of `GovernedTermination` or
  `TerminationCoordinator`, as an `ErasureFailure(InstanceId, Stage, Error)`. `Error` is the exception
  from your hook. It can contain personal data, so log it as you log your own errors.
- The framework does not call the hook again. Each of these two hooks runs at most once for an outcome. If
  the bookkeeping must happen, make the hook write it to a durable store, and retry from that store.

A failure in `OnRetaining` is different. The framework retries `OnRetaining`, and then holds the
instance with its key. That is the retention hold above.

The framework calls each hook through the `IErasureEvent` client that you give to `GovernedTermination`.
Each call is a SoEx request in the host of your component. Thus a hook can call the components of your
component through their proxies. The [wiring sequence](governed-core.md#the-wiring-sequence) shows the
client.

## Lifecycle order

```
OnRetaining (succeeds) ──▶ tombstone (erasure only) ──▶ destroy key (crypto-shred) ──▶ prune subject index
                       ──▶ clear held entry ──▶ OnTerminated
OnRetaining (fails)    ──▶ key retained ──▶ record held ──▶ OnRetentionHeld   (quarantine; re-drive later)
step fails (park)      ──▶ key retained ──▶ record held ──▶ OnRetentionHeld   (parked; terminate to end)
```

The framework mints the per-instance key on first use. It hard-deletes the key at termination. After the
framework destroys the key, all data sealed with that key is unrecoverable.

## Context types

- `RetainingContext(InstanceId, IdempotencyKey, Trigger)`. `IdempotencyKey` is the
  `(InstanceId, DtoType, Sequence)` triple. Use it to make the write to your store idempotent. `Trigger`
  is `NaturalCompletion` or `ErasureRequest`.
- `TerminatedContext(InstanceId, Trigger)` is the context for bookkeeping after the shred. `Trigger` is
  `NaturalCompletion` or `ErasureRequest` (also for the sweep and a force-terminate). A sender older than
  `Trigger` omits it, and it then reads as `NaturalCompletion`.
- `RetentionHeldContext(InstanceId, Attempts, LastError)` is the context for quarantine of a held
  instance. `Attempts` is the number of tries. `LastError` is the scrubbed failure message. The scrub removes the subject. The held log records the same string. You can
  log it or alert on it safely.

## See also

- [How to write a step component](../how-to/write-a-step-component.md) shows how to implement these hooks.
- [Crypto-shred and erasure](../explanation/crypto-shred-and-erasure.md) gives the reason to write
  retained data to your store.
- [Erasure API](erasure-api.md) shows how to send erasure requests and run the maintenance passes.
