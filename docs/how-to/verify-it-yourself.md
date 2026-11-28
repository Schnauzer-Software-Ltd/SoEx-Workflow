> [!IMPORTANT]
> This file was LLM generated and is pending editing by the project maintainer.

# Verify it yourself

The public [`examples/`](../../examples) folder is a complete consumer composition that you can run. It
wires a SoEx system onto all six runtimes. Use it to test the behavior of SoEx.Workflow from end to end.
Use it also to judge the guarantees of SoEx.Workflow.

This guide gives the setup. It lists the traps that can give a false result. It helps you read each
result correctly. You decide what to verify. The [explanations](../README.md#explanation) tell what each
guarantee means. A pass must include the paths that you care about. A server that was not ready can cause
a failure. Check for that cause first.

## What to run

1. Build the json-everything packages one time in each clone: `eng/json-everything/build.sh`.

   The Elsa adapter depends on `JsonSchema.Net`, `JsonPointer.Net`, and `Json.More.Net`. The script
   builds these three packages from their MIT source and puts them in `eng/local-feed`. The
   `nuget.config` of the repository takes these three packages from that folder only. If you do not run
   the script, restore fails with `NU1101` for `JsonSchema.Net`. The script needs bash, git, the .NET 10
   SDK, and unzip. The [Elsa adapter README](../../src/SoEx.Workflow.Runtime.Elsa/README.md#the-json-everything-packages)
   gives the reason.
2. Build the product: `dotnet build SoEx.Workflow.sln`.
3. Build the examples: `dotnet build examples/SoEx.Workflow.Examples.sln`.
4. If you test Restate, run `cargo build --release` in `examples/PiiMaker/Hosts/Restate/sidecar-rs`.

   This command builds the example sidecar. The Restate example host builds this sidecar only when the
   binary is absent. See trap 1. The example hosts use the example sidecar only. The framework sidecar in
   `src/SoEx.Workflow.Runtime.Restate/restate-sidecar-rs` is a different binary.
5. Start the example hosts that you need.

   Each `examples/PiiMaker/Hosts/<Runtime>` folder starts the same consumer system as a small web control
   panel. Each host serves these plain HTTP endpoints, and some more:

   - `POST /IMembershipManager/…`
   - `GET /example/status/{id}`, which returns `{instanceId, keyLive}`
   - `POST /example/erase`
   - `GET /example/host`
6. Send requests to the hosts with a tool of your choice.

[`examples/dev/smoke-all-hosts.sh`](../../examples/dev/smoke-all-hosts.sh) is a worked end-to-end test. On
each runtime, it does one full path:

1. Start an instance.
2. Read its status to confirm that its per-instance key is live (`keyLive: true`).
3. Request erasure.
4. Read the status again to confirm that the key is gone (`keyLive: false`).

The script handles the timing traps below. It is a starting point. Read it, then change it for your
checks. You can add more checks.

## Coverage and the servers that are up

InProc needs no infrastructure. It tests the least. A durable runtime is tested only when its server is
up. A pass on a machine with no servers certifies a reduced subset. Each report must name the servers that
were up. A pass with Temporal, Durable Task, Restate, Camunda 8, and a durable key store means a different
thing from a pass without them.

> [!NOTE]
> The Temporal time-skipping host (`TemporalTestWorkflowHost`) uses the Temporal test server. The SDK
> **downloads this server on first use**. Thus the first run on a new machine needs network access. It needs no Temporal server. Later runs
> use the cached binary. They need no network.

| Runtime | Needs | Default port(s) |
|---|---|---|
| InProc | nothing | — |
| Temporal | a Temporal server | 7233 |
| Durable Task | the DTS emulator (or a scheduler) | 8080 |
| Restate | restate-server, and `cargo` to build the sidecar | 8088 (ingress), 9070 (admin) |
| Elsa | nothing (SQLite file) | — |
| Camunda 8 / Zeebe | the broker and its REST/Operate API | 26500 (gRPC), 8090 (REST/Operate) |
| durable key store | OpenBao or RavenDB (for persistence and restart checks). Select it with `PIIMAKER_KEYSTORE` (`inmemory`, `openbao`, or `ravendb`). | 8200 (OpenBao), 8085 (RavenDB) |

## The traps that produce false reports

Each trap comes from the environment or from timing. None of them is a defect in SoEx.Workflow. If you do
not know a trap, it gives a wrong result.

1. **Rebuild the Restate sidecar after each change.** The Restate path runs a compiled Rust binary out of
   process. Rebuild it with `cargo build --release`. Until you rebuild it, the old binary runs. If the wire
   version changed, the host refuses the old binary with `400`. If only the behavior changed, the old
   binary runs the old behavior with no error. Your result then shows code that no longer exists. If the sidecar build is present
   but broken, record a failure. A broken build certifies nothing.

2. **On Temporal, wait for the first step.** A start mints the per-instance key. The start returns
   immediately. The subject index gets its entry when the first governed step runs on the worker. On
   Temporal, the worker must first pick up the workflow. Thus the first step runs one or two seconds
   later. An erase or an inspection in that gap seems to do nothing. The result looks like a defect.
   Before you judge, wait for the first step or retry. The other runtimes run the first step almost
   immediately.

3. **On Zeebe, retry the first start.** The web endpoint accepts HTTP before the broker accepts the first
   process-instance creation. The first start can time out even when all components are correct. Retry
   the first start until the broker accepts it.

4. **Use a durable, shared key store for persistence claims.** The in-memory key store is in-process only.
   With this store, a test that a shred survives a process restart correctly shows no persistence. This
   result tells nothing about the design. For each persistence, restart, or cross-process claim, use a
   durable store: OpenBao or RavenDB.

5. **Poll for a successful call before you start.** A control panel listens before its server is ready for
   queries. A container opens its port before the service in it answers. A successful call shows
   readiness. An open port does not.

6. **Stop hosts by PID or by port.** Do not `pkill -f` a pattern that also matches your command. The kill
   then stops the shell or script that runs it, in the middle of the run. The result then looks like a
   failure.

7. **Give each Durable Task workload a separate task hub.** If an example host and a second Durable Task
   workload share one task hub, each takes the activities of the other. They then fail in confusing ways.

## Read a result correctly

1. Accept only zero failures as a pass.
2. Make sure that the run covered each path that you report.

   The results hold only the hosts and checks that the run selected. A host or check that the run did
   not select certifies nothing. A selected host or check fails if it cannot reach its server. Find the cause.
   Do not report it as a pass.
3. Match each claim to the setup.

   A persistence or restart conclusion needs a durable store. An in-memory run tells nothing about
   persistence. A cross-runtime conclusion needs the servers of those runtimes.
4. Before you report a failure, eliminate the traps above, especially traps 1 to 3.

   A failure that occurs again is a true signal. Most reports of a defect come from these setup traps.

The [runtime matrix](../reference/runtime-matrix.md#verifying-locally) gives the behavior of each runtime
and the note about conditional coverage.
