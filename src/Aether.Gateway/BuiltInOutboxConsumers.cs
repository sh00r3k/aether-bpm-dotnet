using System.Collections.Concurrent;
using System.Collections.Frozen;
using Aether.Abstractions;
using Aether.Ambient;
using Aether.Audit.Abstractions;
using Aether.Caching.Abstractions;
using Aether.Metadata.Abstractions;
using Aether.Messaging.Abstractions;
using Aether.Persistence;

namespace Aether.Gateway;

public sealed class ReadModelProjectionOutboxConsumer : IOutboxConsumer
{
    private static readonly FrozenSet<string> Supported = new[]
    {
        IntegrationEventTypes.DocumentSubmitted,
        IntegrationEventTypes.WorkflowVoteRecorded,
        IntegrationEventTypes.DocumentApproved,
        IntegrationEventTypes.DocumentRejected,
        IntegrationEventTypes.WorkflowEscalated,
    }.ToFrozenSet(StringComparer.Ordinal);

    private readonly IAmbientScopeManager _ambient;
    private readonly AetherTransactionalStore _store;
    private readonly ITwoTierCacheEngine _cache;
    private readonly ISystemClock _clock;

    public string ConsumerName => "builtin.read_model_projection";
    public IReadOnlySet<string> SubscribedEventTypes => Supported;

    public ReadModelProjectionOutboxConsumer(
        IAmbientScopeManager ambient,
        AetherTransactionalStore store,
        ITwoTierCacheEngine cache,
        ISystemClock clock)
    {
        _ambient = ambient ?? throw new ArgumentNullException(nameof(ambient));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _cache = cache ?? throw new ArgumentNullException(nameof(cache));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
    }

    public void Handle(OutboxMessageEnvelope envelope, IUnitOfWorkSession consumerSession)
    {
        _ambient.EnsureTenantMatch(envelope.TenantId);
        var caller = _ambient.RequireCurrent();

        var docKey = AetherTransactionalStore.TenantScopedKey(caller.TenantId, envelope.AggregateId);
        var doc = _store.Documents.Find(docKey);
        if (doc is null)
        {
            return;
        }

        WorkflowInstanceRecord? wf = null;
        if (!string.IsNullOrWhiteSpace(doc.ActiveWorkflowInstanceId))
        {
            wf = _store.Workflows.Find(AetherTransactionalStore.TenantScopedKey(caller.TenantId, doc.ActiveWorkflowInstanceId));
        }

        var activeStageCode = wf is not null && !wf.IsFinished && wf.CurrentStageIndex >= 0 && wf.CurrentStageIndex < wf.Stages.Count
            ? wf.Stages[wf.CurrentStageIndex].StageCode
            : null;
        var totalVotes = wf?.Stages.Sum(static s => s.Votes.Count) ?? 0;

        var canonicalAttrs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var kvp in doc.Attributes.Entries)
        {
            canonicalAttrs[kvp.Key] = kvp.Value.ToCanonicalString();
        }

        var projection = new DocumentProjectionRecord(
            DocumentId: doc.DocumentId,
            TenantId: doc.TenantId,
            FolderNodeId: doc.FolderNodeId,
            CardNodeId: doc.CardNodeId,
            SchemaMnemonic: doc.SchemaMnemonic,
            SchemaVersion: doc.SchemaVersion,
            Title: doc.Title,
            State: doc.State,
            LastModifiedByActorId: doc.LastModifiedByActorId,
            LastDelegatedFromActorId: doc.LastDelegatedFromActorId,
            ActiveStageCode: activeStageCode,
            TotalVotesRecorded: totalVotes,
            CanonicalAttributes: canonicalAttrs,
            DocumentRowVersion: doc.RowVersion,
            ProjectedAtUtc: _clock.UtcNow);

        _store.Projections.Upsert(docKey, projection);
        var tenantCopy = caller.TenantId;
        var docIdCopy = doc.DocumentId;
        consumerSession.RegisterPostCommit(new DelegatePostCommitHook(() =>
        {
            _cache.InvalidateTag(tenantCopy, MnemonicNormalizer.FormatCacheTag("projection-doc", docIdCopy));
        }));
    }
}

public sealed class ComplianceLedgerOutboxConsumer : IOutboxConsumer
{
    private static readonly FrozenSet<string> Supported = new[]
    {
        IntegrationEventTypes.DocumentSubmitted,
        IntegrationEventTypes.DocumentApproved,
        IntegrationEventTypes.DocumentRejected,
    }.ToFrozenSet(StringComparer.Ordinal);

    private readonly IAmbientScopeManager _ambient;
    private readonly IAuditLedgerStore _auditLedger;

    public string ConsumerName => "builtin.compliance_ledger";
    public IReadOnlySet<string> SubscribedEventTypes => Supported;

    public ComplianceLedgerOutboxConsumer(IAmbientScopeManager ambient, IAuditLedgerStore auditLedger)
    {
        _ambient = ambient ?? throw new ArgumentNullException(nameof(ambient));
        _auditLedger = auditLedger ?? throw new ArgumentNullException(nameof(auditLedger));
    }

    public void Handle(OutboxMessageEnvelope envelope, IUnitOfWorkSession consumerSession)
    {
        _ambient.EnsureTenantMatch(envelope.TenantId);
        var caller = _ambient.RequireCurrent();

        var changes = new List<FieldChangeRecord>
        {
            new("integration.event_type", null, envelope.EventType, false),
            new("integration.message_id", null, envelope.MessageId, false),
            new("integration.actor", null, caller.ActorId, false),
        };

        if (!string.IsNullOrWhiteSpace(caller.DelegatedFromActorId))
        {
            changes.Add(new FieldChangeRecord("integration.delegated_from", null, caller.DelegatedFromActorId, false));
        }

        _auditLedger.AppendTransactional(new AuditWriteRequest(
            Category: AuditCategory.DownstreamIntegration,
            ActionName: $"outbox.dispatched:{envelope.EventType}",
            AggregateId: envelope.AggregateId,
            ResourceMnemonic: envelope.ResourceMnemonic,
            OldRowVersion: 0L,
            NewRowVersion: 1L,
            Changes: changes));
    }
}

public sealed class CallbackOutboxConsumer : IOutboxConsumer
{
    private readonly IAmbientScopeManager _ambient;
    private readonly Action<OutboxMessageEnvelope, AmbientFrame, IUnitOfWorkSession> _handler;
    private readonly ConcurrentQueue<(string MessageId, string TenantId, string ActorId, string? DelegatedFromActorId)> _deliveries = new();

    public string ConsumerName { get; }
    public IReadOnlySet<string> SubscribedEventTypes { get; }

    public CallbackOutboxConsumer(
        string consumerName,
        IEnumerable<string> eventTypes,
        IAmbientScopeManager ambient,
        Action<OutboxMessageEnvelope, AmbientFrame, IUnitOfWorkSession> handler)
    {
        ConsumerName = string.IsNullOrWhiteSpace(consumerName)
            ? throw new ArgumentException("Consumer name cannot be empty.", nameof(consumerName))
            : consumerName.Trim();
        SubscribedEventTypes = eventTypes.ToFrozenSet(StringComparer.Ordinal);
        _ambient = ambient ?? throw new ArgumentNullException(nameof(ambient));
        _handler = handler ?? throw new ArgumentNullException(nameof(handler));
    }

    public IReadOnlyList<(string MessageId, string TenantId, string ActorId, string? DelegatedFromActorId)> GetRecordedDeliveries() =>
        _deliveries.ToArray();

    public void Handle(OutboxMessageEnvelope envelope, IUnitOfWorkSession consumerSession)
    {
        _ambient.EnsureTenantMatch(envelope.TenantId);
        var frame = _ambient.RequireCurrent();
        _handler(envelope, frame, consumerSession);
        consumerSession.RegisterPostCommit(new DelegatePostCommitHook(() =>
        {
            _deliveries.Enqueue((envelope.MessageId, frame.TenantId, frame.ActorId, frame.DelegatedFromActorId));
        }));
    }
}
