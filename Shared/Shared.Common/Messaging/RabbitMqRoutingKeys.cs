namespace Shared.Common.Messaging;

public static class RabbitMqRoutingKeys
{
    public const string RealtimeCashier = "realtime.cashier";

    public const string RealtimeTakeaway = "realtime.takeaway";

    public const string RealtimeReservation = "realtime.reservation";

    public const string RealtimeLoyalty = "realtime.loyalty";

    public const string RealtimeIdentity = "realtime.identity";

    public const string RealtimeNotification = "realtime.notification";

    public const string NotificationPublish = "notification.publish";

    public const string QueueGatewayCashier = "gateway.realtime.cashier";

    public const string QueueGatewayTakeaway = "gateway.realtime.takeaway";

    public const string QueueGatewayReservation = "gateway.realtime.reservation";

    public const string QueueGatewayLoyalty = "gateway.realtime.loyalty";

    public const string QueueGatewayIdentity = "gateway.realtime.identity";

    public const string QueueGatewayNotification = "gateway.realtime.notification";

    public const string QueueIdentityNotificationPublish = "identity.notification.publish";

    public const string RetryHeader = "x-retry-count";
}
