using Elsa.Common.Models;
using Elsa.Workflows;
using Elsa.Workflows.Management;
using Elsa.Workflows.Management.Entities;
using Elsa.Workflows.Management.Filters;
using Elsa.Workflows.Models;
using Elsa.Workflows.Runtime;
using Elsa.Workflows.Runtime.Filters;
using Elsa.Workflows.Runtime.Messages;
using Elsa.Workflows.Runtime.Options;
using Microsoft.Extensions.DependencyInjection;
using ElsaRuntime = Elsa.Workflows.Runtime.IWorkflowRuntime;

namespace SoEx.Workflow.Runtime.Elsa;

/// <summary>
/// The <see cref="IWorkflowGateway"/> over an Elsa host's registered-definition durable
/// path — the externally-triggerable mode (the in-host loop in <see cref="ElsaWorkflowHost"/>
/// stays for self-driving fixtures). Start creates-and-runs the registered definition with the
/// logical instance id as the Elsa <b>correlation id</b> (the id governance is anchored on);
/// the run executes in-process until it parks on a bookmark. Raise finds the parked instance by
/// correlation, resolves the event payload against the bookmark (an empty raise resumes into
/// the journaled OnEvent step via <see cref="ElsaEventPayload"/>) and resumes that bookmark.
/// </summary>
public sealed class ElsaWorkflowGateway(
    IServiceProvider services, string workflowDefinitionId, IGatewayAuthorizer? authorizer = null,
    IIdempotencyStore? idempotency = null, GatewaySealGuard? guard = null) : IWorkflowGateway
{
    public async Task StartAsync(string instanceId, byte[] sealedSeed)
    {
        if (authorizer is not null)
        {
            await authorizer.AuthorizeStartAsync(instanceId);
        }

        guard?.RequireSealed(sealedSeed, "the start seed");

        // Elsa maps the logical id to a CorrelationId and mints its own instance id per create, so it does not
        // dedupe on our id — a duplicate would spawn a second instance sharing the correlation (and confuse the
        // raise-side lookup). Detect a RUNNING correlated instance up front and reject it, so the same
        // already-exists signal reaches the caller here as on the engines that enforce it natively. A finished
        // instance does not count: its id may start a new generation, as on InProc.
        //
        // The check and the create run under a lock on the id, so two concurrent starts cannot both pass the
        // check. The lock comes from Elsa's IDistributedLockProvider: it reaches as far as the provider the host
        // registers (Elsa's default is a file lock, so one machine). With no provider, an in-process lock.
        await using IAsyncDisposable startLock = await StartLock.AcquireAsync(services, instanceId);

        if (await RunningAsync(instanceId) is { Count: > 0 })
        {
            throw new WorkflowInstanceAlreadyExistsException(instanceId);
        }

        var client = await services.GetRequiredService<ElsaRuntime>().CreateClientAsync();
        await client.CreateAndRunInstanceAsync(new CreateAndRunWorkflowInstanceRequest
        {
            WorkflowDefinitionHandle = WorkflowDefinitionHandle.ByDefinitionId(workflowDefinitionId, VersionOptions.Latest),
            CorrelationId = instanceId,
            Input = new Dictionary<string, object> { ["seed"] = Convert.ToBase64String(sealedSeed) },
        });
    }

    // The correlated instances that have not finished (Running covers suspended ones: Suspended is a sub-status).
    private async Task<List<WorkflowInstance>> RunningAsync(string instanceId) =>
        [.. await services.GetRequiredService<IWorkflowInstanceStore>().FindManyAsync(
            new WorkflowInstanceFilter { CorrelationId = instanceId, WorkflowStatus = WorkflowStatus.Running })];

    public async Task RaiseEventAsync(string instanceId, string eventName, byte[]? sealedPayload = null, string? raiseId = null)
    {
        if (authorizer is not null)
        {
            await authorizer.AuthorizeRaiseEventAsync(instanceId, eventName);
        }

        guard?.RequireSealed(sealedPayload, "the raise payload");
        guard?.GuardRaiseId(instanceId, raiseId);

        // Finds the parked instance by correlation, resolves the payload against the bookmark, resumes it.
        async Task<byte[]> ResumeOnce()
        {
            // Only a running instance can take the raise. An id whose earlier generation finished keeps that
            // finished instance in the store, so a lookup that ignored the status could pick it up.
            List<WorkflowInstance> running = await RunningAsync(instanceId);
            WorkflowInstance instance = running.Count switch
            {
                0 => throw new InvalidOperationException($"no running Elsa workflow instance is correlated to '{instanceId}'"),
                1 => running[0],
                _ => throw new InvalidOperationException(
                    $"{running.Count} running Elsa workflow instances are correlated to '{instanceId}'; the raise cannot choose one. " +
                    "Terminate the extra instances."),
            };

            Bookmark bookmark = instance.WorkflowState.Bookmarks.FirstOrDefault(b => b.Name == eventName)
                ?? throw new InvalidOperationException($"instance '{instanceId}' is not waiting on '{eventName}'");

            ElsaResume resume = ElsaEventPayload.Resolve(bookmark, sealedPayload ?? []);
            var resumed = await services.GetRequiredService<IWorkflowResumer>().ResumeAsync(
                new BookmarkFilter { WorkflowInstanceId = instance.Id, Name = eventName },
                new ResumeBookmarkOptions
                {
                    Input = new Dictionary<string, object>
                    {
                        [WorkflowDriverActivity.PayloadInput] = Convert.ToBase64String(resume.Payload),
                        [WorkflowDriverActivity.EventDataInput] = Convert.ToBase64String(resume.EventData),
                    },
                },
                default);

            // The check above reads the bookmark from the instance's saved state, but the resumer queries the
            // bookmark store, a separate store that can lag the instance store (for example an eventually
            // consistent index). When the resumer finds no bookmark it resumes nothing and does not throw. Throw
            // here so the caller sees the failure and can retry. Inside ApplyOnceAsync, the throw also leaves no
            // record, so a retry with the same raise id resumes again and is not deduped.
            if (!resumed.Any())
            {
                throw new WorkflowRaiseNotDeliveredException(instanceId, eventName);
            }

            return [];
        }

        // Idempotent raise: the gateway drives consumer-authored definitions, so there is no in-flow place to
        // record handled ids (unlike the replay-based drivers). Instead, route the resume through the wired
        // IIdempotencyStore keyed by the raise id — a re-raise returns the recorded result without re-resuming,
        // so the continuation fires once. Durable across restarts iff the store is. With no store wired the id
        // is rejected (louder than silently ignoring it). The "__raise:" prefix keeps these keys disjoint from
        // step idempotency keys.
        if (raiseId is not null && idempotency is not null)
        {
            await idempotency.ApplyOnceAsync(new IdempotencyKey(instanceId, "__raise:" + raiseId, 0), ResumeOnce);
            return;
        }

        RaiseIdNotSupported.ThrowIfSet(raiseId, "Elsa");
        await ResumeOnce();
    }
}
