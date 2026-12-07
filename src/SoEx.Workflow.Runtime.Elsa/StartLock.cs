using System.Collections.Concurrent;
using Medallion.Threading;
using Microsoft.Extensions.DependencyInjection;

namespace SoEx.Workflow.Runtime.Elsa;

/// <summary>
/// The lock that serialises the gateway's check-then-create for one instance id. Elsa's own
/// <see cref="IDistributedLockProvider"/> when the host registers one (Elsa does by default), otherwise a lock
/// in this process.
/// </summary>
internal static class StartLock
{
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> Local = new();

    public static async Task<IAsyncDisposable> AcquireAsync(IServiceProvider services, string instanceId)
    {
        string name = "soex-workflow-start:" + instanceId;
        if (services.GetService<IDistributedLockProvider>() is { } provider)
        {
            return await provider.AcquireLockAsync(name);
        }

        SemaphoreSlim gate = Local.GetOrAdd(name, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync();
        return new Release(gate);
    }

    private sealed class Release(SemaphoreSlim gate) : IAsyncDisposable
    {
        public ValueTask DisposeAsync()
        {
            gate.Release();
            return ValueTask.CompletedTask;
        }
    }
}
