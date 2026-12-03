using Aether.Abstractions;
using Aether.Audit.Abstractions;
using Aether.Persistence;

namespace Aether.Audit.Ledger;

public sealed class AuditChainVerifier
{
    private readonly AetherTransactionalStore _store;
    private readonly IAuditHashCalculator _hasher;

    public AuditChainVerifier(AetherTransactionalStore store, IAuditHashCalculator hasher)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _hasher = hasher ?? throw new ArgumentNullException(nameof(hasher));
    }

    public AuditChainVerificationResult VerifyTenantChain(string normalizedTenantId, bool throwOnCorruption = true)
    {
        var genesis = _hasher.ComputeGenesisHash(normalizedTenantId);
        var entries = _store.AuditEntries
            .SnapshotAll(e => string.Equals(e.TenantId, normalizedTenantId, StringComparison.OrdinalIgnoreCase))
            .OrderBy(static e => e.SequenceNumber)
            .ToArray();

        var head = _store.AuditHeads.Find(normalizedTenantId);

        if (entries.Length == 0)
        {
            if (head is not null && head.LastSequenceNumber != 0)
            {
                return Fail(normalizedTenantId, genesis, head.TailHash, head.LastSequenceNumber,
                    "Audit head sequence is non-zero while ledger has zero entries.", throwOnCorruption);
            }

            return new AuditChainVerificationResult(
                normalizedTenantId, true, 0, genesis, genesis, null, null);
        }

        var expectedPrev = genesis;
        long expectedSeq = 1L;

        foreach (var entry in entries)
        {
            if (entry.SequenceNumber != expectedSeq)
            {
                return Fail(normalizedTenantId, genesis, entry.EntryHash, entry.SequenceNumber,
                    $"Sequence gap or duplicate: expected {expectedSeq}, found {entry.SequenceNumber}.", throwOnCorruption);
            }

            if (!string.Equals(entry.PrevHash, expectedPrev, StringComparison.OrdinalIgnoreCase))
            {
                return Fail(normalizedTenantId, genesis, entry.EntryHash, entry.SequenceNumber,
                    $"PrevHash mismatch at sequence {entry.SequenceNumber}.", throwOnCorruption);
            }

            var recomputed = _hasher.ComputeEntryHash(
                entry.TenantId,
                entry.SequenceNumber,
                entry.PrevHash,
                entry.Category,
                entry.ActionName,
                entry.AggregateId,
                entry.ResourceMnemonic,
                entry.ActorId,
                entry.DelegatedFromActorId,
                entry.ImpersonatorId,
                entry.SubstitutionRuleId,
                entry.CorrelationId,
                entry.OldRowVersion,
                entry.NewRowVersion,
                entry.OccurredAtUtc,
                entry.Changes);

            if (!string.Equals(recomputed, entry.EntryHash, StringComparison.OrdinalIgnoreCase))
            {
                return Fail(normalizedTenantId, genesis, entry.EntryHash, entry.SequenceNumber,
                    $"EntryHash tamper detected at sequence {entry.SequenceNumber}.", throwOnCorruption);
            }

            expectedPrev = entry.EntryHash;
            expectedSeq++;
        }

        if (head is null || head.LastSequenceNumber != entries[^1].SequenceNumber
            || !string.Equals(head.TailHash, expectedPrev, StringComparison.OrdinalIgnoreCase))
        {
            return Fail(normalizedTenantId, genesis, expectedPrev, entries[^1].SequenceNumber,
                "Audit head pointer diverges from committed ledger tail.", throwOnCorruption);
        }

        return new AuditChainVerificationResult(
            normalizedTenantId,
            true,
            entries.Length,
            genesis,
            expectedPrev,
            null,
            null);
    }

    private static AuditChainVerificationResult Fail(
        string tenantId,
        string genesis,
        string tail,
        long seq,
        string reason,
        bool throwOnCorruption)
    {
        if (throwOnCorruption)
        {
            throw DomainException.AuditChainCorrupted(tenantId, seq, reason);
        }

        return new AuditChainVerificationResult(tenantId, false, 0, genesis, tail, seq, reason);
    }
}
