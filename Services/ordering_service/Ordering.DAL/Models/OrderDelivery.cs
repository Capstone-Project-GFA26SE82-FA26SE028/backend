#nullable disable
using System;

namespace Ordering.DAL.Models;

public partial class OrderDelivery
{
    public Guid OrderDeliveryId { get; set; }

    public Guid OrderId { get; set; }

    public Guid RestaurantId { get; set; }

    public string Provider { get; set; }

    public string ServiceType { get; set; }

    public string QuotationId { get; set; }

    public string PickupStopId { get; set; }

    public string DropoffStopId { get; set; }

    public string ExternalOrderId { get; set; }

    public string Status { get; set; }

    public decimal FeeAmount { get; set; }

    public string Currency { get; set; }

    public string ShareLink { get; set; }

    public string DriverId { get; set; }

    public string DriverName { get; set; }

    public string DriverPhone { get; set; }

    public string DriverPlate { get; set; }

    public string LastError { get; set; }

    public long? LastEventTimestamp { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime UpdatedAt { get; set; }

    public virtual Order Order { get; set; }
}
