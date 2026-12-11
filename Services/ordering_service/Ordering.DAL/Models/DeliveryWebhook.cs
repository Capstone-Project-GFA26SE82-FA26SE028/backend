#nullable disable
using System;

namespace Ordering.DAL.Models;

public partial class DeliveryWebhook
{
    public Guid DeliveryWebhookId { get; set; }

    public string Provider { get; set; }

    public string EventId { get; set; }

    public string EventType { get; set; }

    public string ExternalOrderId { get; set; }

    public long? EventTimestamp { get; set; }

    public string Payload { get; set; }

    public DateTime ProcessedAt { get; set; }
}
