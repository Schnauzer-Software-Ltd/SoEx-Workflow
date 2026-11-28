> [!IMPORTANT]
> This file was LLM generated and is pending editing by the project maintainer.

# Host: InProc · portable flow

InProc is the runtime that SoEx supplies. It always uses the portable flow. It needs no external backend
and no Docker. The host is a web control panel on port 5001. It runs until you stop it. You operate each
flow from the browser, one event at a time. The panel has cards for these flows:

- **A Onboarding**: `LookupUser → CreateAccount → wait("account-verified") → ReserveSubscription →
  SendInvite → wait("invite-accepted") → AssignSubscription → Complete`. If the user exists already,
  `LookupUser` goes directly to `ReserveSubscription`. Each wait declares its continuation (`OnEvent`).
  The event that a button raises carries no step. The driver keeps the wait in memory. When the event
  arrives, the driver seals the continuation and runs it. The first reservation in a host process is
  `res-1`. To send the events, use the **Account verified** and **Invite accepted** buttons.
- **B Subscription**: `Charge` succeeds → continue-as-new into the next period (`Loop`) → `Complete`
  after the configured renewal periods. A declined charge starts dunning: a wait for `payment-updated` or
  `cancel-requested`, with the backoff as its timeout. At the timeout, the flow tries the charge again.
  After the last dunning attempt, the flow cancels. To see
  dunning, push **Force decline (period 1)** before **Start renewal**.
- **D Erasure**: the **Forget subject** button sends an erasure request for the subject. The host admits
  the request and drains it at once. The drain uses `ErasureCoordinator`. For each in-flight instance of
  the subject, the drain forces a termination. The termination shreds the key and prunes the index.

C Offboarding is a parallel revocation fan-out. The portable flow is sequential. It cannot express a
fan-out. Thus offboarding is native-only, and the hosts for the native flow run it. On this host, the
offboarding card shows as disabled, with a note.

## Run

1. Start the host:

```bash
dotnet run --project examples/PiiMaker/Hosts/InProc/PiiMaker.Host.InProc.csproj
```

To use a different port, add it after `--`, for example `-- 5011`.

2. Open the address of the panel in a browser. The host prints the address:

```
PiiMaker InProc control panel → http://localhost:5001
```

When a flow completes or is erased, the panel shows its instance as "shredded".

## What it shows

- **Wiring** (`Program.cs` and `PiiMaker.Hosting.MembershipSystem.Compose`): the shared composition hosts
  a `WorkflowBinding<I>`. It resolves the endpoint and the serializer one time. Each flow then builds a
  `GovernedStep` bound to its operation by name. One Membership entrypoint with many operations makes this
  possible. The wiring follows the
  [governed-core wiring](../../../../docs/reference/governed-core.md#the-wiring-sequence).
- **Governance in each flow**: the subject is in the sealed seed. The results and the event names contain
  no PII. At termination, the framework crypto-shreds the key and prunes the subject index. PII that the
  system must retain goes out in `OnRetaining`. The Manager gets this PII for each instance from the
  subject index, through the Workflow utility. The flow never returns it.
