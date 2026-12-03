using Aether.Abstractions;
using Aether.Ambient;
using Aether.Messaging.Abstractions;
using Aether.Persistence;

namespace Aether.Messaging.Outbox;

public sealed class OutboxBackgroundDispatcher : IOutboxDispatcher
{
    private readonly IAmbientScopeManager _ambient;
    private readonly AetherTransactionalStore _store;
    private readonly IOutboxConsumerRegistry _registry;
    private readonly IInboxStore _inbox;
    private readonly OutboxRetryOptions _retryOptions;
    private readonly ISystemClock _clock;

    public OutboxBackgroundDispatcher(
        IAmbientScopeManager ambient,
        AetherTransactionalStore store,
        IOutboxConsumerRegistry registry,
        IInboxStore inbox,
        OutboxRetryOptions retryOptions,
        ISystemClock clock)
    {
        _ambient = ambient ?? throw new ArgumentNullException(nameof(ambient));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _registry = registry ?? throw new ArgumentNullException(nameof(registry));
        _inbox = inbox ?? throw new ArgumentNullException(nameof(inbox));
        _retryOptions = retryOptions ?? new OutboxRetryOptions();
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
    }

    public DispatchBatchSummary DispatchDueMessages(int maxMessages = 100)
    {
        var limit = Math.Clamp(maxMessages, 1, 1000);
        var now = _clock.UtcNow;
        var activeCallerTenant = _ambient.Current?.TenantId;

        var dueMessages = _store.OutboxMessages
            .SnapshotAll(m =>
                (m.OverallStatus == OutboxDeliveryStatus.Pending || m.OverallStatus == OutboxDeliveryStatus.RetryScheduled)
                && (!m.NextAttemptAtUtc.HasValue || m.NextAttemptAtUtc.Value <= now)
                && (activeCallerTenant is null || string.Equals(m.TenantId, activeCallerTenant, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(static m => m.CreatedAtUtc)
            .ThenBy(static m => m.MessageId, StringComparer.Ordinal)
            .Take(limit)
            .ToArray();

        int examined = 0;
        int completedMessages = 0;
        int succeededDeliveries = 0;
        int skippedDuplicates = 0;
        int scheduledRetries = 0;
        int deadLettered = 0;

        foreach (var message in dueMessages)
        {
            examined++;
            var consumers = _registry.ResolveForEventType(message.EventType);
            var consumerStates = new Dictionary<string, ConsumerDeliveryStateRecord>(
                message.ConsumerStates,
                StringComparer.Ordinal);

            foreach (var c in consumers)
            {
                if (!consumerStates.ContainsKey(c.ConsumerName))
                {
                    consumerStates[c.ConsumerName] = new ConsumerDeliveryStateRecord(
                        c.ConsumerName,
                        OutboxDeliveryStatus.Pending,
                        0,
                        null,
                        null,
                        null);
                }
            }

            if (consumers.Count == 0)
            {
                PersistMessageState(message with
                {
                    OverallStatus = OutboxDeliveryStatus.Completed,
                    NextAttemptAtUtc = null,
                    ConsumerStates = consumerStates,
                });
                completedMessages++;
                continue;
            }

            IDisposable? restoredScope = null;
            try
            {
                restoredScope = _ambient.RestoreTokenScope(message.SignedScopeToken, enforceExpiration: false);
            }
            catch (DomainException tokenEx)
            {
                foreach (var consumer in consumers)
                {
                    var prior = consumerStates[consumer.ConsumerName];
                    if (prior.Status is OutboxDeliveryStatus.Completed or OutboxDeliveryStatus.DeadLettered)
                    {
                        continue;
                    }

                    consumerStates[consumer.ConsumerName] = new ConsumerDeliveryStateRecord(
                        consumer.ConsumerName,
                        OutboxDeliveryStatus.DeadLettered,
                        prior.AttemptCount + 1,
                        null,
                        tokenEx.ErrorCode,
                        tokenEx.Message);
                    QuarantineDeadLetter(message, consumer.ConsumerName, prior.AttemptCount + 1, tokenEx.ErrorCode, tokenEx.Message);
                    deadLettered++;
                }

                PersistMessageState(message with
                {
                    OverallStatus = OutboxDeliveryStatus.DeadLettered,
                    NextAttemptAtUtc = null,
                    ConsumerStates = consumerStates,
                });
                continue;
            }

            using (restoredScope)
            {
                foreach (var consumer in consumers)
                {
                    var state = consumerStates[consumer.ConsumerName];
                    if (state.Status == OutboxDeliveryStatus.DeadLettered)
                    {
                        continue;
                    }

                    if (_inbox.HasProcessed(message.TenantId, consumer.ConsumerName, message.MessageId))
                    {
                        consumerStates[consumer.ConsumerName] = state with
                        {
                            Status = OutboxDeliveryStatus.Completed,
                            NextRetryAtUtc = null,
                        };
                        skippedDuplicates++;
                        continue;
                    }

                    if (state.Status == OutboxDeliveryStatus.Completed)
                    {
                        continue;
                    }

                    if (state.NextRetryAtUtc.HasValue && state.NextRetryAtUtc.Value > _clock.UtcNow)
                    {
                        continue;
                    }

                    var attemptNumber = state.AttemptCount + 1;
                    var envelope = new OutboxMessageEnvelope(
                        MessageId: message.MessageId,
                        TenantId: message.TenantId,
                        EventType: message.EventType,
                        AggregateId: message.AggregateId,
                        ResourceMnemonic: message.ResourceMnemonic,
                        PayloadJson: message.PayloadJson,
                        SignedScopeToken: message.SignedScopeToken,
                        CorrelationId: message.CorrelationId,
                        CreatedAtUtc: message.CreatedAtUtc,
                        DeliveryAttempt: attemptNumber);

                    using var consumerUow = _store.UnitOfWork.BeginRequiresNew();
                    try
                    {
                        consumer.Handle(envelope, consumerUow);
                        _inbox.MarkProcessed(message.TenantId, consumer.ConsumerName, message.MessageId, message.CorrelationId);
                        consumerUow.Commit();

                        consumerStates[consumer.ConsumerName] = new ConsumerDeliveryStateRecord(
                            ConsumerName: consumer.ConsumerName,
                            Status: OutboxDeliveryStatus.Completed,
                            AttemptCount: attemptNumber,
                            NextRetryAtUtc: null,
                            LastErrorCode: null,
                            LastErrorMessage: null);
                        succeededDeliveries++;
                    }
                    catch (Exception ex)
                    {
                        consumerUow.Rollback();
                        var errorCode = ex is DomainException dex
                            ? dex.ErrorCode
                            : AetherErrorCodes.PermanentDownstream;

                        var canRetry = AetherErrorCodes.IsRetryableOutboxFailure(errorCode)
                            && attemptNumber < Math.Max(1, _retryOptions.MaxAttempts);

                        if (canRetry)
                        {
                            var nextAt = _clock.UtcNow.Add(_retryOptions.ComputeDelayForAttempt(attemptNumber));
                            consumerStates[consumer.ConsumerName] = new ConsumerDeliveryStateRecord(
                                ConsumerName: consumer.ConsumerName,
                                Status: OutboxDeliveryStatus.RetryScheduled,
                                AttemptCount: attemptNumber,
                                NextRetryAtUtc: nextAt,
                                LastErrorCode: errorCode,
                                LastErrorMessage: ex.Message);
                            scheduledRetries++;
                        }
                        else
                        {
                            consumerStates[consumer.ConsumerName] = new ConsumerDeliveryStateRecord(
                                ConsumerName: consumer.ConsumerName,
                                Status: OutboxDeliveryStatus.DeadLettered,
                                AttemptCount: attemptNumber,
                                NextRetryAtUtc: null,
                                LastErrorCode: errorCode,
                                LastErrorMessage: ex.Message);
                            QuarantineDeadLetter(message, consumer.ConsumerName, attemptNumber, errorCode, ex.Message);
                            deadLettered++;
                        }
                    }
                }
            }

            var (overallStatus, earliestRetry) = RollupOverallState(consumerStates.Values);
            PersistMessageState(message with
            {
                OverallStatus = overallStatus,
                NextAttemptAtUtc = earliestRetry,
                ConsumerStates = consumerStates,
            });

            if (overallStatus == OutboxDeliveryStatus.Completed)
            {
                completedMessages++;
            }
        }

        return new DispatchBatchSummary(
            ExaminedMessages: examined,
            CompletedMessages: completedMessages,
            SucceededConsumerDeliveries: succeededDeliveries,
            SkippedInboxDuplicates: skippedDuplicates,
            ScheduledRetries: scheduledRetries,
            DeadLetteredDeliveries: deadLettered);
    }

    private void PersistMessageState(OutboxMessageRecord updated)
    {
        using var sysUow = _store.UnitOfWork.BeginRequiresNew();
        _store.OutboxMessages.Upsert(updated.MessageId, updated);
        sysUow.Commit();
    }

    private void QuarantineDeadLetter(
        OutboxMessageRecord msg,
        string consumerName,
        int attemptCount,
        string errorCode,
        string errorMessage)
    {
        using var sysUow = _store.UnitOfWork.BeginRequiresNew();
        var dlId = $"dlq-{msg.MessageId}-{consumerName}";
        var entry = new DeadLetterEntryRecord(
            DeadLetterId: dlId,
            MessageId: msg.MessageId,
            TenantId: msg.TenantId,
            ConsumerName: consumerName,
            EventType: msg.EventType,
            AggregateId: msg.AggregateId,
            ResourceMnemonic: msg.ResourceMnemonic,
            PayloadJson: msg.PayloadJson,
            SignedScopeToken: msg.SignedScopeToken,
            CorrelationId: msg.CorrelationId,
            AttemptCount: attemptCount,
            LastErrorCode: errorCode,
            LastErrorMessage: errorMessage,
            QuarantinedAtUtc: _clock.UtcNow);
        _store.DeadLetters.Upsert(dlId, entry);
        sysUow.Commit();
    }

    private static (OutboxDeliveryStatus Status, DateTimeOffset? NextRetry) RollupOverallState(
        IEnumerable<ConsumerDeliveryStateRecord> states)
    {
        var list = states.ToArray();
        if (list.All(static s => s.Status == OutboxDeliveryStatus.Completed))
        {
            return (OutboxDeliveryStatus.Completed, null);
        }

        var retryTimes = list
            .Where(static s => s.Status is OutboxDeliveryStatus.RetryScheduled or OutboxDeliveryStatus.Pending)
            .Select(static s => s.NextRetryAtUtc)
            .Where(static t => t.HasValue)
            .Select(static t => t!.Value)
            .ToArray();

        if (list.Any(static s => s.Status is OutboxDeliveryStatus.Pending or OutboxDeliveryStatus.RetryScheduled))
        {
            var nextAt = retryTimes.Length > 0 ? retryTimes.Min() : (DateTimeOffset?)null;
            return (OutboxDeliveryStatus.RetryScheduled, nextAt);
        }

        return (OutboxDeliveryStatus.DeadLettered, null);
    }
}
