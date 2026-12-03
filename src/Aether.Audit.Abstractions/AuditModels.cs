using Aether.Abstractions;
using Aether.Metadata.Abstractions;

namespace Aether.Audit.Abstractions;

public sealed record AuditLedgerEntry(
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
    string EntryHash);

public sealed record AuditWriteRequest(
    AuditCategory Category,
    string ActionName,
    string AggregateId,
    string ResourceMnemonic,
    long OldRowVersion,
    long NewRowVersion,
    IReadOnlyList<FieldChangeRecord> Changes);
