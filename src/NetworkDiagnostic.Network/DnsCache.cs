using System.Collections.Concurrent;
using NetworkDiagnostic.Core.Abstractions;
using NetworkDiagnostic.Domain.Models;

namespace NetworkDiagnostic.Network;

/// <summary>
/// Caching decorator around <see cref="IDnsService"/>. Successful answers are cached per
/// (name, record type, resolver) for a short TTL so repeated lookups (DNS tool page,
/// monitoring loop, repeated diagnostic runs) do not hammer the resolvers and return faster.
/// Failed answers are never cached. The cache is bounded; when full, it is cleared.
/// </summary>
public sealed class CachedDnsService : IDnsService
{
    private readonly IDnsService _inner;
    private readonly ConcurrentDictionary<string, CacheEntry> _cache = new();
    private readonly TimeSpan _ttl;
    private readonly int _capacity;

    public CachedDnsService(IDnsService inner, TimeSpan? ttl = null, int capacity = 512)
    {
        _inner = inner;
        _ttl = ttl ?? TimeSpan.FromMinutes(5);
        _capacity = Math.Max(16, capacity);
    }

    public int CachedEntryCount { get { lock (_cache) return _cache.Count; } }

    public void Clear() => _cache.Clear();

    public async Task<DnsAnswer> QueryAsync(string name, string recordType, string? resolver, int timeoutMs, CancellationToken ct = default)
    {
        var key = $"{name.Trim().TrimEnd('.').ToLowerInvariant()}|{recordType.ToUpperInvariant()}|{resolver?.ToLowerInvariant() ?? "system"}";
        if (_cache.TryGetValue(key, out var entry) && DateTimeOffset.UtcNow - entry.StoredAt < _ttl)
            return entry.Answer with { ElapsedMs = 0.1 }; // served from cache

        var answer = await _inner.QueryAsync(name, recordType, resolver, timeoutMs, ct);
        if (answer.Success)
        {
            if (_cache.Count >= _capacity) _cache.Clear();
            _cache[key] = new CacheEntry(answer, DateTimeOffset.UtcNow);
        }
        return answer;
    }

    public Task<IReadOnlyList<DnsAnswer>> BenchmarkAsync(string name, IReadOnlyList<string> resolvers, int timeoutMs, CancellationToken ct = default) =>
        _inner.BenchmarkAsync(name, resolvers, timeoutMs, ct);

    public Task<string?> ReverseLookupAsync(System.Net.IPAddress address, CancellationToken ct = default) =>
        _inner.ReverseLookupAsync(address, ct);

    private sealed record CacheEntry(DnsAnswer Answer, DateTimeOffset StoredAt);
}
