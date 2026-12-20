using System.Text.Json;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace Shared.Common.Messaging;

public sealed record RabbitMqSubscription(
    string QueueName,
    string RoutingKey,
    Func<ReadOnlyMemory<byte>, IReadOnlyBasicProperties, CancellationToken, Task> Handler);

public abstract class RabbitMqConsumerWorker(
    RabbitMqConnectionProvider connectionProvider,
    ILogger logger) : BackgroundService
{
    public static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    protected abstract IReadOnlyList<RabbitMqSubscription> GetSubscriptions();

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!connectionProvider.Options.IsConfigured())
        {
            logger.LogInformation("RabbitMQ consumer {Worker} skipped because RabbitMq:Enabled is false.", GetType().Name);
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            IChannel? channel = null;
            try
            {
                var connection = await connectionProvider.GetConnectionAsync(stoppingToken);
                if (connection is null)
                {
                    await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
                    continue;
                }

                channel = await connection.CreateChannelAsync(cancellationToken: stoppingToken);
                await RabbitMqTopology.DeclareExchangesAsync(channel, connectionProvider.Options, stoppingToken);
                await channel.BasicQosAsync(
                    prefetchSize: 0,
                    prefetchCount: connectionProvider.Options.PrefetchCount,
                    global: false,
                    cancellationToken: stoppingToken);

                var subscriptions = GetSubscriptions();
                foreach (var subscription in subscriptions)
                {
                    await RabbitMqTopology.DeclareQueueWithDlqAsync(
                        channel,
                        connectionProvider.Options,
                        subscription.QueueName,
                        subscription.RoutingKey,
                        stoppingToken);

                    var consumer = new AsyncEventingBasicConsumer(channel);
                    consumer.ReceivedAsync += async (_, args) =>
                    {
                        await HandleDeliveryAsync(channel, subscription, args, stoppingToken);
                    };

                    await channel.BasicConsumeAsync(
                        queue: subscription.QueueName,
                        autoAck: false,
                        consumer: consumer,
                        cancellationToken: stoppingToken);
                }

                logger.LogInformation(
                    "RabbitMQ consumer {Worker} listening on {Count} queues.",
                    GetType().Name,
                    subscriptions.Count);

                await Task.Delay(Timeout.Infinite, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "RabbitMQ consumer {Worker} encountered an error; reconnecting in 5s.", GetType().Name);
                await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
            }
            finally
            {
                if (channel is not null)
                {
                    await channel.DisposeAsync();
                }
            }
        }
    }

    private async Task HandleDeliveryAsync(
        IChannel channel,
        RabbitMqSubscription subscription,
        BasicDeliverEventArgs args,
        CancellationToken ct)
    {
        try
        {
            await subscription.Handler(args.Body, args.BasicProperties, ct);
            await channel.BasicAckAsync(args.DeliveryTag, multiple: false, cancellationToken: ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            await channel.BasicNackAsync(args.DeliveryTag, multiple: false, requeue: true, cancellationToken: CancellationToken.None);
        }
        catch (JsonException ex)
        {
            logger.LogWarning(
                ex,
                "Invalid JSON message on queue {Queue}; routing directly to DLQ.",
                subscription.QueueName);
            await channel.BasicNackAsync(args.DeliveryTag, multiple: false, requeue: false, cancellationToken: ct);
        }
        catch (Exception ex)
        {
            var retries = RabbitMqTopology.GetRetryCount(args.BasicProperties);
            if (retries < connectionProvider.Options.MaxRetryCount)
            {
                var nextRetry = retries + 1;
                var headers = args.BasicProperties.Headers is null
                    ? new Dictionary<string, object?>()
                    : new Dictionary<string, object?>(args.BasicProperties.Headers);
                headers[RabbitMqRoutingKeys.RetryHeader] = nextRetry;

                var retryProps = new BasicProperties
                {
                    ContentType = args.BasicProperties.ContentType ?? "application/json",
                    DeliveryMode = DeliveryModes.Persistent,
                    MessageId = args.BasicProperties.MessageId,
                    Type = args.BasicProperties.Type,
                    Headers = headers
                };

                await channel.BasicPublishAsync(
                    exchange: string.Empty,
                    routingKey: subscription.QueueName,
                    mandatory: false,
                    basicProperties: retryProps,
                    body: args.Body,
                    cancellationToken: ct);

                await channel.BasicAckAsync(args.DeliveryTag, multiple: false, cancellationToken: ct);
                logger.LogWarning(
                    ex,
                    "Failed to process message on queue {Queue}; scheduled retry {Retry}/{Max}.",
                    subscription.QueueName,
                    nextRetry,
                    connectionProvider.Options.MaxRetryCount);
                return;
            }

            logger.LogError(
                ex,
                "Exceeded max retries ({Max}) on queue {Queue}; routing message to DLQ.",
                connectionProvider.Options.MaxRetryCount,
                subscription.QueueName);
            await channel.BasicNackAsync(args.DeliveryTag, multiple: false, requeue: false, cancellationToken: ct);
        }
    }
}
