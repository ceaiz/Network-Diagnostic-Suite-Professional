using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.Domain.Models;

namespace NetworkDiagnostic.Network;

/// <summary>
/// Thread-safe TTL cache in front of <see cref="IDnsService"/>. Successful answers are
/// reused while younger than the TTL (default 5 minutes) to make repeated lookups instant.
/// Failed answers are never cached.
/// </summary>
public sealed class DnsCache
{
    private readonly object _sync = new();
    private readonly Dictionary<(string Name, string Type, string? Resolver), CacheEntry> _entries = new();
    private readonly TimeSpan _defaultTtl;
    private long _hits;
    private long _misses;

    private sealed record CacheEntry(DnsAnswer Answer, DateTimeOffset ExpiresAt);

    public DnsCache(TimeSpan? defaultTtl = null) => _defaultTtl = defaultTtl ?? TimeSpan.FromMinutes(5);

    public long Hits { get { lock (_sync) return _hits; } }
    public long Misses { get { lock (_sync) return _misses; } }
    public int EntryCount { get { lock (_sync) return _entries.Count; } }

    public void Clear()
    {
        lock (_sync) { _entries.Clear(); _hits = 0; _misses = 0; }
    }

    /// <summary>Returns the cached answer when fresh, otherwise queries through <paramref name="dns"/>.</summary>
    public async Task<DnsAnswer> QueryAsync(IDnsService dns, string name, string recordType,
        string? resolver, int timeoutMs, CancellationToken ct = default)
    {
        var key = (name.Trim().TrimEnd('.').ToLowerInvariant(), recordType.ToUpperInvariant(), resolver);
        var now = DateTimeOffset.UtcNow;
        lock (_sync)
        {
            if (_entries.TryGetValue(key, out var entry) && entry.ExpiresAt > now)
            {
                _hits++;
                return entry.Answer with { ElapsedMs = 0.1 }; // served from cache: no network time
            }
        }
        var answer = await dns.QueryAsync(name, recordType, resolver, timeoutMs, ct);
        lock (_sync)
        {
            _misses++;
            if (answer.Success)
            {
                // v2.4.0 (Phase 0): evict expired entries on insert. They were
                // previously only overwritten per key, so a long session
                // querying many distinct names grew the cache without bound
                // (expired entries are never served, so this changes nothing
                // observable except memory).
                var sweepNow = DateTimeOffset.UtcNow;
                List<(string Name, string Type, string? Resolver)>? stale = null;
                foreach (var (k, entry) in _entries)
                    if (entry.ExpiresAt <= sweepNow && k != key) (stale ??= []).Add(k);
                if (stale is not null)
                    foreach (var k in stale) _entries.Remove(k);
                _entries[key] = new CacheEntry(answer, now + _defaultTtl);
            }
        }
        return answer;
    }

    /// <summary>Number of entries currently expired but not yet evicted (exposed for tests).</summary>
    public int ExpiredEntries
    {
        get
        {
            lock (_sync)
            {
                var now = DateTimeOffset.UtcNow;
                return _entries.Values.Count(e => e.ExpiresAt <= now);
            }
        }
    }
}
