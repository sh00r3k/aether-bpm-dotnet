using Aether.Abstractions;

namespace Aether.Audit.Abstractions;

public interface IAuditHashCalculator
{
    string ComputeGenesisHash(string normalizedTenantId);
    string ComputeEntryHash(
        string normalizedTenantId,
        long sequenceNumber,
        string prevHash,
        AuditCategory category,
        string actionName,
        string aggregateId,
        string resourceMnemonic,
        string actorId,
        string? delegatedFromActorId,
        string? impersonatorId,
        string? substitutionRuleId,
        string correlationId,
        long oldRowVersion,
        long newRowVersion,
        DateTimeOffset occurredAtUtc,
        IReadOnlyList<Metadata.Abstractions.FieldChangeRecord> changes);
}

public interface IAuditLedgerStore
{
    AuditLedgerEntry AppendTransactional(AuditWriteRequest request);
    AuditChainVerificationResult VerifyChain(string tenantId, bool throwOnCorruption = true);
}

public interface IAuditQueryService
{
    PageSlice<AuditLedgerEntry> QueryEntries(AuditQueryFilter filter, PageRequest? page = null);
}
