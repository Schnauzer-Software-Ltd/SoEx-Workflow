> [!IMPORTANT]
> This file was LLM generated and is pending editing by the project maintainer.

# How to run the portable flow

In the portable flow, you write one component. Its step operation returns a
[`WorkflowAction`](../reference/workflow-action.md). SoEx supplies a driver for each runtime. The
driver runs the step loop. One `(step, termination)` pair runs unchanged on InProc, Durable Task,
Temporal, Elsa, and Restate. Camunda 8 (Zeebe) runs native flows only, so it is not in this guide. This
guide shows how to host the pair on each of these runtimes.

Before you start, do these two tasks:

1. [Write your step component](write-a-step-component.md). Its step operation must return a
   `WorkflowAction`.
2. [Wire the governed core](../reference/governed-core.md). The result is `step` and `termination`.

## Seal the first step

1. Seal the first step into a seed with `step.SealStep`.

   This operation starts a portable instance. It makes the per-instance key and encrypts the payload
   with that key.

```csharp
byte[] seed = step.SealStep(instanceId, new OnboardStep.Lookup("invitee@example.com"),
    WorkflowEnvelope.AmbientFor(step.Serializer, SubjectContext.Managed("invitee@example.com")));
```

The driver also seals all other data that it writes to the journal:

- each next-step envelope
- the state that a continue-as-new carries
- the recorded result

The runtime keeps only ciphertext. SoEx does all the encryption. In production, this protection needs
two things:

- a durable, shared key store. See [Make crypto-shred durable](make-crypto-shred-durable.md).
- a result that contains no PII (personally identifiable information).

## Host on a runtime

Each runtime uses the same `(step, termination)` pair. The runner is different for each runtime.

### InProc

InProc keeps all state in memory.

1. Make an `InMemoryWorkflowRuntime` and a `WorkflowDriver` for your component.
2. Start the driver with `driver.RunAsync(seed)`.

   The run stops at a wait and holds there.
3. Raise the event with `runtime.RaiseEventAsync`.
4. Await the completion to get the result.

```csharp
var runtime = new InMemoryWorkflowRuntime("inst-1");
var driver  = new WorkflowDriver<IOnboardManager>(runtime, step, termination);

Task<byte[]> completion = driver.RunAsync(seed);                       // parks on a wait
await runtime.RaiseEventAsync("inst-1", "invite-accepted",
    step.SealStep("inst-1", new OnboardStep.Assign("res-1", "confirmed-user")));
byte[] result = await completion;
```

InProc time does not move on its own. `runtime.Advance(TimeSpan)` moves the in-memory clock forward. It
fires each `WaitForEvent` timeout and `Delay` timer whose deadline has passed. A process restart clears
all InProc state. Use InProc for tests and demos.

### Durable hosts

1. Find the durable host builder for your runtime in the table.
2. Give the same `(step, termination)` pair to that builder.

| Runtime | Durable host builder |
|---|---|
| **Durable Task** | `DurableTaskWorkflowHost.Build(conn, step, termination)` → schedule `OrchestrationName` with `seed`. Set `conn` to a Durable Task Scheduler. |
| **Temporal** | `TemporalWorkflowHost.BuildWorker(client, taskQueue, step, termination)` → a `TemporalWorker` on your connected cluster client. Run it with `ExecuteAsync`. A new worker resumes the instances that the server keeps. |
| **Elsa** | `ElsaWorkflowHost.BuildDurable(step, termination, configureElsa, configureServices?)` → in `configureElsa`, supply your workflow(s) and a persistence provider, for example EF Core. |
| **Restate** | `RestateWorkflowHost.Build(stepUrl, step, termination, authToken)` → the `/step`+`/terminate` callback host. The Rust `OnboardWorkflow` in the Restate sidecar drives it. See the [Restate adapter README](../../src/SoEx.Workflow.Runtime.Restate/README.md). |

On all these runtimes, the governed `(step, termination)` pair is the same. The host builder is
different for each runtime.

#### Elsa

1. On Elsa, register a workflow definition with one activity. Make the shipped driver its root.

```csharp
public class OnboardWorkflow : WorkflowBase
{
    protected override void Build(IWorkflowBuilder builder) => builder.Root = new WorkflowDriverActivity();
}
```

2. Do not set properties on the driver.

   Elsa builds a registered definition one time. That build cannot read the run input. An instance
   that Elsa loads again on a new host holds no live object references. Thus the driver gets its data
   from these sources:

   - The governed core comes from DI. `BuildDurable` registers both parts.
   - The saga id comes from the Elsa correlation id.
   - The sealed seed comes from the `seed` workflow input.

3. Start instances and raise events through [`ElsaWorkflowGateway`](trigger-flows-from-outside.md).

   The gateway sets the correlation id and the `seed` input. Elsa publishes the completed result to the
   `soex:result` workflow variable.

If you build the definition for each run and hold it, you can set `Step`, `Termination`,
`SagaInstanceId`, and `Seed` on the activity. `ElsaTestWorkflowHost` uses this form in memory. A
restart clears the state of this form. Thus this form is not durable.

### Test hosts

Temporal and Elsa also supply test hosts. They need no external server. Use them for fast tests. A
restart clears all state of a test host.

| Runtime | Test host |
|---|---|
| **Temporal** | `new TemporalTestWorkflowHost(step, termination).RunAsync(id, seed, prearmedEvents)` (the Temporal time-skipping test environment) |
| **Elsa** | `new ElsaTestWorkflowHost().Start(id, step, termination, seed, prearmedEvents)` (the Elsa in-memory provider, no persistence) |

## Drive it from outside

A webhook can start a hosted instance and raise events on it. The webhook holds only business
identity. See [Trigger flows from outside](trigger-flows-from-outside.md).

## Reference

- The [`WorkflowAction` vocabulary](../reference/workflow-action.md) that your component returns.
- The [packages](../reference/packages.md) that each runtime needs.
- [Runtimes and durability](../explanation/runtimes-and-durability.md). How each runtime keeps its
  data.
