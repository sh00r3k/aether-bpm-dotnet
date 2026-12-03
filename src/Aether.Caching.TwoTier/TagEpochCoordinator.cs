using System.Collections.Concurrent;

namespace Aether.Caching.TwoTier;

public sealed class TagEpochCoordinator
{
    private readonly object _gate = new();
    private readonly ConcurrentDictionary<string, long> _tagEpochs = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, HashSet<string>> _tagToCanonicalKeys = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, HashSet<string>> _keyToScopedTags = new(StringComparer.Ordinal);

    public static string BuildScopedTag(string normalizedTenantId, string rawTag) =>
        $"{normalizedTenantId.Trim().ToLowerInvariant()}::{rawTag.Trim().ToLowerInvariant()}";

    public long GetCurrentEpoch(string normalizedTenantId, string rawTag)
    {
        var scoped = BuildScopedTag(normalizedTenantId, rawTag);
        return _tagEpochs.GetOrAdd(scoped, 1L);
    }

    public IReadOnlyDictionary<string, long> SnapshotEpochs(string normalizedTenantId, IEnumerable<string>? tags)
    {
        if (tags is null)
        {
            return new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        }

        var map = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        foreach (var rawTag in tags)
        {
            if (string.IsNullOrWhiteSpace(rawTag))
            {
                continue;
            }

            var normalizedTag = rawTag.Trim().ToLowerInvariant();
            map[normalizedTag] = GetCurrentEpoch(normalizedTenantId, normalizedTag);
        }

        return map;
    }

    public bool AreEpochsCurrent(IReadOnlyDictionary<string, long> recordedEpochs, string normalizedTenantId)
    {
        foreach (var kvp in recordedEpochs)
        {
            var current = GetCurrentEpoch(normalizedTenantId, kvp.Key);
            if (current != kvp.Value)
            {
                return false;
            }
        }

        return true;
    }

    public void RegisterKeyTags(string canonicalKey, string normalizedTenantId, IEnumerable<string> normalizedTags)
    {
        lock (_gate)
        {
            UnregisterKeyUnsafe(canonicalKey);
            var scopedSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var tag in normalizedTags)
            {
                var scoped = BuildScopedTag(normalizedTenantId, tag);
                scopedSet.Add(scoped);
                if (!_tagToCanonicalKeys.TryGetValue(scoped, out var keyBucket))
                {
                    keyBucket = new HashSet<string>(StringComparer.Ordinal);
                    _tagToCanonicalKeys[scoped] = keyBucket;
                }

                keyBucket.Add(canonicalKey);
            }

            if (scopedSet.Count > 0)
            {
                _keyToScopedTags[canonicalKey] = scopedSet;
            }
        }
    }

    public void UnregisterKey(string canonicalKey)
    {
        lock (_gate)
        {
            UnregisterKeyUnsafe(canonicalKey);
        }
    }

    public IReadOnlyList<string> BumpEpochAndDrainKeys(string normalizedTenantId, string rawTag)
    {
        var scoped = BuildScopedTag(normalizedTenantId, rawTag);
        _tagEpochs.AddOrUpdate(scoped, 2L, static (_, current) => current + 1L);

        lock (_gate)
        {
            if (!_tagToCanonicalKeys.Remove(scoped, out var affectedKeys) || affectedKeys.Count == 0)
            {
                return Array.Empty<string>();
            }

            var list = affectedKeys.ToArray();
            foreach (var key in list)
            {
                if (_keyToScopedTags.TryGetValue(key, out var tags))
                {
                    tags.Remove(scoped);
                    if (tags.Count == 0)
                    {
                        _keyToScopedTags.Remove(key);
                    }
                }
            }

            return list;
        }
    }

    public void BumpAllForTenant(string normalizedTenantId)
    {
        var prefix = normalizedTenantId.Trim().ToLowerInvariant() + "::";
        foreach (var key in _tagEpochs.Keys)
        {
            if (key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                _tagEpochs.AddOrUpdate(key, 2L, static (_, c) => c + 1L);
            }
        }

        lock (_gate)
        {
            var toRemove = _tagToCanonicalKeys.Keys
                .Where(k => k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                .ToArray();
            foreach (var scoped in toRemove)
            {
                if (_tagToCanonicalKeys.Remove(scoped, out var keys))
                {
                    foreach (var ck in keys)
                    {
                        _keyToScopedTags.Remove(ck);
                    }
                }
            }
        }
    }

    private void UnregisterKeyUnsafe(string canonicalKey)
    {
        if (!_keyToScopedTags.Remove(canonicalKey, out var scopedTags))
        {
            return;
        }

        foreach (var scoped in scopedTags)
        {
            if (_tagToCanonicalKeys.TryGetValue(scoped, out var bucket))
            {
                bucket.Remove(canonicalKey);
                if (bucket.Count == 0)
                {
                    _tagToCanonicalKeys.Remove(scoped);
                }
            }
        }
    }
}
