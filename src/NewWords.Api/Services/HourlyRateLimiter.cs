using Microsoft.Extensions.Configuration;

namespace NewWords.Api.Services
{
    /// <summary>
    /// Thread-safe in-memory sliding-window rate limiter keyed by user ID.
    /// Each instance counts separately. Intended for single-instance deployment; limits reset on
    /// process restart. The limit is read from <paramref name="limitConfigKey"/> on every call, and
    /// <paramref name="defaultLimit"/> applies when it is missing or not positive.
    /// </summary>
    public abstract class HourlyRateLimiter(
        IConfiguration configuration,
        TimeProvider timeProvider,
        string limitConfigKey,
        int defaultLimit)
    {
        private static readonly TimeSpan Window = TimeSpan.FromHours(1);

        private readonly object _gate = new();
        private readonly Dictionary<int, Queue<DateTimeOffset>> _buckets = new();
        private DateTimeOffset _lastPrune = DateTimeOffset.MinValue;

        internal int TrackedUserCount
        {
            get
            {
                lock (_gate)
                {
                    return _buckets.Count;
                }
            }
        }

        public bool TryAcquire(int userId)
        {
            var configured = configuration.GetValue<int>(limitConfigKey);
            var limit = configured > 0 ? configured : defaultLimit;
            var now = timeProvider.GetUtcNow();
            var cutoff = now - Window;

            lock (_gate)
            {
                if (now - _lastPrune >= Window)
                {
                    PruneExpiredBuckets(cutoff);
                    _lastPrune = now;
                }

                if (!_buckets.TryGetValue(userId, out var timestamps))
                {
                    timestamps = new Queue<DateTimeOffset>();
                    _buckets[userId] = timestamps;
                }

                EvictExpired(timestamps, cutoff);

                if (timestamps.Count >= limit)
                {
                    return false;
                }

                timestamps.Enqueue(now);
                return true;
            }
        }

        /// <summary>Forgets every slot <paramref name="userId"/> has taken.</summary>
        public void Clear(int userId)
        {
            lock (_gate)
            {
                _buckets.Remove(userId);
            }
        }

        private void PruneExpiredBuckets(DateTimeOffset cutoff)
        {
            List<int>? emptyUsers = null;
            foreach (var (userId, timestamps) in _buckets)
            {
                EvictExpired(timestamps, cutoff);
                if (timestamps.Count == 0)
                {
                    emptyUsers ??= new List<int>();
                    emptyUsers.Add(userId);
                }
            }

            if (emptyUsers == null)
            {
                return;
            }

            foreach (var userId in emptyUsers)
            {
                _buckets.Remove(userId);
            }
        }

        private static void EvictExpired(Queue<DateTimeOffset> timestamps, DateTimeOffset cutoff)
        {
            while (timestamps.Count > 0 && timestamps.Peek() <= cutoff)
            {
                timestamps.Dequeue();
            }
        }
    }
}
