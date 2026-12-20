using System.Text.Json;
using Identity.BLL.Interfaces;
using RabbitMQ.Client;
using Shared.Common.Messaging;
using Shared.Common.Notifications;

namespace Identity.API.Workers;

public sealed class RabbitMqNotificationConsumer(
    RabbitMqConnectionProvider connectionProvider,
    IServiceScopeFactory scopes,
    ILogger<RabbitMqNotificationConsumer> logger) : RabbitMqConsumerWorker(connectionProvider, logger)
{
    protected override IReadOnlyList<RabbitMqSubscription> GetSubscriptions()
    {
        return
        [
            new RabbitMqSubscription(
                RabbitMqRoutingKeys.QueueIdentityNotificationPublish,
                RabbitMqRoutingKeys.NotificationPublish,
                HandlePublishAsync)
        ];
    }

    private async Task HandlePublishAsync(ReadOnlyMemory<byte> body, IReadOnlyBasicProperties props, CancellationToken ct)
    {
        var payload = JsonSerializer.Deserialize<NotificationEvent>(body.Span, JsonOptions)
            ?? throw new JsonException("Empty notification event payload.");

        using var scope = scopes.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<INotificationService>();
        await service.Publish(payload, ct);
    }
}
