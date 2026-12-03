using System.Collections.Concurrent;
using Aether.Abstractions;
using Aether.Caching.Abstractions;

namespace Aether.Caching.TwoTier;

public sealed class TwoTierCacheEngine : ITwoTierCacheEngine
{
    private readonly ISystemClock _clock;
    private readonly L1FastMemoryPartition _l1;
    private readonly L2ByteStorePartition _l2;
    private readonly TagEpochCoordinator _epochs;
    private readonly ConcurrentDictionary<string, object> _singleFlightLocks = new(StringComparer.Ordinal);

    private long _l1Hits;
    private long _l2Promotions;
    private long _misses;
    private long _tagInvalidations;

    public TwoTierCacheEngine(ISystemClock clock, int l1Capacity = 4096)
    {
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _l1 = new L1FastMemoryPartition(clock, l1Capacity);
        _l2 = new L2ByteStorePartition(clock);
        _epochs = new TagEpochCoordinator();
    }

    public static string BuildCanonicalKey(string normalizedTenantId, string logicalKey) =>
        $"{normalizedTenantId}::{logicalKey.Trim().ToLowerInvariant()}";

    public CacheProbeResult<T> TryGet<T>(string tenantId, string logicalKey)
    {
        var normTenant = MnemonicNormalizer.NormalizeTenantId(tenantId);
        var canonicalKey = BuildCanonicalKey(normTenant, logicalKey);

        if (_l1.TryGetValid<T>(canonicalKey, _epochs.AreEpochsCurrent, out var l1Value))
        {
            Interlocked.Increment(ref _l1Hits);
            return new CacheProbeResult<T>(true, l1Value, CacheTierSource.L1Memory);
        }

        var l2Envelope = _l2.TryReadValid(canonicalKey, _epochs.AreEpochsCurrent);
        if (l2Envelope is not null)
        {
            var restored = CacheJsonCodec.DeserializeVerified<T>(l2Envelope.PayloadUtf8, l2Envelope.PayloadSha256);
            var remaining = l2Envelope.ExpiresAtUtc - _clock.UtcNow;
            var l1Exp = _clock.UtcNow.Add(remaining < TimeSpan.FromMinutes(5) ? remaining : TimeSpan.FromMinutes(5));
            _l1.Put(canonicalKey, normTenant, l2Envelope.PayloadUtf8, typeof(T), l1Exp, l2Envelope.TagEpochs);
            Interlocked.Increment(ref _l2Promotions);
            return new CacheProbeResult<T>(true, restored, CacheTierSource.L2Serialized);
        }

        Interlocked.Increment(ref _misses);
        return new CacheProbeResult<T>(false, default, CacheTierSource.Miss);
    }

    public void Set<T>(string tenantId, string logicalKey, T value, CacheWritePolicy policy)
    {
        var normTenant = MnemonicNormalizer.NormalizeTenantId(tenantId);
        var canonicalKey = BuildCanonicalKey(normTenant, logicalKey);
        var epochSnapshot = _epochs.SnapshotEpochs(normTenant, policy.Tags);
        StoreInternal(normTenant, canonicalKey, value, policy, epochSnapshot);
    }

    public T GetOrCompute<T>(string tenantId, string logicalKey, CacheWritePolicy policy, Func<T> valueFactory)
    {
        ArgumentNullException.ThrowIfNull(valueFactory);
        var fastProbe = TryGet<T>(tenantId, logicalKey);
        if (fastProbe.Found && fastProbe.Value is not null)
        {
            return fastProbe.Value;
        }

        var normTenant = MnemonicNormalizer.NormalizeTenantId(tenantId);
        var canonicalKey = BuildCanonicalKey(normTenant, logicalKey);
        var flightGate = _singleFlightLocks.GetOrAdd(canonicalKey, static _ => new object());

        lock (flightGate)
        {
            var secondProbe = TryGet<T>(normTenant, logicalKey);
            if (secondProbe.Found && secondProbe.Value is not null)
            {
                return secondProbe.Value;
            }

            var preComputeEpochs = _epochs.SnapshotEpochs(normTenant, policy.Tags);
            var computed = valueFactory();
            if (_epochs.AreEpochsCurrent(preComputeEpochs, normTenant))
            {
                StoreInternal(normTenant, canonicalKey, computed, policy, preComputeEpochs);
            }

            return CacheJsonCodec.CloneViaJson(computed);
        }
    }

    public void EvictKey(string tenantId, string logicalKey)
    {
        var normTenant = MnemonicNormalizer.NormalizeTenantId(tenantId);
        var canonicalKey = BuildCanonicalKey(normTenant, logicalKey);
        _l1.Remove(canonicalKey);
        _l2.Remove(canonicalKey);
        _epochs.UnregisterKey(canonicalKey);
    }

    public void InvalidateTag(string tenantId, string tag)
    {
        if (string.IsNullOrWhiteSpace(tag))
        {
            return;
        }

        var normTenant = MnemonicNormalizer.NormalizeTenantId(tenantId);
        var affectedKeys = _epochs.BumpEpochAndDrainKeys(normTenant, tag);
        _l1.RemoveMany(affectedKeys);
        _l2.RemoveMany(affectedKeys);
        Interlocked.Increment(ref _tagInvalidations);
    }

    public void InvalidateTags(string tenantId, IEnumerable<string> tags)
    {
        foreach (var tag in tags)
        {
            InvalidateTag(tenantId, tag);
        }
    }

    public void InvalidateTenant(string tenantId)
    {
        var normTenant = MnemonicNormalizer.NormalizeTenantId(tenantId);
        _epochs.BumpAllForTenant(normTenant);
        _l1.RemoveByTenant(normTenant);
        _l2.RemoveByTenant(normTenant);
        Interlocked.Increment(ref _tagInvalidations);
    }

    public long GetTagEpoch(string tenantId, string tag)
    {
        var normTenant = MnemonicNormalizer.NormalizeTenantId(tenantId);
        return _epochs.GetCurrentEpoch(normTenant, tag);
    }

    public CacheTelemetrySnapshot GetTelemetry() => new(
        L1Hits: Interlocked.Read(ref _l1Hits),
        L2Promotions: Interlocked.Read(ref _l2Promotions),
        Misses: Interlocked.Read(ref _misses),
        TagInvalidations: Interlocked.Read(ref _tagInvalidations),
        ActiveL1Entries: _l1.Count,
        ActiveL2Entries: _l2.Count);

    private void StoreInternal<T>(
        string normTenant,
        string canonicalKey,
        T value,
        CacheWritePolicy policy,
        IReadOnlyDictionary<string, long> epochSnapshot)
    {
        var now = _clock.UtcNow;
        var l1Exp = now.Add(policy.L1Ttl > TimeSpan.Zero ? policy.L1Ttl : TimeSpan.FromMinutes(1));
        var l2Exp = now.Add(policy.L2Ttl > TimeSpan.Zero ? policy.L2Ttl : TimeSpan.FromMinutes(10));
        var (bytes, sha256) = CacheJsonCodec.SerializeWithChecksum(value);

        _epochs.RegisterKeyTags(canonicalKey, normTenant, epochSnapshot.Keys);
        _l2.Store(new SerializedCacheEnvelope(
            CanonicalKey: canonicalKey,
            TenantId: normTenant,
            PayloadUtf8: bytes,
            PayloadSha256: sha256,
            CreatedAtUtc: now,
            ExpiresAtUtc: l2Exp,
            TagEpochs: epochSnapshot));
        _l1.Put(canonicalKey, normTenant, bytes, typeof(T), l1Exp, epochSnapshot);
    }
}
