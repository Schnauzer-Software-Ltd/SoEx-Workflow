> [!IMPORTANT]
> This file was LLM generated and is pending editing by the project maintainer.

# Host: all flows · Temporal · permanent server

This host runs all flows against a permanent Temporal server, the same as production. The host is a web
control panel on port 5002. It connects to the server on `localhost:7233` and runs until you stop it. The
server holds the durable state. One worker for each task queue (`pii-onboard`, `pii-renew`,
`pii-offboard`) runs for the life of the host. You operate each flow from the browser, one event at a
time.

- **A Onboarding**: portable flow. When a step returns a wait, the step seals the continuation of each
  branch. The activity result records the sealed continuations in the workflow history before the flow
  waits. A raised event is a Temporal signal. It carries only the event name and an optional payload. If a
  signal arrives before the wait, the workflow keeps it until the wait reads it. The waits have a timeout.
  The termination hook shreds the key.
- **B Subscription**: portable flow. Continue-as-new renews across the periods, on the Temporal
  `ContinueAsNew`. The idempotency store is enabled, so the charge of each generation applies one time.
- **C Offboarding**: native flow. A `[Workflow]` that the consumer wrote fans out governed revocations
  across systems in parallel. An interceptor schedules the termination hook. The portable flow cannot
  express this flow.
- **D Erasure**: the **Forget subject** button sends an erasure request for the subject. The host admits
  the request and drains it at once. The drain uses `ErasureCoordinator`. For each in-flight instance of
  the subject, the drain forces a termination. Crypto-shred and an index prune follow.

## Requirement: a Temporal server

This host needs a Temporal server on `localhost:7233`. If the host cannot reach the server, it prints a
message and stops.

To run the host, do these steps:

1. Start the Temporal server.
   `examples/dev/piimaker.sh --runtime temporal` starts the server in Docker and then starts the host.
2. Start the host:

```bash
dotnet run --project examples/PiiMaker/Hosts/Temporal/PiiMaker.Host.Temporal.csproj
```

3. Open the address of the panel in a browser. The host prints the address:

```
PiiMaker Temporal control panel → http://localhost:5002  (server localhost:7233)
```

## Continue-as-new carries the step sequence

Renewal (B) runs with the idempotency store. The portable-flow drivers carry the sequence of each step
across continue-as-new generations:

- Temporal and Durable Task carry the sequence in the run input.
- Restate carries the sequence in the suffix of its generation key.

Thus the idempotency key `(InstanceId, DtoType, Sequence)` stays unique for the full life of the instance.
A new generation never uses sequence 0 again. Thus its first step does not collide with the first step of
the previous generation. An earlier version did not carry the sequence. This caused an infinite
continue-as-new on Temporal. `PortableContinueAsNewIdempotencyTests` now covers it.
