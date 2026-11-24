using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace MarginDesktop.Core
{
    public sealed class ProviderExecutionPool
    {
        public const int DefaultCooldownMs = 30000;

        private sealed class BucketState
        {
            public int KeyCursor;
            public int EndpointCursor;
            public Dictionary<string, long> KeyCooldownUntil = new Dictionary<string, long>(StringComparer.Ordinal);
            public Dictionary<string, long> EndpointCooldownUntil = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            public SemaphoreSlim ConcurrencySemaphore;
            public int ConfiguredConcurrency;
            public Queue<long> RequestTimestamps = new Queue<long>();
        }

        private readonly object _lock = new object();
        private readonly Dictionary<string, BucketState> _buckets = new Dictionary<string, BucketState>(StringComparer.Ordinal);
        private readonly Func<long> _nowFn;

        public ProviderExecutionPool(Func<long> nowFn = null)
        {
            _nowFn = nowFn ?? DefaultNowMs;
        }

        private static long DefaultNowMs()
        {
            return DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        }

        private BucketState GetBucketUnsafe(string providerId, int maxConcurrency = 4)
        {
            string id = providerId ?? "default";
            int limit = Math.Max(1, maxConcurrency);
            BucketState b;
            if (!_buckets.TryGetValue(id, out b))
            {
                b = new BucketState();
                b.ConfiguredConcurrency = limit;
                b.ConcurrencySemaphore = new SemaphoreSlim(limit, limit);
                _buckets[id] = b;
            }
            else if (b.ConfiguredConcurrency != limit && b.ConcurrencySemaphore.CurrentCount == b.ConfiguredConcurrency)
            {
                b.ConfiguredConcurrency = limit;
                b.ConcurrencySemaphore = new SemaphoreSlim(limit, limit);
            }
            return b;
        }

        public static List<string> NormalizeApiKeys(IList<string> rawKeys)
        {
            if (rawKeys == null || rawKeys.Count == 0) return new List<string>();
            var split = MarginConfigImporter.SplitMultiValues(rawKeys);
            var usable = new List<string>(split.Count);
            for (int i = 0; i < split.Count; i++)
            {
                // Skip undecryptable foreign-machine dpapi:v1: blobs so they are never sent as Bearer headers
                if (!DpapiSecretProtector.IsProtected(split[i]))
                {
                    usable.Add(split[i]);
                }
            }
            return usable;
        }

        public string AcquireApiKey(string providerId, IList<string> rawKeys)
        {
            var keys = NormalizeApiKeys(rawKeys);
            if (keys.Count == 0) return null;

            lock (_lock)
            {
                var bucket = GetBucketUnsafe(providerId);
                long now = _nowFn();

                for (int offset = 0; offset < keys.Count; offset++)
                {
                    int idx = (bucket.KeyCursor + offset) % keys.Count;
                    string candidate = keys[idx];
                    long until;
                    if (!bucket.KeyCooldownUntil.TryGetValue(candidate, out until) || until <= now)
                    {
                        bucket.KeyCooldownUntil.Remove(candidate);
                        bucket.KeyCursor = (idx + 1) % keys.Count;
                        return candidate;
                    }
                }

                // All keys cooling down: pick the one expiring soonest
                int bestIdx = bucket.KeyCursor % keys.Count;
                long earliest = long.MaxValue;
                for (int i = 0; i < keys.Count; i++)
                {
                    long until;
                    if (!bucket.KeyCooldownUntil.TryGetValue(keys[i], out until)) until = 0L;
                    if (until < earliest)
                    {
                        earliest = until;
                        bestIdx = i;
                    }
                }
                bucket.KeyCursor = (bestIdx + 1) % keys.Count;
                return keys[bestIdx];
            }
        }

        public void MarkKeyRateLimited(string providerId, string apiKey, int cooldownMs = DefaultCooldownMs)
        {
            if (string.IsNullOrWhiteSpace(apiKey)) return;
            lock (_lock)
            {
                var bucket = GetBucketUnsafe(providerId);
                bucket.KeyCooldownUntil[apiKey] = _nowFn() + Math.Max(0, cooldownMs);
            }
        }

        public bool IsKeyCoolingDown(string providerId, string apiKey)
        {
            if (string.IsNullOrWhiteSpace(apiKey)) return false;
            lock (_lock)
            {
                BucketState b;
                if (!_buckets.TryGetValue(providerId ?? "default", out b)) return false;
                long until;
                return b.KeyCooldownUntil.TryGetValue(apiKey, out until) && until > _nowFn();
            }
        }

        public string AcquireEndpoint(string providerId, IList<string> endpoints)
        {
            if (endpoints == null || endpoints.Count == 0)
            {
                throw new InvalidOperationException("Provider has no configured endpoints.");
            }
            if (endpoints.Count == 1) return endpoints[0];

            lock (_lock)
            {
                var bucket = GetBucketUnsafe(providerId);
                long now = _nowFn();

                for (int offset = 0; offset < endpoints.Count; offset++)
                {
                    int idx = (bucket.EndpointCursor + offset) % endpoints.Count;
                    string candidate = endpoints[idx];
                    long until;
                    if (!bucket.EndpointCooldownUntil.TryGetValue(candidate, out until) || until <= now)
                    {
                        bucket.EndpointCooldownUntil.Remove(candidate);
                        bucket.EndpointCursor = (idx + 1) % endpoints.Count;
                        return candidate;
                    }
                }

                int bestIdx = bucket.EndpointCursor % endpoints.Count;
                long earliest = long.MaxValue;
                for (int i = 0; i < endpoints.Count; i++)
                {
                    long until;
                    if (!bucket.EndpointCooldownUntil.TryGetValue(endpoints[i], out until)) until = 0L;
                    if (until < earliest)
                    {
                        earliest = until;
                        bestIdx = i;
                    }
                }
                bucket.EndpointCursor = (bestIdx + 1) % endpoints.Count;
                return endpoints[bestIdx];
            }
        }

        public void MarkEndpointUnhealthy(string providerId, string endpoint, int cooldownMs = DefaultCooldownMs)
        {
            if (string.IsNullOrWhiteSpace(endpoint)) return;
            lock (_lock)
            {
                var bucket = GetBucketUnsafe(providerId);
                bucket.EndpointCooldownUntil[endpoint] = _nowFn() + Math.Max(0, cooldownMs);
            }
        }

        public async Task<T> ExecuteScheduledAsync<T>(
            ProviderConfigData provider,
            CancellationToken cancellationToken,
            Func<Task<T>> work)
        {
            SemaphoreSlim sem;
            int rpsLimit = Math.Max(1, provider != null ? provider.RateLimitRps : 10);
            string id = provider != null ? provider.Id : "default";

            lock (_lock)
            {
                var bucket = GetBucketUnsafe(id, provider != null ? provider.MaxConcurrency : 4);
                sem = bucket.ConcurrencySemaphore;
            }

            await sem.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                while (true)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    int waitMs = 0;
                    lock (_lock)
                    {
                        var bucket = GetBucketUnsafe(id, provider != null ? provider.MaxConcurrency : 4);
                        long now = _nowFn();
                        while (bucket.RequestTimestamps.Count > 0 && now - bucket.RequestTimestamps.Peek() >= 1000L)
                        {
                            bucket.RequestTimestamps.Dequeue();
                        }
                        if (bucket.RequestTimestamps.Count < rpsLimit)
                        {
                            bucket.RequestTimestamps.Enqueue(now);
                            break;
                        }
                        waitMs = (int)Math.Max(5L, 1000L - (now - bucket.RequestTimestamps.Peek()));
                    }
                    await Task.Delay(waitMs, cancellationToken).ConfigureAwait(false);
                }

                return await work().ConfigureAwait(false);
            }
            finally
            {
                sem.Release();
            }
        }
    }
}
