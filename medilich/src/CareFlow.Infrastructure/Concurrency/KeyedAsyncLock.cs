using System.Collections.Concurrent;

namespace CareFlow.Infrastructure.Concurrency;

/// <summary>
/// Deadlock-free multi-key async lock acquiring semaphores strictly in canonical Ordinal order.
/// Pairs with SQL Server UPDLOCK/HOLDLOCK and EF Core ConcurrencyStamp for strict zero-conflict writes.
/// </summary>
public sealed class KeyedAsyncLock
{
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _locks = new(StringComparer.Ordinal);

    public async Task<IDisposable> AcquireAsync(IEnumerable<string> keys, CancellationToken ct = default)
    {
        var ordered = keys.Distinct(StringComparer.Ordinal).OrderBy(k => k, StringComparer.Ordinal).ToArray();
        var acquired = new List<SemaphoreSlim>(ordered.Length);
        try
        {
            foreach (var key in ordered)
            {
                var sem = _locks.GetOrAdd(key, _ => new SemaphoreSlim(1, 1));
                await sem.WaitAsync(ct);
                acquired.Add(sem);
            }
            return new Releaser(acquired);
        }
        catch
        {
            for (int i = acquired.Count - 1; i >= 0; i--) acquired[i].Release();
            throw;
        }
    }

    private sealed class Releaser(List<SemaphoreSlim> semaphores) : IDisposable
    {
        private bool _disposed;
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            for (int i = semaphores.Count - 1; i >= 0; i--) semaphores[i].Release();
        }
    }
}
