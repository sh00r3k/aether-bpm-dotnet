using Aether.Abstractions;
using Aether.Metadata.Abstractions;

namespace Aether.Persistence;

public sealed record AuditLedgerRecord(
    string TenantId,
    long SequenceNumber,
    string EntryId,
    AuditCategory Category,
    string ActionName,
    string AggregateId,
    string ResourceMnemonic,
    string ActorId,
    string? DelegatedFromActorId,
    string? ImpersonatorId,
    string? SubstitutionRuleId,
    string CorrelationId,
    long OldRowVersion,
    long NewRowVersion,
    DateTimeOffset OccurredAtUtc,
    IReadOnlyList<FieldChangeRecord> Changes,
    string PrevHash,
    string EntryHash) : ITenantOwned, IDeepCloneable<AuditLedgerRecord>
{
    public string CompositeKey => $"{TenantId}::{SequenceNumber:D12}";

    public AuditLedgerRecord DeepClone() => new(
        TenantId,
        SequenceNumber,
        EntryId,
        Category,
        ActionName,
        AggregateId,
        ResourceMnemonic,
        ActorId,
        DelegatedFromActorId,
        ImpersonatorId,
        SubstitutionRuleId,
        CorrelationId,
        OldRowVersion,
        NewRowVersion,
        OccurredAtUtc,
        Changes.ToArray(),
        PrevHash,
        EntryHash);
}

public sealed record TenantAuditHeadRecord(
    string TenantId,
    long LastSequenceNumber,
    string TailHash,
    DateTimeOffset UpdatedAtUtc) : ITenantOwned, IDeepCloneable<TenantAuditHeadRecord>
{
    public TenantAuditHeadRecord DeepClone() => this;
}

public sealed record ConsumerDeliveryStateRecord(
    string ConsumerName,
    OutboxDeliveryStatus Status,
    int AttemptCount,
    DateTimeOffset? NextRetryAtUtc,
    string? LastErrorCode,
    string? LastErrorMessage) : IDeepCloneable<ConsumerDeliveryStateRecord>
{
    public ConsumerDeliveryStateRecord DeepClone() => this;
}

public sealed record OutboxMessageRecord(
    string MessageId,
    string TenantId,
    string EventType,
    string AggregateId,
    string ResourceMnemonic,
    string PayloadJson,
    string SignedScopeToken,
    string CorrelationId,
    OutboxDeliveryStatus OverallStatus,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? NextAttemptAtUtc,
    IReadOnlyDictionary<string, ConsumerDeliveryStateRecord> ConsumerStates) : IEntity<string>, ITenantOwned, IDeepCloneable<OutboxMessageRecord>
{
    public string Id => MessageId;

    public OutboxMessageRecord DeepClone() => new(
        MessageId,
        TenantId,
        EventType,
        AggregateId,
        ResourceMnemonic,
        PayloadJson,
        SignedScopeToken,
        CorrelationId,
        OverallStatus,
        CreatedAtUtc,
        NextAttemptAtUtc,
        ConsumerStates.ToDictionary(
            static kvp => kvp.Key,
            static kvp => kvp.Value.DeepClone(),
            StringComparer.Ordinal));
}

public sealed record InboxDedupRecord(
    string TenantId,
    string ConsumerName,
    string MessageId,
    DateTimeOffset ProcessedAtUtc,
    string CorrelationId) : ITenantOwned, IDeepCloneable<InboxDedupRecord>
{
    public static string BuildCompositeKey(string normalizedTenantId, string consumerName, string messageId) =>
        $"{normalizedTenantId}::{consumerName.Trim()}::{messageId.Trim()}";

    public string CompositeKey => BuildCompositeKey(TenantId, ConsumerName, MessageId);

    public InboxDedupRecord DeepClone() => this;
}

public sealed record DeadLetterEntryRecord(
    string DeadLetterId,
    string MessageId,
    string TenantId,
    string ConsumerName,
    string EventType,
    string AggregateId,
    string ResourceMnemonic,
    string PayloadJson,
    string SignedScopeToken,
    string CorrelationId,
    int AttemptCount,
    string LastErrorCode,
    string LastErrorMessage,
    DateTimeOffset QuarantinedAtUtc) : IEntity<string>, ITenantOwned, IDeepCloneable<DeadLetterEntryRecord>
{
    public string Id => DeadLetterId;

    public DeadLetterEntryRecord DeepClone() => this;
}
