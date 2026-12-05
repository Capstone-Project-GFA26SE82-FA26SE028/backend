namespace ApiGateway.Realtime;

public sealed class TableSessionOrdersRealtimeEvent
{
    public Guid TableSessionId { get; set; }

    public Guid? OrderId { get; set; }

    public string Action { get; set; } = string.Empty;
}

public sealed class TableSessionServiceRequestRealtimeEvent
{
    public Guid TableSessionId { get; set; }

    public Guid? ServiceRequestId { get; set; }

    public string Status { get; set; } = string.Empty;

    public string Type { get; set; } = string.Empty;

    public string Action { get; set; } = string.Empty;
}

public sealed class TableSessionBillingRealtimeEvent
{
    public Guid TableSessionId { get; set; }

    public Guid? CheckoutId { get; set; }

    public Guid? BillId { get; set; }

    public string Action { get; set; } = string.Empty;
}
