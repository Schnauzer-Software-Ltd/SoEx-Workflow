> [!IMPORTANT]
> This file was LLM generated and is pending editing by the project maintainer.

# Governance design

Governance is the set of controls that the framework applies to each governed step and each governed
termination. Three runtime-agnostic services supply these controls:

- the per-instance key store
- the subject index
- the idempotency store, which is optional

This page describes the role of each service and how the services work together. For their API, see
[Governance services](../reference/governance-services.md).

## Three services, one seam

The framework applies all governance at one seam: `GovernedStep` for each step, and
`GovernedTermination` at the end. Each runtime wires this seam in the same way. Governance is
trustworthy only if each consumer goes through it. The seam does the encryption for all consumer code.

Each service answers one question:

| Service | Question it answers |
|---|---|
| `IInstanceKeyStore` | *How does the data of this instance become unreadable on demand?* |
| `ISubjectIndex` | *Which instances touch this person?* |
| `IIdempotencyStore` | *Did the effect of this step already occur?* |

## The per-instance key

The scope of each key is one instance. When the framework destroys the key of an instance, it forgets
that instance only. Crypto-shred is thus precise.

A key for each subject, for each tenant, or for the whole system covers more than one instance. Such a
key forces a choice between two bad results:

- A destroy of the shared key forgets too much.
- The framework tracks which bytes belong to which person. That tracking defeats the purpose of the key.

The key store mints the key lazily on first use. It hard-deletes the key at termination.
`InMemoryInstanceKeyStore` uses AES-256-GCM. The interface is small by design. It has five operations:
mint, seal, unseal, destroy, and a check that the key is still live.

Any store that can hold and destroy a secret can back the interface: a database, a KMS, an HSM, or the
Transit engine of OpenBao. The key store must be durable and shared. See
[crypto-shred and erasure](crypto-shred-and-erasure.md#what-makes-the-shred-hold-a-durable-shared-key-store).
All other properties of the key store are deployment choices.

## The subject index

A right-to-erasure request names a person. Crypto-shred forgets an instance. The subject index connects
the person to the instances.

When a governed step runs with a `SubjectContext.Managed(...)`, the framework records an edge from that
subject to the instance. When a request arrives, `ErasureCoordinator` lists each instance that the
subject touched. The list includes instances that the requester does not know about.

The index is additive and multi-subject. One instance can touch several people. One person can be in
many instances. The framework prunes the index at termination. The size of the index thus stays
bounded.

A step adds to the index when it declares the people that it learned about. It declares them on the
action that it returns. The framework indexes these subjects immediately. Thus, if an erasure request
arrives while the instance is parked, the request still reaches the instance. The framework also carries these
subjects onto the sealed continuation. From that point, the name guards cover them.

In production, the index must be durable and shared, as the key store must be. If the index is not
durable and shared, erasure routing cannot see instances that ran in another process.

You can mark a subject `External` in the place of `Managed`. The framework indexes and erases only
`Managed` subjects. Use `External` when another system owns the lifecycle of the subject.

## Idempotency

Durable runtimes redeliver. An activity can run, crash before the runtime records its result, and run
again. Exactly-once execution needs deduplication. The optional idempotency store collapses
at-least-once redelivery to one effect. Its key is the `(InstanceId, DtoType, Sequence)` triple. The
same step at the same sequence applies its effect one time, for any number of deliveries.

The idempotency store is optional for two reasons:

- Some steps have no side effects.
- The correct backing store depends on your durability needs. An in-memory store serves one process. A
  compare-exchange store gives exactly-once across a fleet.

The termination uses a key of the same shape. The framework gives it to `OnRetaining` as
`RetainingContext.IdempotencyKey`. Your outward write in `OnRetaining` uses this key to stay idempotent.
Retention thus also survives redelivery. The framework gives this key whether or not you wire the
idempotency store.

## How they compose

One governed step uses all three services:

- It mints or uses the key to seal the data that it journals.
- It indexes the subject, so that erasure can find the subject later.
- If the idempotency store is wired, it checks the triple. A redelivery then has no effect.

The termination completes the lifecycle. It shreds with the key store and prunes with the subject index.

The services are independent of each other. They meet only at the seam. You can replace each service
separately, in any combination. An example is an in-memory index with a RavenDB key store.

## See also

- [Crypto-shred and erasure](crypto-shred-and-erasure.md) describes what the key store enables.
- [Make crypto-shred durable](../how-to/make-crypto-shred-durable.md) gives the production
  implementations.
