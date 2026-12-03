namespace Aether.Audit.Abstractions;

public sealed record AuditChainVerificationResult(
    string TenantId,
    bool IsValid,
    int VerifiedCount,
    string ExpectedGenesisHash,
    string CurrentTailHash,
    long? CorruptedAtSequence,
    string? FailureReason);

public sealed record AuditQueryFilter(
    string? AggregateId = null,
    string? ActorId = null,
    string? DelegatedFromActorId = null,
    string? CorrelationId = null);
