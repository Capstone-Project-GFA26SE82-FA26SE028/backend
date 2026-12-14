using System.Text.Json.Serialization;

namespace Billing.Common.DTOs;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class JointBillReturnItem
{
    public Guid OrderItemId { get; set; }
    public int Quantity { get; set; }
    public string? Kind { get; set; }
    public string? Reason { get; set; }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class JointBillRequest
{
    public Guid PrimarySessionId { get; set; }
    public List<Guid> TableSessionIds { get; set; } = [];
    public Guid CashShiftId { get; set; }
    public string? PhoneNumber { get; set; }
    public bool ConfirmLoyaltyCustomer { get; set; }
    public string? VoucherCode { get; set; }
    public string? PreviewToken { get; set; }
    public List<JointBillReturnItem> Returns { get; set; } = [];
    public List<SessionCollectionPreviewItem>? CollectionPreviewItems { get; set; }
}

public sealed record SessionCollectionPreviewItem(Guid OrderItemRef, int Quantity);

public sealed record SessionCollectionPreview(
    CollectionAmount ToCollect, CollectionAmount RemainingAfter, IReadOnlyList<SessionCollectionPreviewLine> Items)
{
    public string PreviewToken { get; init; } = string.Empty;
    public SessionItemCollectionDraftDTO? ActiveDraft { get; init; }
}

public sealed record SessionItemCollectionDraftDTO(Guid CollectionId, string Status,
    CollectionAmount Amount, IReadOnlyList<SessionCollectionPreviewItem> Items);

public sealed record SessionCollectionPreviewLine(
    Guid OrderItemRef, decimal Quantity, decimal PaidQuantity, decimal ReservedQuantity, decimal RemainingQuantity, decimal AvailableQuantity);

public sealed class JointBillPreview
{
    public Guid RestaurantId { get; set; }
    public string PreviewToken { get; set; } = string.Empty;
    public Guid? CustomerRef { get; set; }
    public bool RequiresCustomerConfirmation { get; set; }
    public List<Guid> SessionCustomerRefs { get; set; } = [];
    public int PendingOrderCount { get; set; }
    public List<JointBillPreviewLine> Items { get; set; } = [];
    public List<JointBillSessionPreview> Sessions { get; set; } = [];
    public BillDTO Bill { get; set; } = new();
    public SessionCollectionPreview? ItemCollection { get; set; }
}

public sealed record JointBillSessionPreview(Guid TableSessionId,
    IReadOnlyList<BillingTableDisplayDTO> Tables, Guid? CustomerRef,
    decimal SubTotal, IReadOnlyList<BillSourceLineDTO> Items)
{
    public int PendingOrderCount { get; init; }
    public IReadOnlyList<BillSourceLineDTO> PendingItems { get; init; } = [];
    public decimal DiscountAmount { get; init; }
    public decimal VatAmount { get; init; }
    public decimal ServiceAmount { get; init; }
    public decimal TotalAmount { get; init; }
}

public sealed class JointBillResult
{
    public int HttpStatus { get; set; } = 200;
    public string? Code { get; set; }
    public Guid? JointBillId { get; set; }
    public Guid? CheckoutId { get; set; }
    public Guid? BillId { get; set; }
    public string Status { get; set; } = "Preview";
    public string ReturnStatus { get; set; } = "None";
    public JointBillPreview Preview { get; set; } = new();
    public SessionItemCollectionDraftDTO? ItemCollectionDraft { get; set; }
    public bool CanCreate { get; set; }
    public bool CanEditReturns { get; set; }
    public bool CanPrint { get; set; }
    public bool CanPay { get; set; }
    public bool CanRecall { get; set; }
    public bool CanCancel { get; set; }
}

public sealed class JointBillPlan
{
    public JointBillRequest Request { get; set; } = new();
    public JointBillPreview Preview { get; set; } = new();
    public List<BillSourceDTO> Sources { get; set; } = [];
    public Dictionary<Guid, string> Hashes { get; set; } = [];
    public Dictionary<Guid, string> PostReturnHashes { get; set; } = [];
    public Guid? VoucherId { get; set; }
    public decimal VoucherAmount { get; set; }
}


public sealed class JointBillPreviewLine
{
    public Guid TableSessionId { get; set; }
    public Guid OriginalTableId { get; set; }
    public string? SourceTableCode { get; set; }
    public Guid OrderItemId { get; set; }
    public string OrderStatus { get; set; } = string.Empty;
    public BillItemSnapshot Item { get; set; } = new();
    public int Quantity { get; set; }
    public int ReturnedQuantity { get; set; }
    public int BillableQuantity { get; set; }
    public int MaxReturnQuantity { get; set; }
    public decimal UnitPrice { get; set; }
    public decimal? BillableLineTotal { get; set; }
    public bool IsBillable { get; set; }
}
