using Aether.Abstractions;
using Aether.Ambient;
using Aether.Messaging.Abstractions;
using Aether.Persistence;

namespace Aether.Messaging.Outbox;

public sealed class TransactionalOutboxPublisher : IOutboxPublisher
{
    private readonly IAmbientScopeManager _ambient;
    private readonly AetherTransactionalStore _store;
    private readonly IOutboxConsumerRegistry _registry;
    private readonly ISystemClock _clock;

    public TransactionalOutboxPublisher(
        IAmbientScopeManager ambient,
        AetherTransactionalStore store,
        IOutboxConsumerRegistry registry,
        ISystemClock clock)
    {
        _ambient = ambient ?? throw new ArgumentNullException(nameof(ambient));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _registry = registry ?? throw new ArgumentNullException(nameof(registry));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
    }

    public string Enqueue<TPayload>(
        string eventType,
        string aggregateId,
        string resourceMnemonic,
        TPayload payload)
    {
        if (string.IsNullOrWhiteSpace(eventType))
        {
            throw new ArgumentException("EventType cannot be blank.", nameof(eventType));
        }

        var caller = _ambient.RequireCurrent();
        var signedToken = _ambient.MintCurrentScopeToken();
        var now = _clock.UtcNow;
        var messageId = $"msg-{Guid.NewGuid():N}";
        var payloadJson = IntegrationEventJson.Serialize(payload);

        var subscribers = _registry.ResolveForEventType(eventType);
        var initialStates = new Dictionary<string, ConsumerDeliveryStateRecord>(StringComparer.Ordinal);
        foreach (var sub in subscribers)
        {
            initialStates[sub.ConsumerName] = new ConsumerDeliveryStateRecord(
                ConsumerName: sub.ConsumerName,
                Status: OutboxDeliveryStatus.Pending,
                AttemptCount: 0,
                NextRetryAtUtc: null,
                LastErrorCode: null,
                LastErrorMessage: null);
        }

        var record = new OutboxMessageRecord(
            MessageId: messageId,
            TenantId: caller.TenantId,
            EventType: eventType.Trim(),
            AggregateId: aggregateId,
            ResourceMnemonic: MnemonicNormalizer.NormalizeMnemonic(resourceMnemonic),
            PayloadJson: payloadJson,
            SignedScopeToken: signedToken,
            CorrelationId: caller.CorrelationId,
            OverallStatus: OutboxDeliveryStatus.Pending,
            CreatedAtUtc: now,
            NextAttemptAtUtc: now,
            ConsumerStates: initialStates);

        _store.OutboxMessages.Upsert(messageId, record);
        return messageId;
    }
}
