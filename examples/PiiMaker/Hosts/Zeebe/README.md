> [!IMPORTANT]
> This file was LLM generated and is pending editing by the project maintainer.

# Host: onboarding · Camunda 8 / Zeebe · native BPMN

Camunda 8 / Zeebe supports the native flow only. The flow is a BPMN graph
(`bpmn/membership-onboard.bpmn`) that you draw in a visual editor. The host deploys it to the broker at
startup. The broker owns the flow. This process is the .NET job worker. It is also a web control panel on
port 5006. It runs until you stop it. The panel operates onboarding (A) and the erasure sweep (D).

- **A Onboarding**: a native BPMN flow.
  - Each `soex-onboard-step` service task runs one governed `Onboard` step. The task headers hold the
    kind and the sequence.
  - A correlated message resumes the `invite-accepted` message-catch.
  - At completion, a process end execution-listener job (`soex-terminal`) runs the crypto-shred
    termination.
- **D Erasure**: the **Forget subject** button sends an erasure request for the subject. The host admits
  the request and drains it at once.

In this example, the broker journals only the sealed seed (ciphertext) and the instance id. The instance
id contains no PII. You can see these values in Operate. This result comes from the variables of this
flow. The adapter does not enforce it.

The other hosts demonstrate subscription and offboarding. The Zeebe host runs the onboarding flow because
this flow uses the BPMN shape of service task, message-catch, and end-listener.

## Requirement: Camunda 8 Run

This host needs Camunda 8 Run (gateway `127.0.0.1:26500`, Operate `:8090`). If the host cannot reach the
gateway, it prints a message and stops.

To run the host, do these steps:

1. Start Camunda 8 Run: `./c8run start -port 8090`.
   You can also run `examples/dev/piimaker.sh --runtime zeebe`. This script runs Camunda 8 and
   Elasticsearch in Docker containers, with the same ports, and then starts the host.
2. Start the host:

```bash
dotnet run --project examples/PiiMaker/Hosts/Zeebe/PiiMaker.Host.Zeebe.csproj
```

3. Open the address of the panel in a browser. The host prints the address:

```
PiiMaker Zeebe (Camunda 8) control panel → http://localhost:5006  (gateway 127.0.0.1:26500, Operate http://localhost:8090)
```

The page opens with this host (`:5006`) selected.

The gateway is on loopback. Thus the example connects with the plaintext `ZeebeWorkflowHost.Connect`. For
a gateway on a network, use `ZeebeWorkflowHost.ConnectSecure` (TLS, optional access token).
