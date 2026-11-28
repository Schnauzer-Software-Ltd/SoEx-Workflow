> [!IMPORTANT]
> This file was LLM generated and is pending editing by the project maintainer.

# The triggering seam

The triggering seam lets an outside caller start and steer a flow. A workflow is usually driven by code
other than the code that started it. Two examples:

- A webhook from an identity provider says "this account was verified".
- A payment processor says "this card was updated".

Such a caller holds business identity only, for example an org and an email, or a subscriber id. It
holds no instance handle, no flow knowledge, and no key material. This page describes the design of the
seam and its guarantees. For the procedure, see
[Trigger flows from outside](../how-to/trigger-flows-from-outside.md).

## Axioms

1. The business identity of the subject is the key. All callers share it.
2. `DeterministicInstanceId` derives an instance id from that identity with a pure function.
3. `WorkflowSealer` is the seal side of a flow. It mints a seed.
4. `IWorkflowGateway` gives start and raise one shape on each adapter.
5. A portable wait seals the next step of each branch in advance.
6. Authorization and cryptographic integrity are two separate concerns.

The sections below state the consequences of each axiom.

## Business identity as the key

The seam uses the business identity of the subject. All callers share this identity. The start gives an
instance id to one caller only. A webhook that fires months later never saw the start. A payment
callback runs in a different system. Each of these callers has the business identity.

## Deterministic ids

`DeterministicInstanceId.For(prefix, parts...)` hashes a business identity into an instance id. It is a
pure function. Thus the code that starts the flow and the webhook that continues it derive the same id
from the same identity. The identity is the only state. The seam needs no lookup table, shared store, or
handoff.

The id is a hash of the identity, so it contains no PII. The journal keeps instance ids in clear text.
An id that contained the email would leak the subject.

### Confirmable vs unguessable

The unkeyed `For` is an unsalted hash truncated to 128 bits. It is deterministic and public, and thus
confirmable. A person who holds a candidate identity can derive the id again and check it. This property
lets the start side and the continue side agree with no coordination. It also makes the id alone public.

`DeterministicInstanceId.Keyed` derives the id under a shared secret (HMAC-SHA256). Use it when a person
who knows the identity must not be able to guess the id. The id stays deterministic for callers that
hold the secret. Without the secret, nobody can derive or confirm the id. Thus each start caller and
each continue caller must have the secret.

If you cannot distribute the secret, use the confirmable `For`. Then rely on the authorization and the
cryptographic protections below.

## Seal without the endpoint

The start of a flow needs a sealed seed. The component that reacts to a trigger is often the component
that the governed step dispatches into. That component cannot also hold the dispatch endpoint.
`WorkflowSealer` breaks this circular dependency. It is the seal side alone: the key store, the
serializer, and the operation name. Trigger code uses it to mint a seed. The machinery that runs the
seed stays outside the trigger code.

## One interface, different semantics per runtime

`IWorkflowGateway` gives start and raise one shape on each adapter. On the happy path, all adapters
behave the same. A conformance test enforces this. Some edge behaviors are different for each runtime:

- A duplicate start throws `WorkflowInstanceAlreadyExistsException` on most runtimes. On Zeebe, a plain
  `StartAsync` starts a second run, and `StartByMessageAsync` drops the duplicate.
- A raise that arrives before its wait is buffered on most runtimes. Elsa rejects it. Zeebe buffers it for
  the raise TTL and then drops it with no error.
- The removal of duplicate raises is different. Most runtimes use the `raiseId`. Elsa uses the `raiseId`
  only with an `IIdempotencyStore`. Restate delivers only the first raise of each event name in a
  generation.

The [gateway-semantics matrix](../reference/runtime-matrix.md#gateway-semantics) gives the behavior of
each runtime. The matrix lists all known differences. Design your caller for the runtime that you
target, or use the happy path only.

## Bare events

A bare raise says "this happened". It carries no payload. A portable wait decides in advance what the
flow does next:

1. A branch of a `WaitForEvent` can carry an `OnEvent` continuation. `OnEvent` is the branch-level
   equivalent of `OnTimeout`.
2. The framework seals the continuation at wait time and journals it.
3. The bare raise resumes the wait into the step that the branch sealed in advance.

Thus a webhook can raise an event at a flow with no flow knowledge and no key material.

### Event data

A raise that carries data keeps the continuation of the branch. The continuation runs. The data goes to
the step operation as a second argument. The two parties have these responsibilities:

- The flow decides what happens next. Only the flow knows its state.
- The raiser supplies what it knows. Only the raiser knows that.

If a payload became the next step, the outside world would have to construct the internal state of the
flow. That is possible for a simple saga. It is impossible when the state is, for example, a statechart
snapshot.

A branch with no continuation accepts a payload as the next step. Use this branch for the cases where
the raiser decides what happens next.

### Several events in one wait

A wait can name several events. Each event has a separate continuation. All of them race the timer. The
callers of the seam are usually different systems. For example, an identity provider confirms a
verification, and an operator presses resend. Both raise at the same parked instance. Give each caller a
separate event name. Then one caller cannot consume the raise of the other caller.

## Two lines of defense

The seam keeps two concerns separate: authorization and cryptographic integrity.

### Authorization

Authorization is policy. You own the policy. The gateway itself makes no access decision. It gives
you one place to enforce your policy. If you
supply an `IGatewayAuthorizer`, each start and each raise on each adapter calls it first. The authorizer
runs where the gateway runs. Also put a control on the ingress at your edge. Together, these two controls
give defense in depth.

### Cryptographic integrity

The framework guarantees cryptographic integrity. A raise can carry one of two payloads:

- At a branch that declares an `OnEvent`, the payload is event data.
- At a branch that declares no `OnEvent`, the payload is the next step.

The framework seals each payload with the per-instance key. The instance id is bound in as associated
data (AAD). The AAD binding makes the ciphertext inseparable from its instance. If a payload is forged
for one instance, or replayed against another, decryption fails.

A bare event carries no payload, so it carries no such proof. Thus put authorization in front of each
bare event.

## See also

- [Authorize the gateway seam](../how-to/authorize-the-gateway-seam.md) gives the wiring procedure.
- [Triggering reference](../reference/triggering.md) describes the types.
