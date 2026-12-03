using Aether.Abstractions;
using Aether.Messaging.Abstractions;
using Aether.Persistence;

namespace Aether.Messaging.Outbox;

public sealed class TransactionalInboxStore : IInboxStore
{
    private readonly AetherTransactionalStore _store;
    private readonly ISystemClock _clock;

    public TransactionalInboxStore(AetherTransactionalStore store, ISystemClock clock)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
    }

    public bool HasProcessed(string normalizedTenantId, string consumerName, string messageId)
    {
        var key = InboxDedupRecord.BuildCompositeKey(normalizedTenantId, consumerName, messageId);
        return _store.InboxReceipts.Find(key) is not null;
    }

    public void MarkProcessed(string normalizedTenantId, string consumerName, string messageId, string correlationId)
    {
        var record = new InboxDedupRecord(
            TenantId: normalizedTenantId,
            ConsumerName: consumerName.Trim(),
            MessageId: messageId.Trim(),
            ProcessedAtUtc: _clock.UtcNow,
            CorrelationId: correlationId);

        _store.InboxReceipts.Upsert(record.CompositeKey, record);
    }
}
