> [!IMPORTANT]
> This file was LLM generated and is pending editing by the project maintainer.

# Reference: governance services

The governance services support the governance of each step and of each termination. They behave the same
on each runtime. [`GovernedStep`/`GovernedTermination`](governed-core.md) connects them to each runtime.
Namespaces: `SoEx.Workflow`, `SoEx.Workflow.Runtime.InMemory`. For the durable implementations, see
[Make crypto-shred durable](../how-to/make-crypto-shred-durable.md).

## `IInstanceKeyStore`

`IInstanceKeyStore` mints a per-instance key on first use. It encrypts and decrypts payloads with that
key. At termination, it hard-deletes the key (crypto-shred).

| Member | Description |
|---|---|
| `Mint(string instanceId)` | Mints the per-instance key (idempotent). |
| `Has(string instanceId)` | Returns `true` while the key is live. Returns `false` after the crypto-shred. |
| `Destroy(string instanceId)` | Hard-deletes the key (crypto-shred). |
| `Encrypt(string instanceId, byte[] plaintext)` / `Decrypt(string instanceId, byte[] ciphertext)` | Encrypt and decrypt payloads with the key. `SealStep` and `UnsealStep` use them. `Decrypt` throws when the key is destroyed or was never minted. |

`IEnumerableInstanceKeyStore` adds `LiveInstances()`. It returns the live keys with their mint times. The
[abandoned-instance sweep](erasure-api.md#erasurecoordinator) (`ErasureCoordinator.SweepAsync`) and the
deadline review require it.

| Implementation | Package | Notes |
|---|---|---|
| `InMemoryInstanceKeyStore` | `SoEx.Workflow.Runtime.InMemory` | AES-256-GCM. Keeps keys in the memory of one process. Implements `IEnumerableInstanceKeyStore`. For tests and demos. |
| `OpenBaoInstanceKeyStore` | `SoEx.Workflow.Keys.OpenBao` | OpenBao Transit. The key material stays on the server. Enumerable. |
| `RavenDbInstanceKeyStore` | `SoEx.Workflow.Keys.RavenDB` | A data key, wrapped with a master key, in compare-exchange. The crypto-shred applies to the full cluster. Enumerable. Caches no key. |

## `ISubjectIndex`

`ISubjectIndex` maps PII subject ids to instance ids for workflow-managed subjects. It is additive. An
instance can have many subjects. Erasure uses the index to find each instance that holds a subject. The
termination prunes it.

| Member | Description |
|---|---|
| `AddEdge(string subject, string instanceId)` | Records that an instance holds a subject. |
| `SubjectsFor(string instanceId)` | Returns the subjects of an instance in the index. |
| `RemoveInstance(string instanceId)` | Removes each subject→instance edge of an instance. The termination runs this index prune after the crypto-shred (idempotent). |
| `InstancesFor(string subject)` | Returns the instances that hold a subject. `ErasureCoordinator` uses it. The flow-scoped `InstancesForAsync` of the utility also uses it. |

| Implementation | Package |
|---|---|
| `InMemorySubjectIndex` | `SoEx.Workflow.Runtime.InMemory` |
| `RavenDbSubjectIndex` | `SoEx.Workflow.SubjectIndex.RavenDB` |
| `EfCoreSubjectIndex` | `SoEx.Workflow.SubjectIndex.EfCore` (provider-agnostic) |

### How the durable index stores a subject

The durable implementations store two values for each edge:

- A one-way `ISubjectProtector` token. This is the lookup key. It comes from a deployment secret. It is
  PII-free, like a `DeterministicInstanceId`.
- The plaintext subject, sealed with the per-instance key of that edge.

At rest, the index holds each subject only in these two forms. The index entry thus shares the crypto-shred
of the instance. When the termination destroys the key of the instance, the indexed subject becomes
unrecoverable. This protection holds while the row still exists. These implementations take an
`ISubjectProtector` and the `IInstanceKeyStore` of the instances. `InMemorySubjectIndex` keeps the index in
the RAM of one process. It needs neither of the two.

### Properties of the token

The token is a keyed HMAC. It is thus one-way. It is also a deterministic pseudonym, with two more
properties:

- **The token is confirmable.** An attacker with the deployment secret can calculate the token for a
  guessed subject. The attacker can then confirm that the subject is in the index. The token prevents only
  the recovery of an unknown subject.
- **The token is linkable.** One subject always gives the same token. A person who can see the table can
  thus see that two instances hold the same person. This needs no plaintext.

Keep the `ISubjectProtector` secret in a secret manager, apart from the master key of the key store. When
you analyze what the index at rest shows, treat equal tokens as a link to one subject.

### Stores for the index and the maintenance logs

You always wire the durable index and the erasure-maintenance logs together. Each store type thus has a
bundle: `ErasureStores` (EF Core) and `RavenErasureStores` (RavenDB). A bundle puts the index and the
maintenance registries in one store. The interfaces stay separate. See
[Back the index and maintenance from one store](../how-to/make-crypto-shred-durable.md#optional-back-the-index-and-maintenance-from-one-store).

## `IInstanceLeaseRegistry` (optional)

`IInstanceLeaseRegistry` holds one `InstanceLease` for each leased instance. `GovernedStep` renews the
lease after each completed step. `GovernedTermination` removes it. The
[abandoned-instance sweep](erasure-api.md#erasurecoordinator) reads the registry to find the instances with
an ended lease. See [Give each instance a lease](../how-to/run-erasure-maintenance.md#give-each-instance-a-lease).

```csharp
public readonly record struct InstanceLease(string InstanceId, DateTimeOffset RenewedAt, DateTimeOffset ExpiresAt);
```

| Member | Description |
|---|---|
| `Renew(InstanceLease lease)` | Records the lease, or replaces the lease of that instance. The last write wins. |
| `Forget(string instanceId)` | Removes the lease of an instance (idempotent). |
| `Leases()` | Returns all the leases. |
| `ForgetIfUnchanged(InstanceLease expected)` | Removes the lease only if it is still equal to `expected`. The sweep uses it to remove the lease of an instance that has gone. The shipped registries compare and remove in one atomic operation. The default interface member reads and then removes; override it in a custom durable registry. |

The step workers write the leases. The sweep reads them. If these run in different processes, use one
durable implementation for all of them.

| Implementation | Package |
|---|---|
| `InMemoryInstanceLeaseRegistry` | `SoEx.Workflow.Runtime.InMemory` |
| `RavenDbInstanceLeaseRegistry` | `SoEx.Workflow.Maintenance.RavenDB` (compare-exchange). Also the `Leases` face of `RavenErasureStores`. |
| `EfCoreInstanceLeaseRegistry` | `SoEx.Workflow.Maintenance.EfCore` (a `Leases` table). Also the `Leases` face of `ErasureStores`. |

A lease row holds the instance id and two times. It holds no subject.

## `IIdempotencyStore` (optional)

`IIdempotencyStore` applies the effect of a step one time for each `(InstanceId, DtoType, Sequence)`
triple (`IdempotencyKey`). Its one member is `ApplyOnceAsync(IdempotencyKey key, Func<Task<byte[]>> effect)`. An at-least-once redelivery thus causes one effect. The Elsa gateway also sends
an idempotent re-raise through the wired store. See the
[gateway-semantics matrix](runtime-matrix.md#gateway-semantics).

The two stores behave differently:

- `InMemoryIdempotencyStore` runs the effect one time for each triple in one process. It does not
  record a failed effect. Thus a redelivery runs a failed effect again.
- `RavenDbIdempotencyStore` gives effectively-once delivery. In normal operation, the effect of a step
  runs one time for each triple. A crash can occur after the effect of the consumer commits and before
  the store records the effect as `done`. The store then keeps a `pending` claim. After `StealAfter`
  (default 2 minutes), another run takes the claim and runs the effect again. After a crash, delivery
  is thus at-least-once.

These rules apply:

- Make your effect idempotent.
- Set `StealAfter` on `RavenDbIdempotencyStore` to a value that is longer than your slowest step.
- If the deduplication must continue after a restart, wire the durable store. A restart clears the
  in-memory store.

| Implementation | Package |
|---|---|
| `InMemoryIdempotencyStore` | `SoEx.Workflow.Runtime.InMemory` |
| `RavenDbIdempotencyStore` | `SoEx.Workflow.Idempotency.RavenDB`. Uses compare-exchange. Effectively-once. At-least-once after a crash in the [effect-commit … done-write] window. |

## `IdempotencyKey`

`IdempotencyKey` is the `(InstanceId, DtoType, Sequence)` triple. The framework uses it to apply the effect
of a step one time. It is also the key for the idempotent outward write in `OnRetaining`.

## Related pages

- [Governance design](../explanation/governance-design.md): the reasons for the key store, the subject
  index, and the idempotency store, and how they work together.
