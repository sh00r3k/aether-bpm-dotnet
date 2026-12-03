namespace Aether.Caching.Abstractions;

public sealed record SerializedCacheEnvelope(
    string CanonicalKey,
    string TenantId,
    byte[] PayloadUtf8,
    string PayloadSha256,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset ExpiresAtUtc,
    IReadOnlyDictionary<string, long> TagEpochs);
