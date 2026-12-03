namespace Aether.Messaging.Abstractions;

public sealed record OutboxRetryOptions(
    int MaxAttempts = 3,
    TimeSpan? InitialBackoff = null,
    double BackoffMultiplier = 2.0)
{
    public TimeSpan EffectiveInitialBackoff => InitialBackoff ?? TimeSpan.FromSeconds(15);

    public TimeSpan ComputeDelayForAttempt(int failedAttemptNumber)
    {
        var clampedAttempt = Math.Max(1, failedAttemptNumber);
        var factor = Math.Pow(Math.Max(1.0, BackoffMultiplier), clampedAttempt - 1);
        var ticks = (long)(EffectiveInitialBackoff.Ticks * factor);
        return TimeSpan.FromTicks(Math.Max(TimeSpan.FromSeconds(1).Ticks, ticks));
    }
}

public sealed record DeadLetterItem(
    string DeadLetterId,
    string MessageId,
    string TenantId,
    string ConsumerName,
    string EventType,
    string AggregateId,
    string ResourceMnemonic,
    string PayloadJson,
    string CorrelationId,
    int AttemptCount,
    string LastErrorCode,
    string LastErrorMessage,
    DateTimeOffset QuarantinedAtUtc);
