> [!IMPORTANT]
> This file was LLM generated and is pending editing by the project maintainer.

# Host: Onboarding · Elsa · native flow · durable (SQLite)

This host runs onboarding (A) on a durable Elsa host, with the native consumption model. The consumer
writes the flow in the model of Elsa: a registered workflow of activities and a bookmark wait. Each step
is a governed call to the native operation (`Onboard`) of the Membership entrypoint.

Elsa is an in-process engine. A persistence provider makes it durable. This host persists the position of
the workflow to a SQLite store (EF Core). The Temporal host is the server equivalent.

The host is a web control panel on port 5005. It runs onboarding (A) and the erasure sweep (D). To show
durability by hand from the panel, do these steps:

1. Push **Start onboarding**.
   The flow runs `lookup → reserve → invite` and parks on the `invite-accepted` bookmark. Elsa persists
   the bookmark to SQLite. This flow has no `account-verified` wait.
2. Push **Restart host** on the Durability card.
   The host disposes the Elsa provider. It builds a new provider over the same SQLite database.
3. Push **Invite accepted**.
   The flow resumes on the new provider and runs to completion.

## Run

The host keeps SQLite as a file in the temporary folder (`$TMPDIR`, or `/tmp` when it is not set). Thus it needs no Docker.

1. Start the host:

```bash
dotnet run --project examples/PiiMaker/Hosts/Elsa/PiiMaker.Host.Elsa.csproj
```

2. Open the address of the panel in a browser. The host prints the address and the path of the SQLite
   file:

```
PiiMaker Elsa control panel → http://localhost:5005  (durable SQLite: <temp folder>/piimaker-elsa-<guid>.db)
```

Each start of the host process makes a new SQLite file with a new name. When the process stops, it
deletes that file. Thus a flow continues across **Restart host**. A stop and a new start of the process
ends the flow.

## What it shows

- **Durable native flow**: `MembershipOnboardWorkflow` is a registered Elsa workflow. A new provider
  builds the identical definition again and resumes the persisted bookmark. The activities hold no
  references to live objects. They resolve `GovernedStep`/`GovernedTermination` from DI. The first step
  reads the sealed seed from the workflow input and keeps it in a workflow variable in workflow storage.
  The steps after a resume read the seed from that variable. Thus a rehydrated instance works.
- **The sealed seed through the flow**: the framework seals the subject into the seed one time. The flow
  passes only that ciphertext, in the workflow input and the workflow variable. Each activity gets the subject back through the
  framework. Governance uses the correlation id under which the framework sealed the seed.
- **Durability across a restart**: SQLite holds the position of the Elsa workflow. The store of
  per-instance keys is the shared durable governance. **Restart host** replaces only the Elsa provider.
  Thus the key store and the subject index stay in the same process. By default, the key store is in
  memory. In production, it is a DB or HSM store. Crypto-shred and the index prune occur at the
  termination on the new provider.
