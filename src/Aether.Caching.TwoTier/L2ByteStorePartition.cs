using System.Collections.Concurrent;
using Aether.Abstractions;
using Aether.Caching.Abstractions;

namespace Aether.Caching.TwoTier;

public sealed class L2ByteStorePartition
{
    private readonly ConcurrentDictionary<string, SerializedCacheEnvelope> _serialized = new(StringComparer.Ordinal);
    private readonly ISystemClock _clock;

    public L2ByteStorePartition(ISystemClock clock)
    {
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
    }

    public int Count => _serialized.Count;

    public SerializedCacheEnvelope? TryReadValid(
        string canonicalKey,
        Func<IReadOnlyDictionary<string, long>, string, bool> epochValidator)
    {
        if (!_serialized.TryGetValue(canonicalKey, out var env))
        {
            return null;
        }

        if (_clock.UtcNow >= env.ExpiresAtUtc || !epochValidator(env.TagEpochs, env.TenantId))
        {
            _serialized.TryRemove(canonicalKey, out _);
            return null;
        }

        return env;
    }

    public void Store(SerializedCacheEnvelope envelope)
    {
        _serialized[envelope.CanonicalKey] = envelope;
    }

    public void Remove(string canonicalKey) =>
        _serialized.TryRemove(canonicalKey, out _);

    public void RemoveMany(IEnumerable<string> canonicalKeys)
    {
        foreach (var key in canonicalKeys)
        {
            _serialized.TryRemove(key, out _);
        }
    }

    public void RemoveByTenant(string normalizedTenantId)
    {
        foreach (var kvp in _serialized)
        {
            if (string.Equals(kvp.Value.TenantId, normalizedTenantId, StringComparison.OrdinalIgnoreCase))
            {
                _serialized.TryRemove(kvp.Key, out _);
            }
        }
    }
}
