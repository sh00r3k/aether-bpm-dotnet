using Aether.Abstractions;
using Aether.Ambient;
using Aether.Audit.Abstractions;
using Aether.Persistence;

namespace Aether.Audit.Ledger;

public sealed class TransactionalAuditLedgerStore : IAuditLedgerStore
{
    private readonly object _appendSync = new();
    private readonly IAmbientScopeManager _ambient;
    private readonly AetherTransactionalStore _store;
    private readonly IAuditHashCalculator _hasher;
    private readonly AuditChainVerifier _verifier;
    private readonly ISystemClock _clock;

    public TransactionalAuditLedgerStore(
        IAmbientScopeManager ambient,
        AetherTransactionalStore store,
        IAuditHashCalculator hasher,
        ISystemClock clock)
    {
        _ambient = ambient ?? throw new ArgumentNullException(nameof(ambient));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _hasher = hasher ?? throw new ArgumentNullException(nameof(hasher));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _verifier = new AuditChainVerifier(store, hasher);
    }

    public AuditLedgerEntry AppendTransactional(AuditWriteRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var caller = _ambient.RequireCurrent();
        var normTenant = caller.TenantId;

        lock (_appendSync)
        {
            var head = _store.AuditHeads.Find(normTenant);
            var prevHash = head?.TailHash ?? _hasher.ComputeGenesisHash(normTenant);
            var nextSeq = (head?.LastSequenceNumber ?? 0L) + 1L;
            var now = _clock.UtcNow;
            var orderedChanges = request.Changes
                .OrderBy(static c => c.FieldPath, StringComparer.Ordinal)
                .ToArray();

            var entryHash = _hasher.ComputeEntryHash(
                normalizedTenantId: normTenant,
                sequenceNumber: nextSeq,
                prevHash: prevHash,
                category: request.Category,
                actionName: request.ActionName,
                aggregateId: request.AggregateId,
                resourceMnemonic: request.ResourceMnemonic,
                actorId: caller.ActorId,
                delegatedFromActorId: caller.DelegatedFromActorId,
                impersonatorId: caller.ImpersonatorId,
                substitutionRuleId: caller.SubstitutionRuleId,
                correlationId: caller.CorrelationId,
                oldRowVersion: request.OldRowVersion,
                newRowVersion: request.NewRowVersion,
                occurredAtUtc: now,
                changes: orderedChanges);

            var record = new AuditLedgerRecord(
                TenantId: normTenant,
                SequenceNumber: nextSeq,
                EntryId: $"aud-{normTenant}-{nextSeq:D8}",
                Category: request.Category,
                ActionName: request.ActionName,
                AggregateId: request.AggregateId,
                ResourceMnemonic: request.ResourceMnemonic,
                ActorId: caller.ActorId,
                DelegatedFromActorId: caller.DelegatedFromActorId,
                ImpersonatorId: caller.ImpersonatorId,
                SubstitutionRuleId: caller.SubstitutionRuleId,
                CorrelationId: caller.CorrelationId,
                OldRowVersion: request.OldRowVersion,
                NewRowVersion: request.NewRowVersion,
                OccurredAtUtc: now,
                Changes: orderedChanges,
                PrevHash: prevHash,
                EntryHash: entryHash);

            var updatedHead = new TenantAuditHeadRecord(
                TenantId: normTenant,
                LastSequenceNumber: nextSeq,
                TailHash: entryHash,
                UpdatedAtUtc: now);

            _store.AuditEntries.Upsert(record.CompositeKey, record);
            _store.AuditHeads.Upsert(normTenant, updatedHead);

            return MapToDto(record);
        }
    }

    public AuditChainVerificationResult VerifyChain(string tenantId, bool throwOnCorruption = true)
    {
        _ambient.EnsureTenantMatch(tenantId);
        return _verifier.VerifyTenantChain(MnemonicNormalizer.NormalizeTenantId(tenantId), throwOnCorruption);
    }

    internal static AuditLedgerEntry MapToDto(AuditLedgerRecord r) => new(
        r.TenantId,
        r.SequenceNumber,
        r.EntryId,
        r.Category,
        r.ActionName,
        r.AggregateId,
        r.ResourceMnemonic,
        r.ActorId,
        r.DelegatedFromActorId,
        r.ImpersonatorId,
        r.SubstitutionRuleId,
        r.CorrelationId,
        r.OldRowVersion,
        r.NewRowVersion,
        r.OccurredAtUtc,
        r.Changes,
        r.PrevHash,
        r.EntryHash);
}
