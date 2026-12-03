using Aether.Abstractions;

namespace Aether.Messaging.Abstractions;

public sealed record OutboxMessageEnvelope(
    string MessageId,
    string TenantId,
    string EventType,
    string AggregateId,
    string ResourceMnemonic,
    string PayloadJson,
    string SignedScopeToken,
    string CorrelationId,
    DateTimeOffset CreatedAtUtc,
    int DeliveryAttempt);

public sealed record DispatchBatchSummary(
    int ExaminedMessages,
    int CompletedMessages,
    int SucceededConsumerDeliveries,
    int SkippedInboxDuplicates,
    int ScheduledRetries,
    int DeadLetteredDeliveries);
