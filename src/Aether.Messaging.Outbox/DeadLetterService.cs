using Aether.Abstractions;
using Aether.Ambient;
using Aether.Messaging.Abstractions;
using Aether.Persistence;

namespace Aether.Messaging.Outbox;

public sealed class DeadLetterService : IDeadLetterService
{
    private readonly IAmbientScopeManager _ambient;
    private readonly AetherTransactionalStore _store;
    private readonly ISystemClock _clock;

    public DeadLetterService(
        IAmbientScopeManager ambient,
        AetherTransactionalStore store,
        ISystemClock clock)
    {
        _ambient = ambient ?? throw new ArgumentNullException(nameof(ambient));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
    }

    public IReadOnlyList<DeadLetterItem> ListDeadLetters(string? consumerName = null)
    {
        var caller = _ambient.RequireCurrent();
        return _store.DeadLetters
            .SnapshotAll(dl =>
                string.Equals(dl.TenantId, caller.TenantId, StringComparison.OrdinalIgnoreCase)
                && (string.IsNullOrWhiteSpace(consumerName)
                    || string.Equals(dl.ConsumerName, consumerName.Trim(), StringComparison.Ordinal)))
            .OrderBy(static dl => dl.QuarantinedAtUtc)
            .Select(MapToItem)
            .ToArray();
    }

    public DeadLetterItem RequeueDeadLetter(string deadLetterId)
    {
        if (string.IsNullOrWhiteSpace(deadLetterId))
        {
            throw DomainException.NotFound("DeadLetter", string.Empty);
        }

        var caller = _ambient.RequireCurrent();
        var dl = _store.DeadLetters.Find(deadLetterId.Trim());
        if (dl is null)
        {
            throw DomainException.NotFound("DeadLetter", deadLetterId);
        }

        _ambient.EnsureTenantMatch(dl.TenantId);

        var outboxMsg = _store.OutboxMessages.Find(dl.MessageId)
            ?? throw DomainException.NotFound("OutboxMessage", dl.MessageId);

        var updatedConsumers = new Dictionary<string, ConsumerDeliveryStateRecord>(
            outboxMsg.ConsumerStates,
            StringComparer.Ordinal)
        {
            [dl.ConsumerName] = new ConsumerDeliveryStateRecord(
                ConsumerName: dl.ConsumerName,
                Status: OutboxDeliveryStatus.Pending,
                AttemptCount: 0,
                NextRetryAtUtc: _clock.UtcNow,
                LastErrorCode: null,
                LastErrorMessage: null),
        };

        var requeuedMsg = outboxMsg with
        {
            OverallStatus = OutboxDeliveryStatus.Pending,
            NextAttemptAtUtc = _clock.UtcNow,
            ConsumerStates = updatedConsumers,
        };

        var inboxKey = InboxDedupRecord.BuildCompositeKey(dl.TenantId, dl.ConsumerName, dl.MessageId);
        _store.InboxReceipts.Remove(inboxKey);
        _store.OutboxMessages.Upsert(requeuedMsg.MessageId, requeuedMsg);
        _store.DeadLetters.Remove(dl.DeadLetterId);

        return MapToItem(dl);
    }

    internal static DeadLetterItem MapToItem(DeadLetterEntryRecord r) => new(
        r.DeadLetterId,
        r.MessageId,
        r.TenantId,
        r.ConsumerName,
        r.EventType,
        r.AggregateId,
        r.ResourceMnemonic,
        r.PayloadJson,
        r.CorrelationId,
        r.AttemptCount,
        r.LastErrorCode,
        r.LastErrorMessage,
        r.QuarantinedAtUtc);
}
