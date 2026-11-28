> [!IMPORTANT]
> This file was LLM generated and is pending editing by the project maintainer.

# Versioning and evolution

This page describes what occurs to in-flight instances when you change a flow and redeploy it. Two
choices control the result: the consumption model of the instance and its runtime. You made both
choices before the change. This page also gives one pattern that fully isolates an old version from a
new version. For the procedure, see [Evolve a running flow](../how-to/evolve-a-running-flow.md).

## Axioms

1. SoEx.Workflow has no versioning type and no migration engine.
2. In the portable flow, the orchestration is framework code. Your operation runs as a step off the
   replay path.
3. In a native flow, you write the orchestration. The rules of the runtime apply to a change.
4. `DeterministicInstanceId` folds its prefix into the id.

The sections below state the consequences of each axiom.

## The portable flow rolls forward

In the [portable flow](consumption-models.md), the orchestration is framework code. It stays the same
when your business logic changes. Your operation runs as a step off the replay path:

- On Temporal or Durable Task, the step is an activity.
- On Restate, the step is an HTTP call.
- On InProc, the step is a direct dispatch.

Thus a change to your code causes no non-determinism error. When an in-flight instance resumes after a
redeploy, its remaining steps run the new code. The runtime does not run the steps that it already
recorded again.

The default for the portable flow is thus roll-forward. A paused instance runs your latest code from the
point where it resumes. Roll-forward is correct for a bug fix or an additive change. A re-drive in all
other parts of the system works the same way: it runs against the code that is deployed now.

### Incompatible state

Incompatible state is the risk. New step code can fail on state that an earlier version made. Two
examples:

- Version 2 of a step reads a field that version 1 did not seal into the seed.
- Version 2 retires a step kind, and an in-flight instance will route to that kind.

Replay does not check for this. The instance fails, or behaves incorrectly, when it gets to the changed
step. Use one of these two methods to prevent this:

- Keep step inputs backward-compatible. Add fields. Do not remove or repurpose fields. Continue to handle
  the old kinds while an instance can still route to them.
- Segregate the versions, so that old instances never meet new code. See
  [pin-and-drain](#pin-and-drain) below.

### Framework upgrades

An upgrade of the SoEx.Workflow package can change the framework orchestration that the portable flow
replays. Treat a framework upgrade as a change to workflow code on your runtime. If the orchestration
shape changed between versions, drain or pin across the upgrade. Do not redeploy under running
instances.

## A native flow follows the rules of its runtime

In a [native flow](../how-to/author-a-native-flow.md), you write the orchestration. The runtime replays
or resumes the control structure of your flow. Each runtime has a separate set of rules for a change to
that structure under running instances. Thus, for a native flow, the runtime has the largest effect on
the result.

## What each runtime does on redeploy

| Runtime | In-flight instances on redeploy | Tool for a breaking change |
|---|---|---|
| **Durable Task (DTFx / DTS)** | Portable: safe, because the step is an activity. Native: the runtime replays the orchestrator. It has no in-code patch API. A changed orchestrator can corrupt the replay. | Deploy the new version under a different orchestration name. Route new starts to it. Old instances drain on the old name. The gateway takes the orchestration name as a parameter. |
| **Temporal** | Portable: safe, because the step is an activity. Native: the runtime replays the `[Workflow]`. A change to its control flow can throw a non-determinism error. | Use the facilities of Temporal: `Workflow.Patched` / `Workflow.DeprecatePatch` to gate the change, or Worker Build-ID versioning. Build-ID versioning keeps running instances on the old worker. New starts use the new build. |
| **Elsa** | Elsa versions definitions natively. Each running instance stays on the version on which it started. A newly published version applies to new starts only. | `ElsaWorkflowGateway` starts `VersionOptions.Latest`. Thus new starts use your latest published definition. In-flight instances finish on the definitions on which they started. The gateway takes no version. To hold back new starts, do not publish the new version yet, or start the instances with your own Elsa call that names a specific version in the definition handle. |
| **Restate** | Restate versions deployments natively. In-flight invocations continue to run against the deployment on which they started. A new deployment serves new invocations. | The flow is in the sidecar binary, so a new version is a new sidecar deployment. The deployment model of Restate does the cutover. |
| **Camunda 8 / Zeebe** (native only) | Camunda versions BPMN process definitions natively. Each running instance stays on the version under which it was created. A new deployment gets a new version number. Only new starts use it. | The gateway starts `.LatestVersion()`. Thus new starts use your newest diagram, and in-flight instances drain. Camunda also supports explicit process-instance migration, which maps old activities to new activities. You drive it against the runtime, outside the framework. |
| **InProc** | Keeps state in memory. A restart clears in-flight instances. Thus in-flight versioning does not apply. Use InProc for tests and demos. | Not applicable. |

The table shows two groups of runtimes:

- Elsa, Restate, and Zeebe pin definitions natively. An in-flight instance is already isolated from a
  new deployment. Your main decision is when new starts move to the new version.
- Temporal and Durable Task are event-sourced. The portable flow is safe, because your code is an
  activity. For the native flow, use the versioning tool of the runtime.

## Pin-and-drain

Pin-and-drain keeps old instances away from new code. It uses no framework machinery. Use it when a
change to step state is not backward-compatible, or when you cannot safely patch a native flow.

Pin-and-drain uses the id derivation that you use to trigger flows. `DeterministicInstanceId` folds its
prefix into the id. Thus a version token in the prefix gives each version a separate id space:

```csharp
// v1 in production today
var id = DeterministicInstanceId.For("onboard", orgId, email);

// cut over: new starts land in a distinct id space that never collides with v1's ids
var id = DeterministicInstanceId.For("onboard.v2", orgId, email);
```

1. At the cutover, point your start-side code at the new prefix.
2. Continue to raise events at the in-flight v1 instances under the old prefix until they finish. This
   is the drain.

New `onboard.v2` starts get new ids. These ids cannot collide with the `onboard` instances that still
run.

### What else each runtime needs

- On the runtimes that pin definitions natively (Elsa, Restate, Zeebe), the id split is sufficient by
  itself.
- On Temporal or Durable Task portable flows, the id space and a redeploy are sufficient. The step code
  runs off the replay path.
- For a native Temporal or Durable Task flow, add a distinct workflow type or orchestration name to the
  id-space split. Then the old journals never replay under new code.

### Raising events during the drain

A caller that derives an id again to raise an event must know the version prefix of the target instance.
Design for this. During a drain window, the caller usually tries the current version and then the
previous version. The caller can also keep the id that it received at start time and use that id.

## No version migration

A running instance stays on the definition of its version. The framework gives two operations for a new
version:

- **Roll-forward.** When you fix code and redeploy, a re-drive runs against the code that is deployed
  now. This is the roll-forward above.
- **Drain.** When you need isolation, drain the old version.

The framework does not rewrite a running instance from the definition of one version into another. This
decision is deliberate. It is a different decision from [why there is no migration between consumption
models](consumption-models.md#why-theres-no-migration).

In-flight migration rewrites the recorded history of a running instance to a new shape. It is a
runtime-native operation, for example Temporal patching or Camunda instance migration. You drive it
directly against the runtime.

## See also

- [Evolve a running flow](../how-to/evolve-a-running-flow.md): the recipe that applies this page.
- [Consumption models](consumption-models.md): the portable and native models and the replay paths.
- [Runtime matrix](../reference/runtime-matrix.md): the per-runtime evolution summary, with the
  other divergences.
- [The triggering seam](the-triggering-seam.md): how `DeterministicInstanceId` derives an id. The
  pin-and-drain pattern uses this derivation.
