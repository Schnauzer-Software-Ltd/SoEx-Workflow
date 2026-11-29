> [!IMPORTANT]
> This file was LLM generated and is pending editing by the project maintainer.

# Packages

The SoEx.Workflow packages target `net10.0` and `net11.0`. They are not on nuget.org yet. Consume them by
project reference. You can also build from source and reference the built assemblies. Each package id
below is also the name of its assembly and its project.

You choose the consumption model for each instance. Thus most adapters hold both consumption models in
one package: the native `Governed*` hooks and the portable flow. Two runtimes support one model only.
Camunda 8 / Zeebe supports the native flow only. InProc (`SoEx.Workflow.Runtime.InMemory`) supports the
portable flow only.

## Core and adapters

| Package | Native flow | Portable flow |
|---|---|---|
| `SoEx.Workflow` | `GovernedStep<I>`, `GovernedTermination`, and the governed-core plumbing over the abstractions packages. The plumbing is the sealer, the gateway, runtime, and dispatch seams, and the erasure coordinators. | `WorkflowDriver<I>`, the portable driver |
| `SoEx.Workflow.Runtime.InMemory` | the in-memory governance stores (key, index, idempotency, lease, and maintenance). These stores are not a native flow. Each runtime can use them. | `InMemoryWorkflowRuntime`, the InProc driver target, and `InProcWorkflowGateway<I>` |
| `SoEx.Workflow.Runtime.DurableTask` | `GovernedTaskOrchestrator<TIn,TOut>` and `GovernedTerminationActivity` | `WorkflowOrchestration`, `StepActivity`/`TerminateActivity`, and `DurableTaskWorkflowHost` |
| `SoEx.Workflow.Runtime.Temporal` | `GovernedTerminationInterceptor` and `GovernedTerminationActivities` | `WorkflowOrchestration`, `WorkflowActivities`, and `TemporalWorkflowHost.BuildWorker` (durable) / `TemporalTestWorkflowHost` (time-skipping) |
| `SoEx.Workflow.Runtime.Elsa` | `GovernedTerminationActivity` | `WorkflowDriverActivity` and `ElsaWorkflowHost.BuildDurable` (durable) / `ElsaTestWorkflowHost` (in-memory). Elsa depends on json-everything packages that this repository builds from source. Before you use this package, decide how you get them. See the [adapter README](../../src/SoEx.Workflow.Runtime.Elsa/README.md#the-json-everything-packages). |
| `SoEx.Workflow.Runtime.Restate` | one fixed native onboarding flow (`NativeOnboardWorkflow`) in the Rust sidecar. For a different native flow, write a Rust Restate service in a separate sidecar. You also write the `/gov-step` and `/gov-terminate` host for it. | `RestateWorkflowHost` and the Rust `OnboardWorkflow` sidecar handler. See the [adapter README](../../src/SoEx.Workflow.Runtime.Restate/README.md). |
| `SoEx.Workflow.Runtime.Zeebe` | `ZeebeWorkflowHost` (`OpenStepWorker` and `OpenTerminationListener`) over a BPMN graph | — *(native flow only)* |

## Binding and statecharts

| Package | Contents |
|---|---|
| `SoEx.Transport.Workflow` | The SoEx binding and transport that host a step component: `WorkflowBinding<I>`, `WorkflowTransport`, `WorkflowEndpoint<I>`, `WorkflowActivityChannel<I>`, and `WorkflowListeners`. It references `SoEx.Workflow`. |
| `SoEx.Workflow.Statecharts` | Runs a Statechart as a step component: `StatechartStep`, `StatechartRouter`, `MachineStep`, `MachineEventData`, `StatechartOptions`, `StatechartCall`, `CallArgs<TContext>`, `StatechartCallFailedException`, `StatechartAction`, `StatechartJson`, `StatechartDurability`, and `ScxmlDurability`. It references `SoEx.Workflow` and the `XState` package. See [Drive a flow with a statechart](../how-to/drive-a-flow-with-a-statechart.md) and [Reference: statecharts](statecharts.md). |

## Abstractions

The abstractions packages hold the contracts that a consumer references. A consumer needs no reference to
the governed core. A business component compiles against the authoring package. A durable store
implements the contracts of the persistence package. Both packages keep their types in the
`SoEx.Workflow` namespace. Thus they give a narrower assembly reference with the same `using`.

| Package | Contents |
|---|---|
| `SoEx.Workflow.Abstractions` | The authoring contracts that a component compiles against: `WorkflowAction` and its extensions, `IErasureEvent` and its contexts, `DeterministicInstanceId`, `IdempotencyKey` |
| `SoEx.Workflow.Stores.Abstractions` | The persistence contracts that a durable store implements: `IInstanceKeyStore` / `ISubjectIndex` / `IIdempotencyStore`, the erasure-maintenance registries, and `ISubjectProtector` with `HmacSubjectProtector`. It references `SoEx.Workflow.Abstractions`. |

## Consumer-side utility (IDesign Method component)

| Package | Contents |
|---|---|
| `SoEx.Method.Workflow` | `WorkflowUtility`, the reusable durable-workflow plumbing over the `WorkflowSeam`. A peer entry component proxies to it for start, raise-event, and the subject and instance lookups. The host calls it as a system client for erasure and maintenance: erase requests, the abandoned-instance sweep, the held re-drive, and the deadline review. |
| `SoEx.Method.Workflow.Abstractions` | The proxied `IWorkflowUtility` faces: the `SubSystem` and `External` contracts |

## Durable governance stores

These packages are the durable alternatives to the in-memory stores of `SoEx.Workflow.Runtime.InMemory`.
The framework wires no store for you: you choose one for each contract. Each package
implements a contract from `SoEx.Workflow.Stores.Abstractions`. Configure them at your composition root.
See [Make crypto-shred durable](../how-to/make-crypto-shred-durable.md).

| Package | Contents |
|---|---|
| `SoEx.Workflow.Keys.OpenBao` | `OpenBaoInstanceKeyStore` (OpenBao Transit. The key stays on the server.) |
| `SoEx.Workflow.Keys.RavenDB` | `RavenDbInstanceKeyStore` (a data key wrapped with the master key, in compare-exchange) |
| `SoEx.Workflow.SubjectIndex.RavenDB` | `RavenDbSubjectIndex` |
| `SoEx.Workflow.SubjectIndex.EfCore` | `EfCoreSubjectIndex` (works with each provider) |
| `SoEx.Workflow.Idempotency.RavenDB` | `RavenDbIdempotencyStore` (compare-exchange) |
| `SoEx.Workflow.Maintenance.RavenDB` | RavenDB `IHeldInstanceRegistry` and `IErasureRequestRegistry`, and `RavenErasureStores`. One document store holds these registries and the subject index. |
| `SoEx.Workflow.Maintenance.EfCore` | EF Core `IHeldInstanceRegistry` and `IErasureRequestRegistry`, and `ErasureStores`. One database holds these registries and the subject index. |

Each `Maintenance` package references its matching `SubjectIndex` package. Thus one store can hold the
maintenance registries and the subject index. See
[Back the index and maintenance from one store](../how-to/make-crypto-shred-durable.md#optional-back-the-index-and-maintenance-from-one-store).

## SoEx dependencies at the composition root

The core `SoEx.Workflow` package references only these SoEx packages: `SoEx.Abstractions`,
`SoEx.Topology`, `SoEx.Context`, and `SoEx.Endpoint`. It does not depend on `SoEx.Hosting`. Reference these packages at process startup:

- `SoEx.Hosting` starts the host. It contains the default serializer
  (`SoEx.Hosting.Serializers.SystemText.JsonMessageSerializer`). The host registers this serializer as
  the `IMessageSerializer` automatically. Thus the serializer needs no separate package. The serializer
  needs the [known types](../how-to/choose-a-serializer.md#declare-the-known-types) that you pass to
  `builder.SoEx`.
- `SoEx.Context` holds the ambient context. A step that reads the ambient `SubjectContext` uses it.
  `SoEx.Workflow` references `SoEx.Context`, so a reference to `SoEx.Workflow` also gives you this package.

## Shipping status and upgrade paths

This section lists the open limits of SoEx.Workflow. Read them before you build a deployment on it.

- **Unpublished and unversioned.** Publication, release versions, and CI are deferred. The projects can
  be packed. The packages are not on nuget.org. The repository has no git tags. The projects set no
  release version. The repository has no CI pipeline. Consume the code by project reference at a pinned
  commit. Run the attestation again locally before you deploy. Packaging and a CI publish leg are
  planned future work.
- **The substrate is a pinned prerelease.** The base SoEx packages are pinned to one exact prerelease,
  `1.0.0-rc.1`. The substrate has no compatibility policy. Until a stable line exists, treat each
  substrate update as a breaking change. Rebuild and run the attestation again against it.
- **The governance stores create their schema with `EnsureCreated()`.** The EF Core subject index and
  maintenance stores build their schema on first use. They have no migrations. Thus a schema change has
  no defined in-place upgrade. Today, a schema change needs a new database.

  > [!WARNING]
  > Own the schema migrations of the EF-backed stores in production. Generate EF migrations against the
  > `DbContext`s until first-class migrations are available. Without them, a schema change needs a new
  > database.

  The held table has a `Kind` column. It is an integer: `0` is a retention hold, `1` is a park. A
  database made before this column lacks it. Before you upgrade, add the column with a default of `0`.
  Existing rows then read as retention holds. The RavenDB held registry needs no change. It reads a
  document without a `Kind` as a retention hold. On both stores, the parks that an earlier version
  recorded thus read as retention holds. The held re-drive shreds them. Before you upgrade, do the steps
  in
  [upgrade to a version that records the kind of hold](../how-to/operate-in-production.md#upgrade-to-a-version-that-records-the-kind-of-hold).

  The instance-lease registry uses a `Leases` table (`InstanceId` key, `RenewedAt`, `ExpiresAt`). A
  database made before this table lacks it. `EnsureCreated` makes no change to an existing database.
  Create the table before you wire the EF Core lease registry. On SQLite:
  `CREATE TABLE Leases (InstanceId TEXT NOT NULL CONSTRAINT PK_Leases PRIMARY KEY, RenewedAt TEXT NOT NULL, ExpiresAt TEXT NOT NULL);`
  The RavenDB lease registry needs no change.
- **Durable Task is verified on the emulator only.** The Durable Task adapter pins
  `Microsoft.DurableTask.* 1.28.0`. The tests run it against the DTS **emulator** only. A real
  Azure Durable Task Scheduler is outside the tests. Here, "Durable Task works" means "the emulator
  works". Validate against real DTS before you rely on it.
- **The Restate sidecar has a versioned wire contract. You build it by hand.** The .NET host and the
  Rust sidecar exchange a wire-contract version on each `/step` and `/terminate` call
  (`RestateWorkflowHost.WireVersion`). The host **refuses a mismatch**. Thus a stale sidecar binary
  fails with an error. It cannot run an old contract. The `/step` and `/terminate` callbacks have a
  request timeout (`STEP_TIMEOUT_SECS`, default 60). If the host stops responding, the callback
  fails at the timeout. Thus the host cannot block the invocation indefinitely. Build the sidecar in the source tree with `cargo build --release`. No
  versioned container image of it exists. The sidecar must run under a **supervisor**, for example a
  `systemd` or container restart policy. Rebuild it together with the host each time `WireVersion`
  changes. See the [adapter README](../../src/SoEx.Workflow.Runtime.Restate/README.md).
