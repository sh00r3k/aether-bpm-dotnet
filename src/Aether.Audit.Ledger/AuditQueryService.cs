using Aether.Abstractions;
using Aether.Ambient;
using Aether.Audit.Abstractions;
using Aether.Persistence;

namespace Aether.Audit.Ledger;

public sealed class AuditQueryService : IAuditQueryService
{
    private readonly IAmbientScopeManager _ambient;
    private readonly AetherTransactionalStore _store;

    public AuditQueryService(IAmbientScopeManager ambient, AetherTransactionalStore store)
    {
        _ambient = ambient ?? throw new ArgumentNullException(nameof(ambient));
        _store = store ?? throw new ArgumentNullException(nameof(store));
    }

    public PageSlice<AuditLedgerEntry> QueryEntries(AuditQueryFilter filter, PageRequest? page = null)
    {
        ArgumentNullException.ThrowIfNull(filter);
        var caller = _ambient.RequireCurrent();

        var matches = _store.AuditEntries
            .SnapshotAll(e =>
                string.Equals(e.TenantId, caller.TenantId, StringComparison.OrdinalIgnoreCase)
                && (string.IsNullOrWhiteSpace(filter.AggregateId)
                    || string.Equals(e.AggregateId, filter.AggregateId.Trim(), StringComparison.Ordinal))
                && (string.IsNullOrWhiteSpace(filter.ActorId)
                    || string.Equals(e.ActorId, filter.ActorId.Trim(), StringComparison.Ordinal))
                && (string.IsNullOrWhiteSpace(filter.DelegatedFromActorId)
                    || string.Equals(e.DelegatedFromActorId, filter.DelegatedFromActorId.Trim(), StringComparison.Ordinal))
                && (string.IsNullOrWhiteSpace(filter.CorrelationId)
                    || string.Equals(e.CorrelationId, filter.CorrelationId.Trim(), StringComparison.Ordinal)))
            .OrderBy(static e => e.SequenceNumber)
            .Select(TransactionalAuditLedgerStore.MapToDto)
            .ToArray();

        return PageSlice<AuditLedgerEntry>.FromOrdered(matches, page);
    }
}
