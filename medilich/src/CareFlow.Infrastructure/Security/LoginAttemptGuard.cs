using System.Collections.Concurrent;

namespace CareFlow.Infrastructure.Security;

public sealed class LoginAttemptGuard(TimeProvider clock)
{
    public const int MaxFailures = 5;
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan LockoutDuration = TimeSpan.FromMinutes(5);

    private sealed class Bucket
    {
        public readonly object Sync = new();
        public readonly List<DateTimeOffset> Failures = [];
        public DateTimeOffset? LockedUntil;
    }

    private readonly ConcurrentDictionary<string, Bucket> _buckets = new(StringComparer.OrdinalIgnoreCase);

    public (bool IsLocked, TimeSpan Remaining) CheckLocked(string key)
    {
        if (string.IsNullOrWhiteSpace(key) || !_buckets.TryGetValue(key, out var bucket))
            return (false, TimeSpan.Zero);

        var now = clock.GetUtcNow();
        lock (bucket.Sync)
        {
            if (bucket.LockedUntil.HasValue && bucket.LockedUntil.Value > now)
            {
                return (true, bucket.LockedUntil.Value - now);
            }
            bucket.LockedUntil = null;
            return (false, TimeSpan.Zero);
        }
    }

    public bool RecordFailure(string key)
    {
        if (string.IsNullOrWhiteSpace(key)) return false;
        var now = clock.GetUtcNow();
        var bucket = _buckets.GetOrAdd(key, _ => new Bucket());

        lock (bucket.Sync)
        {
            var cutoff = now - Window;
            bucket.Failures.RemoveAll(t => t < cutoff);
            bucket.Failures.Add(now);

            if (bucket.Failures.Count >= MaxFailures)
            {
                bucket.LockedUntil = now + LockoutDuration;
                bucket.Failures.Clear();
                return true;
            }
            return false;
        }
    }

    public void Reset(string key)
    {
        if (string.IsNullOrWhiteSpace(key)) return;
        _buckets.TryRemove(key, out _);
    }
}
