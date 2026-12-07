> [!IMPORTANT]
> This file was LLM generated and is pending editing by the project maintainer.

# Choose a message serializer

SoEx has several message serializers. A governed flow runs on each of them. The serializers are of two
kinds:

- A binding serializer binds each value to its declared type. It writes a type marker only where the
  declared type does not identify the value: a slot of type `object`, or a base type that has declared
  variants. It reads a marker only if the marker names a declared known type. Thus you must declare these
  types at startup. The stock `DefaultPipeline` selects System.Text.Json (`JsonMessageSerializer`), a
  binding serializer. BoundJson (`BoundJsonMessageSerializer`) is also a binding serializer.
- The open serializer is the Newtonsoft `OpenJsonMessageSerializer`. It writes the .NET type name beside
  each object value. When it reads, it constructs the type that the marker names. It needs no declared
  types.

## Declare the known types

A binding serializer binds a value to its declared type. In three places of a governed flow, the declared
type is `object`:

- The ambient context bag. On each governed step, it carries the `SubjectContext` entry as a dictionary
  value. This entry holds the subjects of the instance.
- The portable `WorkflowAction`. Its members `Complete.Result`, `RaiseIntoNext.NextStep`,
  `Loop.CarryState`, `WaitForEvent.OnTimeout` and `EventBranch.OnEvent` hold your step DTOs.
- The business result of a native step. The runtime journals this result in clear text
  (`clearJournalResult: true`). Before that, the governed step writes the result as an `object` to look for
  subjects in it. Declare the result type, for example a `StepReceipt` record, or the first native step
  fails.

`WorkflowKnownTypes.Framework` holds the framework types for these places: `SubjectContext`,
`EventBranch`, and each `WorkflowAction` variant. Your step DTOs are the other part. Only your code knows
them. You declare them.

If your step operation declares an event-data argument, that argument uses the same envelope slot rule as
the step DTO. Register each variant of a closed-hierarchy event type, as for a step hierarchy.

A closed hierarchy has one base type declared on the operation and one variant for each step kind. The
variant is the type that travels on the wire.

1. Start a `KnownTypes` list with `WorkflowKnownTypes.Framework`.
2. Add each concrete variant of each closed-hierarchy step DTO.
3. Pass the known types to `builder.SoEx`.

```csharp
var knownTypes = new KnownTypes([
    .. WorkflowKnownTypes.Framework,
    typeof(OnboardStep.Lookup),
    typeof(OnboardStep.Invite),
    typeof(OnboardStep.Assign),
    typeof(OnboardStep.Release),
]);

builder.SoEx(topology, knownTypes);
```

4. Declare the same known types on each host that takes part in a flow.

This includes a worker that you deploy separately from the caller.

If the writing host does not declare a type, the first step that needs the type fails. The error message
names the type.

> [!WARNING]
> Declare each known type on each reading host. If a host reads an ambient-context entry of an undeclared
> type, the host drops the entry and continues. The `SubjectContext` entry can then disappear with no
> error.

## Select a different serializer

The pipeline names the serializer. The `MessageSerializer` property of `DefaultPipeline` selects it.

1. Set `MessageSerializer` on a new `DefaultPipeline`.

```csharp
using SoEx.Hosting.Default;
using SoEx.Hosting.Serializers.NewtonsoftJson;
using SoEx.Topology.Pipeline;

var pipeline = new DefaultPipeline { MessageSerializer = new PipelineSerializer<OpenJsonMessageSerializer>() };
```

2. Give the pipeline to SoEx. The method depends on the type of your topology:

   - For a `Topology.System`, set the pipeline as `Defaults` on the system. Then call
     `builder.SoEx(system, knownTypes)`.
   - For a `Topology.Host`, pass the pipeline as the third argument:
     `builder.SoEx(host, knownTypes, pipeline)`.

The open serializer needs no known types. BoundJson needs the known types, as in
[Declare the known types](#declare-the-known-types).

## Name the contract when you seal outside the governed step

`GovernedStep<I>` knows the entrypoint contract. It reads and writes each envelope against that contract.
A `WorkflowSealer` that you create knows the contract only when you give it.

1. Pass the contract to the `WorkflowSealer` constructor as `contract`.

```csharp
var sealer = new WorkflowSealer(keys, serializer, nameof(IOnboardManager.Run), contract: typeof(IOnboardManager));
```

The endpoint reads each step envelope against the contract. The seal must write the envelope against the
same contract. The open serializer ignores the `contract` argument. For this reason, the argument is
optional.

> [!CAUTION]
> Pass `contract` when you use a binding serializer, including the stock one. If you omit it, the seal and
> the endpoint name the step DTO on the wire differently. A concrete DTO still reads correctly. A closed
> hierarchy fails. Closed hierarchies are the most likely flows in production.

`GatewaySealGuard` takes the same optional `contract` argument. The guard checks only that the bytes do not
parse as a plaintext envelope. A gateway usually serves several flows. Thus the guard usually needs no contract.

## Type markers on the wire

Each serializer writes different type data:

| Serializer | What it writes | What it constructs when it reads |
|---|---|---|
| System.Text.Json (`JsonMessageSerializer`) | A declared concrete type: no marker. An `object` slot or a base type with declared variants: a marker that names the type. | Only a declared known type. An unknown marker fails. |
| BoundJson (`BoundJsonMessageSerializer`) | A marker only where the value type is different from the declared type. | Only a declared known type. An unknown marker fails. |
| Open (`OpenJsonMessageSerializer`) | The .NET type name of each object value. | The type that the marker names. |

With the open serializer, the data on the wire controls which type the reader constructs. Thus the seal is
the security boundary. The framework reads a step envelope only after it decrypts the envelope under the
instance key.

> [!CAUTION]
> `GatewaySealGuard.RequireSealed` is an exception. It parses the bytes from the gateway caller before any
> decryption, to find a plaintext envelope. With the open serializer, these caller bytes can name a type to
> construct. Authorize each gateway caller before the guard runs. See
> [Authorize the gateway seam](authorize-the-gateway-seam.md).

## Event data of a value type

A step can declare its event-data parameter as a value type, for example `int?`, `Guid?`, `decimal?` or an
enum. The governed step reads the raised data as the declared type on each serializer. The open serializer
writes these values without a type marker, so without this read an `int` arrives as a `long` and the step
parks.

> [!CAUTION]
> Do not declare event data as `DateTimeOffset` with the open serializer. The SoEx endpoint pipeline reads
> the value back as `DateTime` and the step call fails. Send the value as a string or in a record. The
> System.Text.Json serializer reads `DateTimeOffset` correctly.

## See also

- [The governed core](../reference/governed-core.md) gives the wiring sequence for this configuration.
- [`WorkflowAction`](../reference/workflow-action.md) describes the members of type `object` in the
  portable model.
