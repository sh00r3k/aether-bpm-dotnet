namespace Aether.Caching.Abstractions;

public interface ITwoTierCacheEngine
{
    CacheProbeResult<T> TryGet<T>(string tenantId, string logicalKey);
    void Set<T>(string tenantId, string logicalKey, T value, CacheWritePolicy policy);
    T GetOrCompute<T>(string tenantId, string logicalKey, CacheWritePolicy policy, Func<T> valueFactory);
    void EvictKey(string tenantId, string logicalKey);
    void InvalidateTag(string tenantId, string tag);
    void InvalidateTags(string tenantId, IEnumerable<string> tags);
    void InvalidateTenant(string tenantId);
    long GetTagEpoch(string tenantId, string tag);
    CacheTelemetrySnapshot GetTelemetry();
}
