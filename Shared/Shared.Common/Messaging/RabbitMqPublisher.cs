using System.Text.Json;
using Microsoft.Extensions.Logging;
using RabbitMQ.Client;

namespace Shared.Common.Messaging;

public sealed class RabbitMqPublisher(
    RabbitMqConnectionProvider connectionProvider,
    ILogger<RabbitMqPublisher> logger) : IMessageBrokerPublisher
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public bool IsEnabled => connectionProvider.Options.IsConfigured();

    public async Task<bool> TryPublishAsync<T>(string routingKey, T payload, Guid? messageId = null, CancellationToken ct = default)
    {
        if (!IsEnabled || string.IsNullOrWhiteSpace(routingKey))
        {
            return false;
        }

        try
        {
            var connection = await connectionProvider.GetConnectionAsync(ct);
            if (connection is null)
            {
                return false;
            }

            await using var channel = await connection.CreateChannelAsync(cancellationToken: ct);
            var body = JsonSerializer.SerializeToUtf8Bytes(payload, JsonOptions);
            var properties = new BasicProperties
            {
                ContentType = "application/json",
                DeliveryMode = DeliveryModes.Persistent,
                MessageId = (messageId ?? Guid.NewGuid()).ToString("N"),
                Type = typeof(T).Name,
                Timestamp = new AmqpTimestamp(DateTimeOffset.UtcNow.ToUnixTimeSeconds())
            };

            await channel.BasicPublishAsync(
                exchange: connectionProvider.Options.Exchange,
                routingKey: routingKey,
                mandatory: false,
                basicProperties: properties,
                body: body,
                cancellationToken: ct);

            return true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogWarning(
                ex,
                "Failed to publish RabbitMQ message for routing key {RoutingKey}.",
                routingKey);
            return false;
        }
    }
}
