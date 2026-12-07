> [!IMPORTANT]
> This file was LLM generated and is pending editing by the project maintainer.

# How to drive a flow with a statechart

You can run a Statechart as a SoEx workflow. The chart can come from Stately Studio, XState JSON, or
SCXML. SoEx runs the chart directly. You write no step DTO for each state by hand. Use a Statechart for a
flow that is easier to draw than to write.

A Statechart runs as a standard **step component** behind a standard contract, on the portable flow. The
governed step applies to it in full:

- the sealed journal
- crypto-shred
- the PII guards (PII is personally identifiable information)
- idempotency
- subject enrollment

Each of these works as it does for a hand-written step component.

[Reference: statecharts](../reference/statecharts.md) lists each type and member that this guide uses.

## What you need

- `SoEx.Workflow.Statecharts`. This package wraps
  [statelyai/xstate-dotnet](https://github.com/statelyai/xstate-dotnet).
- `XState` version `0.1.0-beta.1`, from nuget.org. `SoEx.Workflow.Statecharts` references this version.
- `XState.Scxml`, if you write your charts in SCXML. The adapter takes a machine as its input. Thus the
  adapter has no dependency on this package.

The XState library reads XState **v6** JSON and SCXML. The library has no runtime. A transition is a pure
function from `(machine, state, event)` to `(state, effects)`. The effects are data. The work divides into
three parts:

- **The XState library** calculates each transition and returns its effects. The snapshot records the
  state, the context, and each pending timer, with its id and its declared delay. The library has no
  scheduler, no timer service, and no mailbox.
- **`StatechartStep`** runs the effects: the actions and the calls. It gives the result of each call and
  each immediate raise back to the machine, in the same step. It calculates the deadline of each timer and
  returns one `WorkflowAction`.
- **The workflow runtime** supplies the durable part: the journal, the retry, the durable timer, and the
  delivery of each raised event.

### What goes across the wire

Each node loads the chart locally at start. The chart stays on that node. The snapshot goes across the
wire, on the sealed step DTO. The node feeds the snapshot back into the chart that it holds. A chart with a
`version` and a `MachineVersions` registry can change after an instance parked. The node then feeds the
snapshot into the version that wrote it. A chart that changes with no new version is refused at the resume. The
step carries a fingerprint of the chart that wrote it, and a different fingerprint stops the step with
`InvalidOperationException`. The instance parks with its key, and you can register the earlier chart as a
version to recover it. A chart built in C# has no source text, so its fingerprint sees only its states,
their targets, timers and calls.

## 1. Write the Manager

1. Write the contract of the Manager with a step DTO and the data that a raise can carry.

   The contract has the standard shape of a portable Manager contract. It contains no Statechart type. A
   Manager with a chart is a standard workflow Manager.

2. Implement `IErasureEvent` on the Manager.

   Each workflow-hosted Manager must implement the erasure contract. The composition refuses a Manager
   without it.

3. Take the components that the chart calls as constructor parameters of the Manager.

   SoEx resolves the Manager and its components for each call. Declare a proxy for each component in the
   topology, as for any Manager.

4. Pass the components to `AdvanceAsync` as `services`.

   Each call and each action of the chart gets its components from the `services` of the step. The chart
   holds no component.

```csharp
public interface IExpenseManager
{
    Task<WorkflowAction> Approve(MachineStep step, MachineEventData? data = null);
}

public sealed record ExpenseComponents(IBudgetEngine Budget, INotificationAccess Notifications);

public sealed class ExpenseManager(StatechartStep process, IBudgetEngine budget, INotificationAccess notifications)
    : IExpenseManager, IErasureEvent
{
    public Task<WorkflowAction> Approve(MachineStep step, MachineEventData? data = null) =>
        process.AdvanceAsync(step, data, new ExpenseComponents(budget, notifications));

    // Mandatory for a workflow-hosted manager: the composition refuses one without the erasure contract
    // rather than letting the termination degrade to a silent no-op. A manager holding data outside the
    // sealed journal extracts it in OnRetaining, while the key is still live.
    public Task OnRetaining(RetainingContext context) => Task.CompletedTask;
    public Task OnTerminated(TerminatedContext context) => Task.CompletedTask;
    public Task OnRetentionHeld(RetentionHeldContext context) => Task.CompletedTask;
}
```

5. Keep and load the chart in the Manager.

   The process belongs to the Manager. In the Manager, you also bind the names in the chart to the
   component calls. [`examples/Statechart`](../../examples/Statechart/README.md) shows the layout.

6. Declare `MachineStep` and `MachineEventData` as known types of the message serializer, together with
   `WorkflowKnownTypes.Framework`.

```csharp
builder.SoEx(topology, new KnownTypes([
    .. WorkflowKnownTypes.Framework,
    typeof(MachineStep),
    typeof(MachineEventData),
]));
```

## 2. Choose a format, and load the chart

You can use XState v6 JSON or SCXML. The two formats keep the state of the chart in different ways:

| | JSON | SCXML |
|---|---|---|
| Chart state across a park | data. It survives a park with no extra code. | the datamodel is in a JavaScript engine. The journal cannot hold an engine. |
| Conditions and assigns | supported | supported, after you name the values to carry |
| What you write | nothing | two lines that name the values to keep |

### JSON charts

JSON is the default format. The context of a JSON chart is JSON. The snapshot carries it with no extra
code. The context type is `JsonElement`, so you declare no C# context type:

```csharp
StateMachine<JsonElement> machine = MachineConfig.FromJson(
    chartJson,
    new MachineImplementations<JsonElement>()
        .Action("recordApprover", args => audit.Record(args.Event))
        .Guard("isManager", args => roles.IsManager(args.Context)));
```

The context is the `context` JSON of the chart, as a `JsonElement`. Section 3 sets `ContextConverter` to
read it back after each park.

### SCXML charts

Load an SCXML chart with `ScxmlConverter.Parse`. This method is in the separate `XState.Scxml` package.

1. Check the chart with `ScxmlDurability.RequireDurable` before you parse it.

   If the chart keeps values in its datamodel, you must make a decision about them.

```csharp
StateMachine<ScxmlDataModel> machine = ScxmlConverter.Parse(ScxmlDurability.RequireDurable(xml));
```

`RequireDurable` accepts a chart that routes on event names only. It refuses a chart that uses `<data>`,
`<assign>`, `<script>`, a `cond` attribute, or a related element or attribute. The refusal is an
`InvalidOperationException` that names each element and attribute that it found. The
check runs before the first instance exists. Thus a value cannot disappear at the first wait months later.

`RequireDurable` is the default check. If a chart needs its datamodel, the chart can carry it, as section
3 shows. Do not call `RequireDurable` for that chart. `DatamodelUse(xml)` returns the list of elements
and attributes that `RequireDurable` refuses. The list is empty for a chart that routes on event names
only. `DatamodelUse` does not throw for a chart that uses its datamodel. It throws only for an empty or
malformed document. Use it to audit a folder of charts before you choose a format.

### The chart and the code

The calls, actions, and guards of a chart are names. You supply the code for them at import. The import
refuses each name that has no implementation. It reports all of the missing names at one time. The chart
sets the shape of the flow. Your code sets what each state does.

> [!CAUTION]
> Load a byte-identical chart on each worker and in each replay. If two workers have different machines,
> the flow diverges.

At deploy time, you choose the source of the chart:

- An embedded resource is the safest default. The assembly pins it. Thus the chart cannot skew between
  workers.
- If a file or a config store is versioned and immutable for each deploy, it is satisfactory.
- Do not load the "latest" chart from a store that can change.

Load each chart **one time, at start**. Do not load it for each step. A machine is an immutable value with
a pure transition function. Thus one machine serves each step of each workflow instance. A parse for each
step only uses real time. The snapshot goes across the wire. The chart stays on the node.

## 3. Bind the chart to the flow

1. Create a `StatechartStep` with the machine and a `StatechartOptions`.
2. Set `ResumableEvents` to the events that a caller can raise.
3. Set `ContextConverter` to read the context back from JSON.

```csharp
var chart = new StatechartStep(machine, new StatechartOptions
{
    // The events an outside caller may raise at a parked machine, in the order they become wait branches.
    ResumableEvents = ["approve", "reject"],
    // The snapshot crosses the journal as JSON, so say how to read the context back.
    ContextConverter = StatechartOptions.JsonContext<JsonElement>(),
});
```

The constructor checks the machine. If the chart cannot run as a durable flow, the constructor refuses it.
The error lists each problem. See [Loop a state on a timer](#loop-a-state-on-a-timer) and the
[load-time check](../reference/statecharts.md#statechartdurability).

4. For an SCXML chart, also set `ScxmlContextIsNotCarried`, `CaptureContext`, `ApplyContext`, and
   `ReleaseContext`.

   The context of an SCXML chart is a live JavaScript engine. The journal cannot hold an engine.

```csharp
var chart = new StatechartStep(machine, new StatechartOptions
{
    ResumableEvents = ["nudge", "close"],
    // The engine cannot travel, so it is not carried; a fresh one comes from the chart we already hold.
    ScxmlContextIsNotCarried = true,
    ContextConverter = _ => machine.GetInitialState().State.Context,
    // The VALUES can travel. Name the ones that must survive a park; anything you leave out is gone.
    CaptureContext = ctx => Json(((ScxmlDataModel)ctx!).GetValue("attempts")),
    ApplyContext = (ctx, json) => ((ScxmlDataModel)ctx!).Engine.SetValue("attempts", Read(json)),
    // A step is the whole life of that engine, so release it rather than leaving it to the collector.
    ReleaseContext = ctx => ((ScxmlDataModel)ctx!).Engine.Dispose(),
});
```

These lines are in your code. Thus only a consumer that uses SCXML depends on a JavaScript engine.

### Declare the resumable events

You declare `ResumableEvents`. Two facts make this necessary:

- A snapshot does not list the events that the machine accepts next. Thus the library cannot derive them
  from the machine.
- The runtime journals each of these names in clear text as its delivery key. Thus you must choose the
  names that a flow exposes.

Each wait lists only the declared events that the current state, or one of its parent states, can take.
The library does not evaluate guards for this. Thus a raise of an event that the state cannot take yet
waits for a state that can take it. Elsa is different: it refuses a raise that has no wait. A declared
event that no state of the chart takes is in each wait. This is the timer guard of
[A wait on a timer only](#a-wait-on-a-timer-only).

If more than one event can be delivered at the same time, the declared order sets which one wins.

`StatechartStep` refuses a list that names one event two times.

`ResumableEvents` contains only the events that a person or a system outside the flow raises. The results
of calls and the raises that the chart makes to itself stay inside the step. Do not declare them.

### Set the context converter

Set `ContextConverter` for each machine, and for each chart from JSON. The snapshot goes across the
journal as JSON. The context comes back as a dictionary. The converter turns the dictionary back into the
context type of the machine. If `ContextConverter` is not set, the first step after a park fails. For a
chart from JSON, use `StatechartOptions.JsonContext<JsonElement>()`. For a typed context, use
`JsonContext<T>()`.

## 4. Start the flow

1. Call `chart.Seed` with the start input to make the first step.

   The seed runs nothing. It records the machine, its version, and the input.

2. Seal the step.
3. Start the instance.

```csharp
byte[] seed = step.SealStep(instanceId, chart.Seed(JsonSerializer.SerializeToElement(new { orderId })),
    WorkflowEnvelope.AmbientFor(step.Serializer, SubjectContext.Managed(email)));
await gateway.StartAsync(instanceId, seed);
```

The first governed step starts the machine. That step runs the entry actions and the calls of the initial
state. Thus the first work of the chart runs under the seal, the retry, and the idempotency of a governed
step.

The seed carries the input as JSON. The first step reads it back with `InputConverter`. By default, a JSON
object stays a `JsonElement`. For a chart from JSON, a `JsonElement` input replaces the `context` of the
chart. Thus the input must contain each context property that the chart reads. If you build a machine in
C# with a typed context, set `InputConverter` to deserialize your input type.

The seed fixes the version of a new instance. A deploy between the seed and the first step keeps that
version.

## 5. Move the flow

1. Raise one of the declared events:

```csharp
await gateway.RaiseEventAsync(instanceId, "approve",
    sealer.SealEventData(instanceId, new MachineEventData("\"ana\"")));
```

`sealer` is a `WorkflowSealer` for the flow. If a host holds the `GovernedStep`, it can call
`step.SealEventData` with the same arguments. See [Triggering](../reference/triggering.md).

Each wait branch seals a separate continuation. The continuation of the branch that fires tells the next
step which event occurred.

`MachineEventData.Data` is JSON. By default, a JSON primitive arrives at the machine as the matching CLR
value. A string arrives as a string and a boolean as a `bool`. A whole number arrives as a `long`, and a
number with a fraction as a `double`. An object or an array arrives at the machine as a `JsonElement`.

2. To give the transitions a type for pattern matching, override `EventDataConverter`.

## Branch on the result of a call

A machine selects its transition before it runs the actions of that transition. Thus the next state is
fixed before an action runs. When the next state depends on the result of work, make the work a
**call**. A call is an XState `invoke`. Its `onDone` transitions read the result.

1. In the chart, put an `invoke` on the state that does the work. Give `src` the name of the call.

2. Give `onDone` one transition for each result.

3. Put a guard on each transition except the last.

   The first transition whose guard passes wins. The last `onDone` transition must have no guard. The
   constructor of `StatechartStep` refuses an invoke whose last `onDone` transition has a guard. If no
   default transition exists and no guard accepts a result, the machine stays in the state. Nothing can
   move it.

4. If the chart has an error branch, give `onError` a transition for a business failure.

```json
"creatingUser": {
  "invoke": {
    "id": "createUser",
    "src": "createUser",
    "onDone": [
      { "guard": "refused", "target": "discarded" },
      { "guard": "noUser", "target": "unrecorded" },
      { "target": "creatingOrg", "actions": "rememberUser" }
    ],
    "onError": { "target": "failed" }
  }
}
```

5. Register the call with `StatechartCall.Of`, under the `src` name.

6. Give the type of the `services` that the Manager passes as the second type argument.

7. Register each guard.

   A guard reads the result from the `Output` of the `DoneActorEvent`.

```csharp
new MachineImplementations<JsonElement>()
    .ActorLogic("createUser", StatechartCall.Of<JsonElement, RegistrationComponents>(async (call, components, ct) =>
        await components.Identity.CreateUserAsync(call.Context.GetProperty("email").GetString()!)))
    .Guard("refused", args => Result(args.Event) == "refused")
    .Guard("noUser", args => Result(args.Event) == "no-user");

static string? Result(MachineEvent evt) => (evt as DoneActorEvent)?.Output as string;
```

If a call needs no component, use `StatechartCall.Of<TContext>`. This form has no services type.

When the machine settles in the state, the step does these operations:

1. It runs the call.
2. It gives the result to the machine.
3. The machine takes the matching `onDone` transition.
4. If the next state also invokes a call, that call runs next.

All of these operations occur in the same step, with no durable round trip.

A guard reads only the event and the context. Do no work in a guard. The library can evaluate a guard
more than one time.

The call receives a `CallArgs<TContext>`:

- `Context` is the context of the machine when the call starts.
- `Event` is the event that moved the machine into the state. After a raise, it is a `NamedEvent` with the
  payload of the raise.
- `Input` is the `input` of the invoke, as the chart declares it.
- `Id` is the `id` of the invoke.
- `InvocationKey` identifies this invocation in the instance. See
  [What one step runs, and what a retry runs again](#what-one-step-runs-and-what-a-retry-runs-again).

To run a call and stay in the state, give the invoke no `onDone`. For example, a waiting state can invoke
a call that sends a reminder.

### Report a business failure

1. Throw `StatechartCallFailedException` from the call. Give it a reason.

   The machine takes the `onError` transitions of the invoke.

2. To branch on the reason, read it in an `onError` guard:

```csharp
.Guard("blockedDomain", args =>
    ((ErrorActorEvent)args.Event).Error is StatechartCallFailedException { Reason: "blocked-domain" })
```

Only `StatechartCallFailedException` takes the error branch. Any other exception means that the attempt
is incomplete. The step fails. The runtime retries it. Thus a timeout or a refused connection causes a
retry of the work.

Give an `onError` to each invoke whose call can throw `StatechartCallFailedException`. If the invoke has
no `onError`, the step fails. The error names the invoke and the reason. The runtime then retries the
step. The call runs again.

### Keep a result for a later state

The result of a call stays in memory for the duration of the step. To use it in a later state, or after
a wait, store it in the context with an assign. A later call reads it from `CallArgs.Context`.

1. Add an action to the `onDone` transition in the chart, for example `"actions": "rememberUser"`.
2. Register the action as an `AssignAction` that returns the new context:

```csharp
.Action("rememberUser", new AssignAction<JsonElement>(args =>
    args.Context.With("userId", (args.Event as DoneActorEvent)?.Output)))
```

`With` is a member of `StatechartJson`. A `JsonElement` is immutable. Thus `With` returns a copy with the
property set. The snapshot carries the context. Thus the value survives each park.

> [!WARNING]
> Keep PII out of the `output` of each final state. The output of a final state goes to the journal in
> clear text. Store only the values that later states need in the context. The context is part of the
> snapshot. The snapshot is sealed, and crypto-shred covers it.

## Run asynchronous actions

Use an action for work whose result the chart does not branch on, for example a notification.

1. Register the action with `StatechartAction.Of`:

```csharp
.Action("sendWelcome", StatechartAction.Of<JsonElement, RegistrationComponents>((args, components, ct) =>
    components.Mail.SendWelcomeAsync(args.Context.GetProperty("email").GetString()!)))
```

The step awaits each action at its position among the effects of the transition. The next effect starts
after the action completes. If the action throws an exception, the step fails. The runtime retries the
step.

You can also register a synchronous action with `.Action(name, args => ...)`. A synchronous action must
not block on asynchronous work.

## What one step runs, and what a retry runs again

A step runs the machine from the event of the step until the machine waits or finishes. On the way, the
step runs each action and each call that the machine reaches. Thus one step can run a chain of calls.

- **Retry.** If any call or action in the chain fails, the whole step fails. The runtime retries the step
  from the last wait, under its retry policy. Thus the retry runs the calls before the failure again. Make
  each call and each action idempotent. After the last attempt, the instance parks with its key retained.
  [Step failure, retry, and poison](../reference/runtime-matrix.md#step-failure-retry-and-poison) gives
  the policy of each runtime. On Restate, a failed step retries with no limit.
- **Idempotency key.** `CallArgs.InvocationKey` is the id of the invoke and a counter from the snapshot. A
  retry of the step gets the same key. The next invocation of the same invoke gets a new key, for example
  on the next pass of a loop. The key is unique in one instance only. Put a business key in the seed
  input. Combine it with `InvocationKey` to make the idempotency key for the system that the call
  reaches. Give each invoke an `id` in the chart. A generated id changes when the state path changes.
- **Action keys.** An action has no idempotency key. If an action needs one, derive the key from the
  context. You can also make the work a call.
- **Length.** The whole chain is one step of the runtime. Keep each chain short enough for the step limits
  of your runtime.
- **Loops.** If calls lead back into each other with no wait between them, the step stops after
  `MaxTransitionsPerStep` transitions (default 1000) and throws. If a long chain is part of the design,
  raise the limit.
- **Cancellation.** A step operation has no `CancellationToken`. A Manager calls `AdvanceAsync` without
  one. Set a time limit in the code of each call, for example a timeout on the client that the call uses.
  If a host has a token, it can pass the token to `AdvanceAsync`. The step gives it to each call and each
  asynchronous action. A cancellation fails the step. The machine takes no error branch.
- **The machine `error` state.** The step throws. The runtime retries the step under the same policy.

## Loop a state on a timer

By default, a transition that targets its own state keeps that state entered. Thus the entry actions and
the `after` timers of the state start one time only, at the first entry. This is the XState v5 and v6
rule.

1. To make a timed loop, set `"reenter": true` on the `after` transition:

```json
"queued": {
  "entry": "release",
  "after": { "releaseWindow": { "target": "queued", "reenter": true } }
}
```

2. Register a named delay, such as `releaseWindow`, with the machine implementations:
   `.Delay("releaseWindow", TimeSpan.FromMinutes(5))`.

   A number of milliseconds in the chart needs no registration.

Each time the timer fires, the state exits and enters again. The entry action runs. The step arms a new
durable timer.

The constructor of `StatechartStep` refuses an `after` transition that targets its own state without
`"reenter": true`. Such a loop runs one time and then has no timer.

An event transition that targets its own state, such as `"on": { "nudge": "open" }`, passes the check. It
keeps the timers of the state in operation. Use it for an event that must not restart a deadline.

To run actions after a delay and stay in the state, give the `after` transition actions and no target.

## Many charts, one step

You can give each chart a separate contract and a separate binding. Each flow then has a separate flow
key. Thus each flow has a separate gateway, sealer, and authorization policy. Use this design when the
flows have different governance.

If many flows have the same governance, one component can serve all of them:

```csharp
var router = new StatechartRouter(new Dictionary<string, StatechartStep>
{
    ["approval"] = new(MachineConfig.FromJson(approvalJson), approvalOptions),
    ["refund"]   = new(MachineConfig.FromJson(refundJson),   refundOptions),
});

// the one step component, with no per-chart code in it
public Task<WorkflowAction> Run(MachineStep step, MachineEventData? data = null) =>
    router.AdvanceAsync(step, data, new MembershipComponents(identity, mail));
```

Register each chart under its machine id. The machine id is the `id` at the top of the chart. If the key
and the machine id are different, the router refuses the chart.

The routing key is the machine id in the snapshot. Each chart writes its machine id in each snapshot.
Thus the router needs only the snapshot to route. Start an instance with
`router.Seed("approval", input)`.

If a snapshot names a chart that the host does not serve, the router refuses the snapshot. The error
message lists the charts that the host serves. Thus, if you remove a chart from a deployment, its
instances park with a clear error. An instance goes only to the chart that it names.

The router has one flow key. One binding gives one gateway and one authorization policy for all of its
charts.

## How the machine maps onto a flow

| The machine | The flow |
|---|---|
| final state (`done`) | `Complete`, with the output of the machine **as JSON** |
| `error` state | the step throws. The runtime retries the step. After the last attempt, it parks the instance with its key retained. |
| active, with declared events | `WaitForEvent`, one branch for each declared event |
| `after(...)` delayed transition | the durable `Timeout` of the wait. The timeout has no name. Its sealed continuation gives the machine the timer event `xstate.timer.<timer name>`. If more than one timer is pending, the wait arms the soonest one. |
| active, with no declared event and no pending timer | the step throws. Nothing can move the machine. |
| `invoke` of a `StatechartCall` | the call runs in the step. Its result moves the machine in the same step. |
| immediate raise | the machine continues in the same step, with no durable round trip |
| entry, exit, and transition actions | run inside the step, under its retry and idempotency |

### The result is JSON

The output of a chart is the JSON that the chart declares. A chart has no CLR output type. An
allow-listed serializer writes an untyped value in the result slot only when it gets the type by name.
Thus a flow with a Statechart completes with the output of its machine serialized as JSON. The consumer
deserializes it. The same rule applies to a machine built in C#.

### Timer deadlines

The step DTO carries the deadline of each timer. A snapshot records only the *declared delay* of a timer.
With the delay alone, an unrelated event that resumes the flow re-arms the timer from its full delay. A
caller can then delay an SLA forever with repeated events. Thus the deadline travels on the step DTO, and
the durable timer arms with the time that remains. The step does this calculation outside the replay path
of each runtime. The runtime journals the resulting delay one time, with the action of the step.

### A StatechartStep is stateless between steps

A `StatechartStep` keeps only what it was composed with: the machine, the versions, and the options. It
keeps no per-instance state. Thus a node collects nothing as instances go through it. Each step releases
what it builds, through `ReleaseContext`. Release is most important for SCXML. Each SCXML step builds a
JavaScript engine. After the step returns, nothing reads that engine.

### A wait on a timer only

A wait needs at least one branch. A timer of the portable flow has a duration and no name. If a machine
waits only on an `after(...)` transition, the step gives the wait an event branch with the name
`xstate.timer.<timer name>`. The timer name comes from the XState timer key:

- A timer with an explicit id uses that id.
- An id-less delayed raise uses `seq.<n>`, the sequence number that the machine gives it.
- A built-in `after(...)` or timeout timer uses its event type and a short hash of its key, for example
  `xstate.after.3f2a9c1b`. The hash comes from the structure of the chart only.
 This branch is a usual event branch. The runtime journals its name in clear
text, and the PII guard checks it, the same as other branch names. A caller who knows the name can raise
it and fire the timer early.

To let only the timer move the flow, declare a resumable event that no state of the chart handles. The wait
then uses that event as its branch. The timer is the timeout of the wait. A raise of that event leaves the
machine in its state. The flow then waits again with the same deadline.

> [!CAUTION]
> On Restate, do not raise the guard event. A Restate promise resolves one time for each name in a
> generation. After a raise, each later wait on the same name resumes at once, and the flow loops. The same
> occurs for each chart that waits two times on one event name in a generation.

### Refused effects

The portable flow has no actor runtime, by design. These effects need an actor runtime:

- invoke or spawn a child machine
- send to a different actor
- emit to subscribers

The constructor of `StatechartStep` refuses an invoke whose source is not a `StatechartCall`. When the
step reaches one of the other effects, it throws an error that names the effect. Use a `StatechartCall`
for work. Use workflow events for messages from outside.

## Change a chart while instances run

Each snapshot carries the id and the version of the chart that wrote it.

1. Register each version that can still be in storage.
2. Set the version at which new instances start:

```csharp
var chart = new StatechartStep(MachineVersions.Create(v1, v2), current: "2.0.0", options);
```

If an instance parked under v1, it resumes on v1 and completes on v1. This policy is pin-and-drain. The
remainder of the framework uses the same policy for a changed flow. An instance runs to its end on the
build that it started on. New instances start on the current version.

3. Keep a superseded version registered until its instances drain.

If you remove a version too early, its instances fail with a clear error on restore. They park with their
keys retained. Register the version again to recover them. The framework keeps these instances and reads
their state correctly.

## Upgrade from an earlier version of this package

### Upgrade to XState 0.1.0-beta.1

This version references `XState` `0.1.0-beta.1` from nuget.org. The timer ledger of a persisted snapshot
changed shape in that release, and XState refuses a snapshot in the earlier shape. A Statechart instance
that parked under the earlier version of this package cannot resume after the upgrade.

1. Stop new starts of Statechart flows on the earlier version.
2. Let each Statechart instance in flight complete, or terminate it.
3. Upgrade.

The other flows of the host are not affected.

### Upgrade to the asynchronous API

This version changes the API of `StatechartStep` and `StatechartRouter`:

1. Replace `Advance(step, data)` with `AdvanceAsync(step, data)`.
2. Return the task of `AdvanceAsync` from the step operation.
3. Remove `Task.FromResult`.
4. Move work that ran in `Seed` out of the code that starts the instance.

   `Seed` now runs nothing. The first governed step runs the initial entry actions.

5. If your machine has a typed context and a non-primitive start input, set `InputConverter`.
6. Replace each action that blocks on asynchronous work with `StatechartAction.Of`.
7. Move each component that the chart captured at load to the constructor of the Manager.
8. Pass the components to `AdvanceAsync` as `services`.
9. Fix each problem that the constructor reports.

   If a chart invokes a child machine, it now fails when you create the `StatechartStep`. In the earlier
   version, it failed at the first step.

Instances in flight continue across this API change. A seed step from the earlier version holds the
initial snapshot. The first step resumes it as before.

## Supported runtimes

A Statechart is a step component. The runtimes see the step component and never the machine. Thus a
Statechart runs on each runtime that supports the portable flow, with no adapter change. The behavior on
each runtime is the behavior of the portable flow on that runtime:

- **Temporal, Durable Task, InProc**: the standard behavior of the portable flow.
- **Elsa**: portable durable timers need a resumer that the consumer drives. Until you wire one, a machine
  parked on an `after(...)` transition waits with no limit. For a machine that uses many timers, we
  recommend that you use Temporal.
- **Restate**: a durable promise is write-once for each event name in each generation. A Statechart flow
  never takes a `Loop`. Thus the whole life of the flow is one generation, and each event name can resume
  a Statechart flow one time only. For a chart that the same event can resume more than one time, use a
  different runtime. An example is a resend button.
- **Camunda 8 / Zeebe**: native BPMN only. The BPMN graph is the flow on that runtime. Thus a step
  component with a machine cannot run on it.

[The runtime matrix](../reference/runtime-matrix.md) gives the full comparison.

## A runnable example

[`examples/Statechart`](../../examples/Statechart/README.md) shows all of this from start to end. It needs
no runtime server. It contains:

- an embedded chart
- a call to an Engine whose result chooses the next state
- asynchronous notification actions
- a raise that carries data
- a timer of the chart that escalates a flow
- the crypto-shred at termination

Run it with `dotnet run --project examples/Statechart`.

## See also

- [Reference: statecharts](../reference/statecharts.md) lists each type, member, and default.
- [Write a step component](write-a-step-component.md) describes the contract shape that a Statechart uses.
- [`WorkflowAction`](../reference/workflow-action.md) describes what the mapping produces, with event data.
