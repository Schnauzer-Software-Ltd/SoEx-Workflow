> [!IMPORTANT]
> This file was LLM generated and is pending editing by the project maintainer.

# The architect's view

SoEx.Workflow adds durable workflow and right-to-erasure to an IDesign Method system. In a Method
system, a Manager is the front of each subsystem. The Manager calls Engines and ResourceAccess. A
topology composes the subsystems. SoEx.Workflow keeps this structure.

You wire two parts: the Workflow utility and its binding. This page describes the two parts and links to
the pages that build on them.

## Axioms

1. SoEx.Workflow is one Method Utility. It encapsulates one volatility.
2. The utility is the entrypoint of a sibling subsystem. Your Manager calls it through a SoEx proxy.
3. The utility has two contracts, one for each type of caller.
4. A `WorkflowBinding<I>` connects your entrypoint to the runtime.
5. Your Manager is a SoEx component with one typed input and one typed result.
6. Right-to-erasure is a contract that your entrypoint implements.

The sections below state the consequences of each axiom.

## A Method Utility

SoEx.Workflow is a reusable Method Utility: `WorkflowUtility`, in the
[`SoEx.Method.Workflow`](../reference/packages.md) package. Its volatility is durable governed step
execution with right-to-erasure. This volatility stays in the utility. Your Managers keep the business
logic and the business decisions.

The contract of the utility is stable. The logic of a Manager can change. The runtime can change. The
contract of the utility stays the same.

## A sibling subsystem, reached by proxy

The utility is the entrypoint of a sibling subsystem next to yours. The example pairs a `membership`
subsystem with a `membership-workflow` subsystem. Your Manager calls the utility through a SoEx proxy. A
proxy is a cross-subsystem call that the framework resolves. Your Manager does not construct the utility.
It does not receive the utility by constructor injection.

```
membership.Manager  ──proxy──▶  membership-workflow.WorkflowUtility   (start / raise event / recover subjects)
        ▲                                      │
        └──────────── proxy (IErasureEvent) ◀─┘   (drive crypto-shred back into your entrypoint)
```

Each call goes across subsystems through the framework. Thus the closed architecture of the Method stays
intact. Calls inside a subsystem do not go sideways.

Each Manager has its own workflow subsystem. The utility of a Manager holds only the instances of that
Manager. Thus the stores, the maintenance settings and the lifecycle of the utility are isolated for each
Manager. A system with three Managers has three workflow subsystems. Many Managers can share one utility.
This is an advanced option. See
[Share one utility between Managers](../reference/erasure-api.md#share-one-utility-between-managers-advanced).

The utility drives erasure back into your entrypoint through a second framework proxy. This return proxy
resolves through the `IErasureEvent` system client that your composition root already registered. Thus
your composition root has one registration. The two proxies make no cycle.

## Two contracts for two callers

The utility exposes two contracts. SoEx binds one channel for each contract, so the contracts are
different types. The two contracts map to the Method split between business-triggered calls and
operational calls:

- `SubSystem.IWorkflowUtility` is the contract that a peer Manager calls through a proxy to drive a
  flow:
  - `StartAsync` seals a first step and starts the instance.
  - `RaiseEventAsync` raises a business event on a waiting instance.
  - `SubjectsForAsync` recovers the subjects that are still mapped to an instance. An example use is a
    must-retain carve-out.
  - `InstancesForAsync` does the same index read in reverse. One flow key sets its scope.
- `External.IWorkflowUtility` is the contract that your composition root or your ingress calls as a SoEx
  system client:
  - `RequestEraseAsync` admits a right-to-erasure request.
  - `DrainEraseRequestsAsync` is the pass that shreds the request.
  - `SweepAbandonedAsync`, `ReDriveHeldAsync`, and `ReviewDeadlinesAsync` are backstops. They run
    independently of requests.

The utility owns the logic of the `External` operations. Your hosting process owns their cadence: a timer
or a scheduler calls them. Your Managers see the first contract. Your composition root and your operational
schedule see the second contract.

### Reverse lookup

`DeterministicInstanceId` derives an instance id again from business identity. It uses no store. A
Manager usually finds its instances with this derivation.

`InstancesForAsync` finds the subjects that the derivation cannot reach. A step can declare a person on
the action that it returns. The instance then holds subjects that were not in its start. An id cannot be
derived from those subjects.

The subject index spans all flows and all Managers that share the utility. A Manager must not receive
the instance ids of another Manager. Thus one flow key sets the scope of `InstancesForAsync`.

## The binding connects your entrypoint to the runtime

A `WorkflowBinding<I>` hosts the subsystem entrypoint whose operation is a workflow step. This binding
takes the place of a plain in-process binding. You put it in your topology as any other binding.

At process startup, your composition root resolves the endpoint of that binding. It builds the governed
step and the governed termination on that endpoint, and gives them to the runtime. Then it uses the
`WorkflowSeam` to connect these parts for each flow:

- the engine-agnostic `IWorkflowGateway`, which starts and raises on the chosen runtime
- the `WorkflowSealer`
- the message serializer.

Call `WorkflowSeam.Connect(flowKey, gateway, sealer, serializer)` one time for each flow that you host. When
Managers share a utility, call `WorkflowSeam.Connect<TErasure>(...)` instead, with the erasure contract of
the Manager that owns the flow. See
[Declare the erasure contract on each flow](../reference/erasure-api.md#declare-the-erasure-contract-on-each-flow).

The gateway and the binding hide the runtime, which is a volatility. The runtime is Temporal, Durable
Task, Elsa, Restate, Camunda 8 / Zeebe, or InProc. You choose it at composition. A change of runtime
changes no Manager. [The governed core](../reference/governed-core.md) gives the full wiring sequence:
resolve the endpoint, build the governed step and the governed termination, and connect the seam.

## Your Manager is a plain SoEx component

Each governed step runs your operation through the SoEx host pipeline: endpoint, then dispatcher, then
your operation. Thus your component opens no envelope, holds no workflow state, and names no runtime.
Your component is the component that the Method tells you to write: one typed input and one typed
result. A portable step operation can also declare a second parameter to receive event data.

You choose the location of the flow for each instance. It is the one architectural choice that you make
for each instance:

- In a native flow, you write the flow in the model of the runtime, for example a Temporal `[Workflow]`,
  an Elsa graph, or a BPMN diagram. Your operation returns a business result.
- In the portable flow, your operation returns a `WorkflowAction`. A SoEx driver runs the step loop.
  Thus one component runs unchanged on each runtime that supports the portable flow.

Both models have the same per-step governance: key mint, subject index, idempotency, and termination.
[Consumption models](consumption-models.md) describes the trade-off between the expressiveness of the
runtime and one component for all runtimes.

## Right-to-erasure is a contract of your entrypoint

Your entrypoint implements `IErasureEvent`:

- `OnRetaining` extracts must-retain data.
- `OnTerminated` does the bookkeeping after the shred.
- `OnRetentionHeld` is the quarantine for a failed extraction or a parked step.

The utility drives crypto-shred through this contract at the end of each instance. The `External`
contract turns "forget subject S" into one system operation that your host schedules. Thus erasure is
one mechanism. The utility owns the mechanism. Your contract supplies its parameters. Each Manager uses
this one mechanism.

[Crypto-shred and erasure](crypto-shred-and-erasure.md) describes the model.
[The erasure API](../reference/erasure-api.md) and
[run erasure maintenance](../how-to/run-erasure-maintenance.md) describe the operations.

## The volatility map

| Concern | Encapsulated in | Owner and volatility |
|---|---|---|
| The business decisions of the flow | your Manager (the step component) | yours. The volatile part. |
| Durable execution and the erasure mechanism | `WorkflowUtility` (a Utility in a separate subsystem) | provided. Stable when your code changes. |
| The durable runtime | the `IWorkflowGateway` behind the `WorkflowBinding` | hidden. Chosen one time at composition. |
| Key store · subject index · idempotency | the [governance services](../reference/governance-services.md) that you supply | replaceable resources (in-memory or durable) |

Keep this shape:

- business logic in your Managers
- durability and erasure in the utility
- the runtime behind the binding
- persistence in the resources that you supply.

Each concern in the first column is independent of the other concerns.

## Where to read next

- Wire it: [the governed core](../reference/governed-core.md) and [packages](../reference/packages.md).
- Choose a model: [consumption models](consumption-models.md), then
  [run the portable flow](../how-to/run-the-portable-flow.md) or
  [author a native flow](../how-to/author-a-native-flow.md).
- Trigger it from outside with webhooks, deterministic ids, and the authorization point:
  [the triggering seam](the-triggering-seam.md).
- Make it durable in production: [make crypto-shred durable](../how-to/make-crypto-shred-durable.md).
- See it run and reproduce the behavior: the [`examples/`](../../examples) and
  [verify it yourself](../how-to/verify-it-yourself.md).
