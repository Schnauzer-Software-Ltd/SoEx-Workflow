> [!IMPORTANT]
> This file was LLM generated and is pending editing by the project maintainer.

# Multi-manager example: two Managers, one workflow utility, one runtime

In this example, several business Managers share one `WorkflowUtility` on one runtime. A "forget subject
S" request goes to crypto-shred through the Manager that owns each instance. Each Manager has a separate
erasure contract.

```
dotnet run --project examples/MultiManager
```

## What it demonstrates

- **Multi-manager routing.** Two Managers (Onboarding and Billing) share the stores of one utility. The
  utility finds the owner Manager of each instance from the prefix of the instance id
  (`ErasureRouting.ByPrefix`). It then runs the erasure through the `IErasureEvent` of that Manager. Thus
  each Manager handles only the instances that it owns.
- **An asynchronous, durable entry point.** `RequestEraseAsync` accepts the erasure request and returns
  immediately. A later `DrainEraseRequestsAsync` pass runs the erasure. The caller continues before the
  shred. The shred has a statutory deadline. It has no synchronous service level.
- **A synchronous shred core.** The request boundary is asynchronous. The shred itself is one synchronous
  call into the owner Manager. Thus the order "confirm the retained data, then destroy" stays correct.
  For this reason, the utility calls the Manager directly, with no queue between them. See
  [Why the sequence runs synchronously](../../docs/explanation/crypto-shred-and-erasure.md#the-sequence-is-one-synchronous-call).
- **Crypto-shred.** Before the shred, you can read the payload of each instance. After the shred, the
  payload is unrecoverable.

## How it is wired

The demo composes the governed core by hand, with no SoEx host setup. Thus the demo shows only the routing.
It has these parts:

- One `InMemoryInstanceKeyStore`, one `InMemorySubjectIndex`, and one `InMemoryPendingErasureRequests`.
  Both Managers share them. There is one utility and one set of stores.
- A `WorkflowUtility` built with `resolveErasureFor: ErasureRouting.ByPrefix(...)`. This map connects the
  flow prefix of each Manager to its erasure contract. The utility also has the `pending` intake store for
  the entry point.

## In a real system

The default shape is one utility for each Manager. Use a shared utility only if all the Managers are in
one trust boundary. See
[Share one utility between Managers](../../docs/reference/erasure-api.md#share-one-utility-between-managers-advanced).

If you share a utility, each Manager is a separate SoEx subsystem. Each Manager has these parts:

- an entrypoint
- a gateway
- a `GovernedTermination` over the shared stores
- its own erasure contract. The contract inherits `IErasureEvent` in the namespace of the Manager.

The SoEx host declares each erasure contract as an endpoint of its Manager and as a system client. Each
flow declares the contract of its Manager with `WorkflowSeam.Connect<TErasure>`. This example uses
contract objects in one process instead of SoEx proxies, so it gives the utility a router instead. By design, the natural completion path is
already separate for each Manager. Only the erase and sweep fan-out of the utility needs the routing that
this example shows. A request starts that fan-out.
