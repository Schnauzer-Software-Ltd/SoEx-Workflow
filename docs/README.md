> [!IMPORTANT]
> This file was LLM generated and is pending editing by the project maintainer.

# SoEx.Workflow documentation

The documentation uses the [Diátaxis](https://diataxis.fr) structure. It has four parts:

- **Tutorials** teach the product. In each tutorial, you build a workflow.
- **How-to guides** give the procedure for one task.
- **Reference** pages give the exact facts: signatures, packages, and the behavior of each runtime.
- **Explanation** pages describe the design and its trade-offs.

If SoEx.Workflow is new to you, start with the tutorials. Use a how-to guide for a task. Use the
reference for a signature or a detail about one runtime. Use the explanations to learn the reasons for
the design.

## Tutorials

Each tutorial is a complete example. You run it from start to end.

- [**1. Build your first workflow**](tutorials/01-your-first-workflow.md). Make an onboarding flow and
  run it to completion on the InProc runtime. It needs no infrastructure. Time: approximately 15
  minutes.
- [**2. Erase a subject**](tutorials/02-erase-a-subject.md). Extend the first workflow. Send a request
  to forget a person. Then make sure that crypto-shred made the data unrecoverable.

## How-to guides

Each guide gives the procedure for one task. The guides assume that you did the tutorials.

- [Choose a consumption model](how-to/choose-a-consumption-model.md). Choose the portable flow or a
  native flow.
- [Write a step component](how-to/write-a-step-component.md). Make the step DTOs, write the
  component, and implement the erasure events.
- [Run the portable flow](how-to/run-the-portable-flow.md). Host one component on InProc, Durable
  Task, Temporal, Elsa, or Restate.
- [Author a native flow](how-to/author-a-native-flow.md). Write the flow in the model of each runtime.
- [Drive a flow with a statechart](how-to/drive-a-flow-with-a-statechart.md). Run an XState machine
  as a step component on each runtime of the portable flow.
- [Evolve a running flow](how-to/evolve-a-running-flow.md). Change a flow that has live instances.
  The live instances continue to operate.
- [Trigger flows from outside](how-to/trigger-flows-from-outside.md). Start a flow from a webhook and
  raise events on it. The webhook holds only business identity.
- [Authorize the gateway seam](how-to/authorize-the-gateway-seam.md). Apply authorization at the
  trigger point. Make instance ids impossible to guess.
- [Make crypto-shred durable](how-to/make-crypto-shred-durable.md). Use a production key store,
  subject index, and idempotency store.
- [Operate in production](how-to/operate-in-production.md). Connect the metrics, set the alerts, and
  recover a held instance.
- [Run erasure maintenance](how-to/run-erasure-maintenance.md). Run the four maintenance passes: the
  drain of erasure requests, the sweep, the held re-drive, and the deadline review. The drain does the
  crypto-shred for each erasure request. The other three passes close the gaps over time.
- [Choose a message serializer](how-to/choose-a-serializer.md). Run on System.Text.Json or BoundJson.
  Declare the types that each serializer needs.
- [Customize PII detection](how-to/customize-pii-detection.md). Add a stricter subject matcher. PII is
  personally identifiable information.
- [Secure a PII deployment](how-to/secure-a-pii-deployment.md). Use this checklist before production.
  It lists the obligations that the threat model gives to you: keys, clear-text values in the journal,
  telemetry, transport, gateway authorization, and operations.
- [Verify it yourself](how-to/verify-it-yourself.md). Reproduce the behavior with the examples. The
  guide also lists the environment and timing traps that can give false results.

## Reference

These pages give the exact signatures, the packages, and the behavior of each runtime.

- [Packages](reference/packages.md). The contents of each NuGet package.
- [The governed core](reference/governed-core.md). `GovernedStep`, `GovernedTermination`,
  `StepContext`, and the wiring.
- [`WorkflowAction`](reference/workflow-action.md). The vocabulary of the portable flow.
- [Statecharts](reference/statecharts.md). `StatechartStep`, calls, asynchronous actions, the options,
  and the map from a machine to a flow.
- [Erasure events](reference/erasure-events.md). `IErasureEvent` and its context types.
- [Erasure API](reference/erasure-api.md). `ErasureCoordinator`, the sweep, and maintenance.
- [Governance services](reference/governance-services.md). The key store, the subject index, and the
  idempotency store.
- [Triggering](reference/triggering.md). `IWorkflowGateway`, `WorkflowSealer`,
  `DeterministicInstanceId`, and the `IWorkflowUtility` interface. A Manager calls `IWorkflowUtility`
  through a proxy.
- [Runtime matrix](reference/runtime-matrix.md). The map from the model to each runtime, and the
  semantic differences between the runtimes.
- [Transport security](reference/transport-security.md). The data on each network hop, and how to put
  TLS on it. This page covers data in transit. Crypto-shred covers data at rest.
- [Glossary](reference/glossary.md). The definitions of the terms in these docs.

## Explanation

These pages give the reasons for the design.

- [The architect's view](explanation/the-architects-view.md). This page is for the IDesign Method
  architect. It shows the position of SoEx.Workflow in a system, from the Workflow utility and the
  binding. To add SoEx.Workflow to an existing system, read this page first.
- [Consumption models](explanation/consumption-models.md). The two models, the shared governed core,
  and the reason that an instance cannot migrate between the models.
- [Crypto-shred and erasure](explanation/crypto-shred-and-erasure.md). The reason that erasure
  destroys a key, the sealed data and the guarded data, and the threat model.
- [Governance design](explanation/governance-design.md). The per-instance key, the subject index, and
  idempotency, and the reason for each of these three parts.
- [The triggering seam](explanation/the-triggering-seam.md). Deterministic ids, sealing without the
  endpoint, and the authorization point.
- [Runtimes and durability](explanation/runtimes-and-durability.md). The four durability models, and
  the reasons for the differences in behavior between the runtimes.
- [Versioning and evolution](explanation/versioning-and-evolution.md). The effect on in-flight
  instances on each runtime when you change a flow and deploy it again.
