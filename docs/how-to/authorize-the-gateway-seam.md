> [!IMPORTANT]
> This file was LLM generated and is pending editing by the project maintainer.

# How to authorize the gateway seam

Each start and each raise goes through the trigger gateway. See
[Trigger flows from outside](trigger-flows-from-outside.md). This guide shows how to enforce
authorization at the gateway. It also shows how to make instance ids unguessable. For the design, see
[The triggering seam](../explanation/the-triggering-seam.md).

## Enforce authorization at the gateway

You write the authorization rules in an `IGatewayAuthorizer`. Before the gateway starts a flow or raises
an event, it calls your authorizer. If the authorizer throws, the gateway rejects the operation.

1. Write a class that implements `IGatewayAuthorizer`.
2. In `AuthorizeStartAsync` and `AuthorizeRaiseEventAsync`, throw if the caller has no authorization.
3. Pass an instance of the class to the gateway constructor.

```csharp
sealed class TokenAuthorizer(Func<string> currentToken) : IGatewayAuthorizer
{
    public Task AuthorizeStartAsync(string instanceId) => Require();
    public Task AuthorizeRaiseEventAsync(string instanceId, string eventName) => Require();
    Task Require() => IsValid(currentToken()) ? Task.CompletedTask
        : throw new UnauthorizedAccessException("gateway operation not authorized");
}

// pass it to any gateway ctor; omit it (the default) to allow everything, as before
var gateway = new InProcWorkflowGateway<IOnboardManager>(step, termination, new TokenAuthorizer(AmbientToken));
```

Each adapter then authorizes in one place. A throw rejects the operation before the gateway calls the
runtime. If you supply no authorizer, the gateway allows all operations.

> [!CAUTION]
> Keep access control at your ingress. The authorizer runs in the gateway process. Your network edge
> needs a separate access control. The authorizer is one layer of defense in depth.

## Make instance ids unguessable

`DeterministicInstanceId.For` returns an unsalted hash of the identity, truncated to 128 bits. The start
side and the continue side derive the same id from the identity alone. Any caller
with a candidate org and email can also derive the id again. Thus a person can confirm a guess. The
unkeyed id is confirmable and is not a secret.

To make the id unguessable for a person who knows the identity, derive the id with a shared secret
(HMAC-SHA256).

1. Give the shared HMAC key to each caller.
2. Call `DeterministicInstanceId.Keyed` with the secret, the flow prefix, and the identity.

```csharp
ReadOnlySpan<byte> secret = sharedSecretBytes;   // the shared HMAC key, distributed to every caller
string id = DeterministicInstanceId.Keyed(secret, "onboard", orgId, email);
// deterministic for callers holding the secret; not derivable or confirmable without it
```

Each start side and continue side that holds the secret derives the same keyed id. Each caller must hold
the secret. If you cannot give the secret to each caller, use the unkeyed `For`.

## What the framework protects with cryptography

The framework seals the data of each raise with the per-instance key. The seal binds the instance id as
associated data (AAD). If a payload is forged or comes from a different instance, decryption fails. This
protection is cryptography. It is separate from access control.

A bare event is an event with no payload. Thus it carries no cryptographic proof. Keep authorization in
front of bare events.

## Reference

- [Triggering reference](../reference/triggering.md): `IGatewayAuthorizer`, `DeterministicInstanceId`.
- [The triggering seam](../explanation/the-triggering-seam.md): confirmable ids and keyed ids, the AAD
  bind.
