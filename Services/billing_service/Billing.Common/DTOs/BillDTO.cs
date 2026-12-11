namespace Billing.Common.DTOs;

public sealed class BillDTO
{
    public Guid BillId { get; set; }
    public Guid RestaurantId { get; set; }
    public Guid? CustomerRef { get; set; }
    public string BillNumber { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public string Currency { get; set; } = string.Empty;
    public decimal SubTotal { get; set; }
    public decimal DiscountAmount { get; set; }
    public decimal VatRateSnapshot { get; set; }
    public decimal ServiceRateSnapshot { get; set; }
    public decimal VatAmount { get; set; }
    public decimal ServiceAmount { get; set; }
    public decimal TotalAmount { get; set; }
    public decimal AmountPaid { get; set; }
    public decimal RemainingAmount { get; set; }
    public decimal RoundingAdjustment { get; set; }
    public string SourceStatus { get; set; } = "NotChecked";
    public string Version { get; set; } = string.Empty;
    public bool HasCompleteCogs { get; set; }
    public List<string> Warnings { get; set; } = [];
    public List<BillAdjustmentDTO> Adjustments { get; set; } = [];
    public List<BillLineDTO> Items { get; set; } = [];
}

public sealed class BillLineDTO
{
    public Guid BillLineId { get; set; }
    public Guid OrderItemRef { get; set; }
    public Guid TableSessionRef { get; set; }
    public Guid OriginalTableRef { get; set; }
    public Guid? ComboGroupRef { get; set; }
    public BillItemSnapshot Item { get; set; } = new();
    public decimal Quantity { get; set; }
    public decimal UnitPriceSnapshot { get; set; }
    public decimal? CogsSnapshot { get; set; }
    public decimal LineTotal { get; set; }
    public string? SourceTableCode { get; set; }
    public decimal DiscountAllocated { get; set; }
    public decimal VatAllocated { get; set; }
    public decimal ServiceAllocated { get; set; }
}

public sealed class BillItemSnapshot
{
    public int? OrderedQuantity { get; set; }
    public int ReturnedQuantity { get; set; }
    public string? ReturnReason { get; set; }
    public string? ReturnKind { get; set; }
    public string? StockReturnStatus { get; set; }
    public string SourceFingerprint { get; set; } = string.Empty;
    public Guid OrderId { get; set; }
    public Guid ItemId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public decimal BaseUnitPrice { get; set; }
    public List<BillOptionSnapshot> Options { get; set; } = [];
}

public sealed class BillOptionSnapshot
{
    public Guid OptionId { get; set; }
    public string Name { get; set; } = string.Empty;
    public int Quantity { get; set; }
    public decimal ExtraPrice { get; set; }
}

public sealed class BillingLoyaltyCustomerDTO
{
    public Guid CustomerId { get; set; }
    public string NormalizedPhone { get; set; } = string.Empty;
    public string CustomerName { get; set; } = string.Empty;
    public Guid LoyaltyTierId { get; set; }
    public string LoyaltyTierName { get; set; } = string.Empty;
    public string LoyaltyTierCode { get; set; } = string.Empty;
    public decimal DiscountPercent { get; set; }
    public int AvailablePoints { get; set; }
    public decimal TotalSpent { get; set; }
    public decimal MoneyPerRedeemedPoint { get; set; } = 100m;
}

public sealed class BillingPointReservationDTO
{
    public Guid PointReservationId { get; set; }
    public int ReservedPoints { get; set; }
    public decimal DiscountAmount { get; set; }
    public int RemainingPoints { get; set; }
}
