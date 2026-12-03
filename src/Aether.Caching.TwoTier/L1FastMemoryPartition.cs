using System.Collections.Concurrent;
using Aether.Abstractions;

namespace Aether.Caching.TwoTier;

internal sealed record L1Entry(
    string CanonicalKey,
    string TenantId,
    byte[] SnapshotBytes,
    Type ValueType,
    DateTimeOffset ExpiresAtUtc,
    IReadOnlyDictionary<string, long> TagEpochs,
    long LastAccessTick);

public sealed class L1FastMemoryPartition
{
    private readonly ConcurrentDictionary<string, L1Entry> _entries = new(StringComparer.Ordinal);
    private readonly ISystemClock _clock;
    private readonly int _maxCapacity;

    public L1FastMemoryPartition(ISystemClock clock, int maxCapacity = 4096)
    {
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _maxCapacity = Math.Max(64, maxCapacity);
    }

    public int Count => _entries.Count;

    public bool TryGetValid<T>(
        string canonicalKey,
        Func<IReadOnlyDictionary<string, long>, string, bool> epochValidator,
        out T? value)
    {
        value = default;
        if (!_entries.TryGetValue(canonicalKey, out var entry))
        {
            return false;
        }

        var now = _clock.UtcNow;
        if (now >= entry.ExpiresAtUtc || !epochValidator(entry.TagEpochs, entry.TenantId))
        {
            _entries.TryRemove(canonicalKey, out _);
            return false;
        }

        _entries[canonicalKey] = entry with { LastAccessTick = now.UtcTicks };
        value = CacheJsonCodec.DeserializeVerified<T>(
            entry.SnapshotBytes,
            Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(entry.SnapshotBytes)));
        return true;
    }

    public void Put(
        string canonicalKey,
        string tenantId,
        byte[] snapshotBytes,
        Type valueType,
        DateTimeOffset expiresAtUtc,
        IReadOnlyDictionary<string, long> tagEpochs)
    {
        if (_entries.Count >= _maxCapacity && !_entries.ContainsKey(canonicalKey))
        {
            EvictOldestBatch();
        }

        var nowTicks = _clock.UtcNow.UtcTicks;
        _entries[canonicalKey] = new L1Entry(
            canonicalKey,
            tenantId,
            snapshotBytes,
            valueType,
            expiresAtUtc,
            tagEpochs,
            nowTicks);
    }

    public void Remove(string canonicalKey) =>
        _entries.TryRemove(canonicalKey, out _);

    public void RemoveMany(IEnumerable<string> canonicalKeys)
    {
        foreach (var k in canonicalKeys)
        {
            _entries.TryRemove(k, out _);
        }
    }

    public void RemoveByTenant(string normalizedTenantId)
    {
        foreach (var kvp in _entries)
        {
            if (string.Equals(kvp.Value.TenantId, normalizedTenantId, StringComparison.OrdinalIgnoreCase))
            {
                _entries.TryRemove(kvp.Key, out _);
            }
        }
    }

    private void EvictOldestBatch()
    {
        var victims = _entries.Values
            .OrderBy(static e => e.LastAccessTick)
            .Take(Math.Max(1, _maxCapacity / 8))
            .Select(static e => e.CanonicalKey)
            .ToArray();

        foreach (var key in victims)
        {
            _entries.TryRemove(key, out _);
        }
    }
}
