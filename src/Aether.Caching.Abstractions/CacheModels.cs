namespace Aether.Caching.Abstractions;

public enum CacheTierSource
{
    Miss = 0,
    L1Memory = 1,
    L2Serialized = 2,
}

public sealed record CacheWritePolicy(
    TimeSpan L1Ttl,
    TimeSpan L2Ttl,
    IReadOnlyCollection<string>? Tags = null)
{
    public static CacheWritePolicy Default(params string[] tags) =>
        new(TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(30), tags);
}

public sealed record CacheProbeResult<T>(
    bool Found,
    T? Value,
    CacheTierSource Source);

public sealed record CacheTelemetrySnapshot(
    long L1Hits,
    long L2Promotions,
    long Misses,
    long TagInvalidations,
    int ActiveL1Entries,
    int ActiveL2Entries);
