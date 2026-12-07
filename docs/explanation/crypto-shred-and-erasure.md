> [!IMPORTANT]
> This file was LLM generated and is pending editing by the project maintainer.

# Crypto-shred and erasure

SoEx.Workflow forgets a workflow instance with crypto-shred. Erasure finds the instances that hold a
person and forgets each of them. This page describes how crypto-shred and erasure work, what they
protect, their limits, and the threat model.

## The principle of crypto-shred

Crypto-shred forgets data when it destroys the key that encrypts the data. It rests on three rules:

1. Each workflow instance creates an encryption key, the per-instance key.
2. The instance seals all the data that it persists with this key.
3. To forget the instance, the framework destroys the key. The data stays where it is.

After the key is destroyed, the ciphertext in the journal, in the replicas, and in the data backups is
unreadable.

A durable workflow keeps its data in many places. The journal is event-sourced. The runtime replicates
it, takes snapshots of it, backs it up, and sometimes replays it. It is impractical to find and delete
each byte of the data, including the bytes in backups from before the request. Crypto-shred changes this
task to one operation: delete one key in one place. The remaining risk is in the key store and its
backups. See [the key store's own backups](#the-key-stores-own-backups).

The sections below give the conditions that keep this operation complete.

## The termination lifecycle

The termination is the end of a workflow instance. The framework forgets an instance at its
termination. An instance terminates when it completes, when it is cancelled, or when an erasure request
erases it. At the termination, `GovernedTermination` runs a fixed sequence:

```
OnRetaining ──▶ destroy the per-instance key (crypto-shred) ──▶ prune the subject index ──▶ OnTerminated
```

1. `OnRetaining` runs first. The data is still readable at this point. The law can require you to keep
   some data, for example a lawful-basis record or an audit marker. In `OnRetaining`, extract that data
   and write it to a separate store.
2. If `OnRetaining` succeeds, the framework destroys the per-instance key.
3. The framework prunes the subject from the subject index.
4. `OnTerminated` does the bookkeeping after the shred. It runs last, after the framework has recorded
   everything that the termination owes. A failure of the hook is reported, and the shred stays. The
   framework does not call the hook again.

The data that you retain must be PII-free. Do not write it back into the workflow state. The shred makes
that state unrecoverable. Do not write it into the result. The journal keeps the result in clear text.

If the extraction fails after its retry boundary, the framework holds the instance. This held state is
quarantine. The framework then does three things:

- It keeps the key.
- It stops the retries of the termination itself.
- It records the instance as a retention hold. The re-drive pass of the maintenance runner tries the
  extraction again on its own schedule (every 5 minutes by default). An operator can also re-drive it.

The unmet retention obligation thus stays recorded and visible. See
[Run erasure maintenance](../how-to/run-erasure-maintenance.md).

## The sequence is one synchronous call

The utility calls your entrypoint one time, synchronously, for the full sequence. The framework destroys
the key only after `OnRetaining` returns successfully. This order is the guarantee. The data stays
readable until your retention confirms that it captured the data that it needs. After that, the data is
unreadable.

The utility uses the outcome of the call to make its next decision:

- A clean return means that the retention succeeded. The shred is then safe, and the utility does it.
- An exception means that the retention failed. The utility keeps the key and holds the instance.

The call is direct. It stays direct also when the entrypoint is slow or is in a different process. A
queue between the utility and the entrypoint breaks the guarantee in three ways:

- **The shred can occur before the retention completes.** A queued message gets no reply. The utility
  cannot know when, or if, `OnRetaining` completed. If the utility destroys the key without a wait, the
  must-retain data is lost permanently. If the utility waits for a separate acknowledgement message,
  that message is a different call. It causes the next two problems.
- **A lost acknowledgement reports a false success.** The acknowledgement can fail to arrive, for
  example because of a dropped message or a crashed consumer. The key then stays live, but the request
  can look complete. The erasure does not occur, but the framework can report it as complete. In the
  synchronous call, the result of the call is the acknowledgement. The synchronous call thus has no
  such gap.
- **The queue adds an in-flight exposure.** The retention message goes through a broker while the key
  is live. The broker is a new hop where a person can see or keep the data, or a diagnostic that
  contains the data. Crypto-shred is a data-at-rest guarantee. Data in flight through a broker is
  outside it. See [the threat model](#threat-model).

Handle load and slow callers at the request boundary. The `External` face is designed for this. A
"forget subject S" request is idempotent and re-drivable. When you send it again, it re-drives each
instance that still needs a shred. The sweep finds each instance that the requests miss. You can queue,
batch, or retry incoming requests. The termination sequence must stay one confirmed call.

## Erasure requests and the subject index

A "forget subject S" request names a person. The subject index maps each PII subject to the instances
that use it. `ErasureCoordinator` receives the request. It uses the index to find each targeted
instance. For each instance, the coordinator makes one of two decisions:

- If the instance is bounded and will erase itself before the statutory deadline, the coordinator lets
  it finish.
- In all other cases, the coordinator force-terminates the instance now.

The coordinator drives the force-terminations to crypto-shred. It then reports the result at the
fidelity that it achieved.

The `ReceivedAt` value of the request starts a statutory clock. The coordinator uses this clock to flag
a request that is at risk of a breach of its legal deadline.

A flow can touch more persons than the person for whom it started. For example, a step that reads an
account can learn its billing contact. A claim can name a dependant. The step declares these subjects
on the action that it returns. See
[`WorkflowAction`](../reference/workflow-action.md#enrolling-a-subject-the-step-learned). The framework
adds them to the index at that moment, before the flow moves to its next step.

This timing is important. An instance can wait for days. Until the index entry exists, the only record
of that person is in a sealed continuation. An erasure request cannot look in a sealed continuation.

To find the instances that hold a subject, use `InstancesForAsync` on the subsystem face of the utility.
This call reads the mapping in the reverse direction.

## What is sealed vs guarded

The framework seals the data of an instance with the per-instance key. Crypto-shred protects this
sealed data. The runtime must read two types of value in clear text. The framework leaves these values
unsealed:

- Runtime-visible names: the instance id, the event names, and the raise id. The runtime routes on these
  names. They must thus stay in clear text.
- Step results and workflow results. The final result goes back to the caller in clear text. In a
  native flow, the runtime journals the result of each step in clear text when it passes the result to
  the next step. In the portable flow, the driver seals what it journals. Only the final result is in
  clear text there.

These values stay after the shred. The framework thus guards them. The guard rejects a value that
contains a subject id. It guards these values:

- the instance id
- the event name of each branch of a portable wait, and the event name of a raise through the workflow
  utility
- the raise id of a raise through the workflow utility, and the raise id at a gateway that has a
  `GatewaySealGuard`
- the final result of the portable flow
- a native step result

By default, the framework refuses a non-null native step result. A binding opts in with
`clearJournalResult: true`. The guard then scans the result. The framework also scans the exception
text that the journal or the held log keeps for a failed step. If that text contains a subject id, the
framework withholds it.

Three types of value are outside the guard:

- timers. A portable timer has a duration and no name.
- the event names that a native flow waits on through the runtime API
- an event name that you pass directly to `IWorkflowGateway.RaiseEventAsync`

Keep these values PII-free.

The guard checks forward only. It checks each name one time, when the name is written. It checks the
name against the subjects that are known at that time. From the step that enrolls a subject, the guard
covers that subject. The guard does not check again the names that the instance journaled earlier. Before the flow
knows of a person, its names cannot contain that person. For this reason, the framework adds an
enrollment to the context of the step *before* it flattens and guards the action of that step.

By default, the guard is a substring scan for the subject ids that SoEx governs. Its scope is narrow by
design. It stops an accidental leak of a subject that you told the framework about. It finds only the
subject ids that the framework knows.

Keep these values PII-free by design. This is your primary defense:

- Derive instance ids with `DeterministicInstanceId`. The id is a hash, never the email.
- Name events by a PII-free kind. A portable timer has no name. If a native flow gives a runtime timer a
  name or an id, keep that value PII-free also.
- In `OnRetaining`, write must-retain PII to a separate store. Do not write it into the result.

To make the guard find more, replace the `ISubjectMatcher`. The matcher is pluggable. You can supply a
regex, an NER model, or a denylist. See [Customize PII detection](../how-to/customize-pii-detection.md).

## What makes the shred hold: a durable, shared key store

The shred is complete only if the destroyed key was the only copy. Two requirements follow.

First, the persisted bytes must be ciphertext. In the portable flow, the driver seals all the data that
it journals. The portable flow thus meets this requirement automatically. In a native flow, this is your
one duty: persist only the sealed seed. Unseal the seed only inside a step.

Second, the key store must be durable. Each process that runs an instance must share it: the client, the
orchestrator, and the step workers of the instance. The bundled `InMemoryInstanceKeyStore` shreds within
one process only. Use it for tests and demos. In production, use a bundled durable store (OpenBao or
RavenDB) or a store that you write.

If the key store is not shared, a destroyed key can stay in the memory of a different process. The shred
then did not occur. See [Make crypto-shred durable](../how-to/make-crypto-shred-durable.md).

## Backstops for abandoned instances

The termination hook shreds an instance on its normal paths. An instance can become abandoned before its
hook runs. Two causes are possible:

- A hard worker death at the instant of the termination.
- An admin `terminate` or `purge` that skips the flow code.

Two backstops shred abandoned instances:

- A later erasure request for the subject re-drives each instance that is still in the index and not
  terminated. A filed request thus closes the gap when the data of the subject is erased.
- A sweep examines the live key set, independently of requests. It force-terminates each instance whose
  lease ended. Each completed step renews the lease. A native step can declare its lease. After a
  portable wait that has a timeout, or after a delay, the lease covers the wait. A long wait thus keeps a
  long lease. In other cases, the lease is a configured idle time. If an instance has no lease, the sweep terminates it when it is
  older than a threshold. The sweep thus shreds an abandoned instance also when its subject never files a
  request.

[Run erasure maintenance](../how-to/run-erasure-maintenance.md) describes both backstops.

## Threat model

Crypto-shred is a data-at-rest erasure guarantee. It protects against an adversary who reads the durable
journal, its replicas, or its data backups after the shred. That adversary sees only ciphertext for a
destroyed key.

The guarantee has these limits:

- While the key is live, the data is readable. A running workflow must read its data. Crypto-shred
  protects the data from the time of the shred onward.
- If the key store keeps a copy of a key after `Destroy`, the shred fails. For this reason, the key store
  must be durable and shared.
- PII that you journal in clear text stays readable. For this reason, the framework guards names and
  results. For the same reason, you write retained data to a separate store.
- Crypto-shred controls whether data at rest is readable. Access control and data in flight are outside
  its scope.

Transport security is a separate subject. Put TLS on each connection of an adapter that leaves the host.
TLS keeps tokens and credentials safe in flight. See
[Transport security](../reference/transport-security.md).

These limits are real obligations for you. [Secure a PII deployment](../how-to/secure-a-pii-deployment.md)
puts them in a pre-production checklist.

### Logs and telemetry

Crypto-shred covers the durable journal and its backups. Logs and traces are outside the crypto-shred
boundary. When a step throws an exception, the host framework reports the failure through its normal
diagnostic paths. The message of a consumer exception can contain the subject. Without protection, that
message carries the subject into telemetry. A later `Destroy` has no effect on telemetry.

You set a telemetry-confidentiality component on the pipeline. The framework sends each part that can
carry a subject through this component:

- The error log of a failed step.
- The error log of the endpoint pipeline.
- The values that the framework attaches to log scopes and trace tags.

The dispatcher marks its span as failed. It records no exception text and no other data on the span.
The durable journal stays in the shred boundary in all cases.

The default telemetry-confidentiality component redacts. It logs each value as `[redacted:<type>]`. For
example, it logs an exception message as `[redacted:String]`. A subject in an exception message thus stays out of
logs and traces. A development component passes the values through with no redaction.

> [!WARNING]
> Do not run the pass-through development component in production. With that component, a subject in an
> exception message goes into logs and traces in clear text.

The example hosts use the default. They set the base default pipeline as the system default. Each host
thus redacts on the error path with no custom code. See `Defaults` in
`examples/PiiMaker/Hosts/Common/MembershipSystem.cs`.

The exception *type* and the stack trace still go into telemetry. They contain only frame names and type
names. Keep subjects out of type names, log messages, log scopes, span attributes, and metric tags by
design.

### The key store's own backups

The key store holds the per-instance keys. Backups of the key store also hold these keys. `Destroy`
removes the key from the live store. A key-store snapshot or backup taken before the destroy still holds
the key.

- **RavenDB.** A long-lived master KEK wraps each per-instance key. A retained pre-destroy snapshot and
  the KEK together can reverse a shred.
- **OpenBao.** OpenBao keeps the key material on the server. The equivalent risk is an OpenBao storage
  snapshot, for example a Raft snapshot. If you restore a storage snapshot from before the destroy, the
  restore brings back the key and reverses the shred. The client holds no KEK.

Per-instance keys seal the data backups. The data backups are thus unreadable after a shred. Key-store
backups contain the keys. A shred thus leaves them usable.

The bundled mitigations are operational:

- Limit the retention of key-store snapshots and backups. Keep each snapshot for no longer than the
  erasure window of the instance. Only a snapshot that you hold can reverse a shred.
- Keep the RavenDB master KEK in a KMS or HSM. Do not keep it in the app configuration. A leaked data
  snapshot or key snapshot alone is then not sufficient.
- After a batch of shreds, call `RavenDbInstanceKeyStore.RotateKek` with a new KEK. Run it in a
  maintenance window with no other key-store operations. It re-wraps each live key under the new KEK.
  Then destroy each copy of the old KEK. The wrapped per-instance keys in older snapshots are then
  permanently unwrappable. This mitigation applies to RavenDB only.

[Make crypto-shred durable](../how-to/make-crypto-shred-durable.md) shows where to configure these
mitigations.

### Deserialization safety rests on the seal

The seal also protects the deserializer. SoEx serializes the journal payloads with the
`IMessageSerializer` of the host. The default SoEx serializer binds each value to its declared type and
to an explicit list of known types.

A host can select the polymorphic Newtonsoft serializer. That serializer records the .NET type of each
value to restore the type later. This is a known deserialization-gadget surface. If attacker-controlled
bytes get to the deserializer, a forged type tag can create an unexpected type.

In SoEx.Workflow, only authenticated bytes get to the deserializer. Before the framework deserializes an
externally-influenceable payload, it decrypts and authenticates the payload. It uses AES-256-GCM under
the per-instance key. To forge a payload, an attacker needs the per-instance key. The attacker does not
have that key. The authenticated encryption that makes a shred final thus also controls all data that
gets to the deserializer. Injection safety and erasure both depend on the seal.

For defense-in-depth on the Newtonsoft serializer, use the pluggable serializer seam. You have two
options:

- Stay on the default serializer.
- Supply an `IMessageSerializer` that pins a type allowlist (a `SerializationBinder`).

Each option closes the gadget surface also for a forged in-envelope type. The design already makes that
case impossible. SoEx.Workflow leaves the binder to the host, for two reasons:

- The host supplies and configures the serializer.
- The seal already closes the reachable path.

## See also

- [Governance design](governance-design.md): the key, the index, and idempotency as one system.
- [Erasure API reference](../reference/erasure-api.md) and
  [erasure events](../reference/erasure-events.md).
