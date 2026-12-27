namespace CareFlow.Infrastructure.Assistant;

public sealed class ChatAssistantRateLimiter(int maxRequestsPerMinute, TimeProvider clock)
{
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(1);

    private const int CleanupIntervalCalls = 64;
    private const int CleanupBucketThreshold = 256;

    private readonly int _maxRequestsPerMinute = Math.Max(1, maxRequestsPerMinute);
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly object _sync = new();
    private readonly Dictionary<string, Queue<DateTimeOffset>> _buckets = new(StringComparer.OrdinalIgnoreCase);

    private int _operationsSinceCleanup;
    private DateTimeOffset _lastCleanupUtc = DateTimeOffset.MinValue;

    public bool TryConsume(string clientKey, out int retryAfterSeconds)
    {
        var key = string.IsNullOrWhiteSpace(clientKey) ? "anonymous" : clientKey.Trim();
        var now = _clock.GetUtcNow();
        var cutoff = now - Window;

        lock (_sync)
        {
            _operationsSinceCleanup++;
            if (_operationsSinceCleanup >= CleanupIntervalCalls
                || (_buckets.Count > CleanupBucketThreshold && now - _lastCleanupUtc >= Window))
            {
                PruneStaleBucketsLocked(cutoff, now);
                _operationsSinceCleanup = 0;
            }

            if (!_buckets.TryGetValue(key, out var timestamps))
            {
                timestamps = new Queue<DateTimeOffset>();
                _buckets[key] = timestamps;
            }

            while (timestamps.Count > 0 && timestamps.Peek() <= cutoff)
            {
                timestamps.Dequeue();
            }

            if (timestamps.Count >= _maxRequestsPerMinute)
            {
                var oldest = timestamps.Peek();
                var wait = (oldest + Window) - now;
                retryAfterSeconds = Math.Clamp((int)Math.Ceiling(wait.TotalSeconds), 1, 60);
                return false;
            }

            timestamps.Enqueue(now);
            retryAfterSeconds = 0;
            return true;
        }
    }

    private void PruneStaleBucketsLocked(DateTimeOffset cutoff, DateTimeOffset now)
    {
        List<string>? staleKeys = null;

        foreach (var (key, queue) in _buckets)
        {
            while (queue.Count > 0 && queue.Peek() <= cutoff)
            {
                queue.Dequeue();
            }

            if (queue.Count == 0)
            {
                staleKeys ??= [];
                staleKeys.Add(key);
            }
        }

        if (staleKeys is not null)
        {
            foreach (var key in staleKeys)
            {
                _buckets.Remove(key);
            }
        }

        _lastCleanupUtc = now;
    }
}
