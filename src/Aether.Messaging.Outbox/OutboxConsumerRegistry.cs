using Aether.Messaging.Abstractions;

namespace Aether.Messaging.Outbox;

public sealed class OutboxConsumerRegistry : IOutboxConsumerRegistry
{
    private readonly object _gate = new();
    private readonly List<IOutboxConsumer> _consumers = new();

    public void Register(IOutboxConsumer consumer)
    {
        ArgumentNullException.ThrowIfNull(consumer);
        if (string.IsNullOrWhiteSpace(consumer.ConsumerName))
        {
            throw new ArgumentException("ConsumerName cannot be blank.", nameof(consumer));
        }

        lock (_gate)
        {
            var existingIdx = _consumers.FindIndex(c =>
                string.Equals(c.ConsumerName, consumer.ConsumerName, StringComparison.Ordinal));
            if (existingIdx >= 0)
            {
                _consumers[existingIdx] = consumer;
            }
            else
            {
                _consumers.Add(consumer);
            }
        }
    }

    public IReadOnlyList<IOutboxConsumer> ResolveForEventType(string eventType)
    {
        lock (_gate)
        {
            return _consumers
                .Where(c => c.SubscribedEventTypes.Contains("*")
                    || c.SubscribedEventTypes.Contains(eventType))
                .OrderBy(static c => c.ConsumerName, StringComparer.Ordinal)
                .ToArray();
        }
    }
}
