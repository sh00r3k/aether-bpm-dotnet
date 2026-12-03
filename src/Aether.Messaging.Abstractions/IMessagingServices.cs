using Aether.Abstractions;

namespace Aether.Messaging.Abstractions;

public interface IOutboxConsumer
{
    string ConsumerName { get; }
    IReadOnlySet<string> SubscribedEventTypes { get; }
    void Handle(OutboxMessageEnvelope envelope, IUnitOfWorkSession consumerSession);
}

public interface IOutboxConsumerRegistry
{
    void Register(IOutboxConsumer consumer);
    IReadOnlyList<IOutboxConsumer> ResolveForEventType(string eventType);
}

public interface IOutboxPublisher
{
    string Enqueue<TPayload>(
        string eventType,
        string aggregateId,
        string resourceMnemonic,
        TPayload payload);
}

public interface IInboxStore
{
    bool HasProcessed(string normalizedTenantId, string consumerName, string messageId);
    void MarkProcessed(string normalizedTenantId, string consumerName, string messageId, string correlationId);
}

public interface IDeadLetterService
{
    IReadOnlyList<DeadLetterItem> ListDeadLetters(string? consumerName = null);
    DeadLetterItem RequeueDeadLetter(string deadLetterId);
}

public interface IOutboxDispatcher
{
    DispatchBatchSummary DispatchDueMessages(int maxMessages = 100);
}
