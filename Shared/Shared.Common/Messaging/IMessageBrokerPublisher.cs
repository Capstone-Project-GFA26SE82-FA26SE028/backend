namespace Shared.Common.Messaging;

public interface IMessageBrokerPublisher
{
    bool IsEnabled { get; }

    Task<bool> TryPublishAsync<T>(string routingKey, T payload, Guid? messageId = null, CancellationToken ct = default);
}
