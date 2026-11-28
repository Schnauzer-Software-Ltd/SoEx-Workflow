> [!IMPORTANT]
> This file was LLM generated and is pending editing by the project maintainer.

# Secure a PII deployment

SoEx.Workflow uses crypto-shred to erase data at rest in the durable journal. The other parts of a safe
deployment are your responsibility. The threat model in
[Crypto-shred and erasure](../explanation/crypto-shred-and-erasure.md) gives the limits of this
guarantee. This page turns those limits into a checklist to complete before production. Each item links
to the guide for that item.

## Keys and crypto-shred

- [ ] Use a durable, shared key store: OpenBao or RavenDB. Do not use the in-memory key store. The
  in-memory key store shreds in one process only. A "destroyed" key can then survive in a different
  place. See [Make crypto-shred durable](make-crypto-shred-durable.md).
- [ ] On RavenDB, keep the master KEK in a KMS or an HSM. Do not keep it in the app configuration. A
  leaked data snapshot or key snapshot alone is then not sufficient. See
  [Make crypto-shred durable](make-crypto-shred-durable.md).
- [ ] Keep key-store snapshots and backups for less time than your erasure window. A snapshot from before
  the destroy holds the key. On RavenDB, that snapshot and the KEK together can reverse a shred. After a
  batch of shreds, rotate the KEK with `RavenDbInstanceKeyStore.RotateKek`, then destroy the old KEK. On
  OpenBao, a restore of that snapshot reverses the shred. OpenBao has no client KEK to rotate. See the
  threat model in [Crypto-shred and erasure](../explanation/crypto-shred-and-erasure.md) and
  [Governance services](../reference/governance-services.md).

## Keep PII out of clear-text values

The journal keeps the instance id, the event names, the raise id, and the workflow result in clear text.
These values stay after the shred. The framework guards them against the subjects that it knows. Some
values are outside the guard: the event names that a native flow uses directly with the runtime, and an
event name that you pass directly to `IWorkflowGateway.RaiseEventAsync`. A portable timer has no name.
For the full list, see [Customize PII detection](customize-pii-detection.md). The primary defence is a design that
keeps PII out of these values.

- [ ] Derive instance ids with `DeterministicInstanceId`. It gives a hash. Never derive an instance id
  from an email address or another subject. See [Triggering](../reference/triggering.md).
- [ ] Name events by a kind that contains no PII. If a native flow gives a runtime timer a name or an id,
  keep that value PII-free also.
- [ ] Wire a `GatewaySealGuard` on each network-reachable gateway. It rejects a plaintext seed or a
  plaintext payload. It also rejects a raise id that contains a known subject. See
  [Triggering](../reference/triggering.md).
- [ ] In `OnRetaining`, write the PII that you must keep to your store. Never write it into a step result
  or a workflow result. See [Erasure events](../reference/erasure-events.md).
- [ ] To make the guard catch more than your declared subjects, make the subject matcher stricter. See
  [Customize PII detection](customize-pii-detection.md).

## Telemetry

Logs and traces are outside the shred boundary. A subject in a log or a trace stays after erasure.

- [ ] Keep a redacting telemetry-confidentiality component on the pipeline. The framework default redacts
  exception messages, scope values, and tag values on the error path. It works with no custom code. In
  production, do not replace it with the pass-through component. The pass-through component is for
  development. See the "Logs and telemetry" section of
  [Crypto-shred and erasure](../explanation/crypto-shred-and-erasure.md).
- [ ] Keep subjects out of type names, log scopes, span attributes, and metric tags. The framework always
  emits the exception type and the stack trace.

## Transport and access

- [ ] Use TLS on each network hop that leaves the host. See
  [Transport security](../reference/transport-security.md).
- [ ] Supply gateway authentication and authorization. The framework leaves both to you. Make instance
  ids unguessable. See [Authorize the gateway seam](authorize-the-gateway-seam.md).

## Delivery and step failure

- [ ] Use a durable idempotency store. Do not use the in-memory one. Set `StealAfter` to a time longer
  than your slowest step. Make the effects of your steps idempotent. Delivery is effectively-once. If a
  crash occurs between the effect commit and the done write, delivery is at-least-once. See
  [Governance services](../reference/governance-services.md).
- [ ] Learn the step-failure policy. The framework retries a step under a bounded policy. When the step
  uses all its attempts, the framework **parks** the instance and keeps its key. The instance then stays
  recoverable. Monitor the held count. Re-drive retention holds. Investigate each parked instance, then
  terminate it. On Restate, a failed step still retries with no limit. Alert on stuck instances there.
  See the step-failure row in the
  [Runtime matrix](../reference/runtime-matrix.md#step-failure-retry-and-poison).

## Operations and certification

- [ ] Run erasure maintenance on one node only. Erasure maintenance has four passes: the drain, the
  sweep, the held re-drive, and the deadline review. The drain shreds the instances of filed erasure
  requests. The sweep shreds an instance that was abandoned before its termination hook ran. See
  [Run erasure maintenance](run-erasure-maintenance.md).
- [ ] Wire the `SoEx.Workflow` metrics meter. Alert on the backlog age and the held count. The maintenance
  loops continue after a transient failure. They report the failure only through the `onError` hook. Wire
  that hook, and use it to alert on the freshness of the maintenance passes. See
  [Operate in production](operate-in-production.md).
- [ ] If erasure finality must survive a restart, wire a durable erasure tombstone. A raise that arrives
  after a shred then cannot re-create the instance and resume the flow. Only an in-memory tombstone
  ships. For a durable one, implement `IErasureTombstone` over a durable store.
- [ ] Certify the deployment-shaped composition against real infrastructure. Do not rely only on the run
  with no infrastructure. The hermetic test set proves logical behavior. It does not prove your wiring.
  See the [Runtime matrix](../reference/runtime-matrix.md) and [Verify it yourself](verify-it-yourself.md).
