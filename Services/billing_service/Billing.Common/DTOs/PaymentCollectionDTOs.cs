namespace Billing.Common.DTOs;

public sealed class PaymentCollectionRequest
{
    public Guid CashShiftId { get; set; }
    public Guid? PayerBillId { get; set; }
    public List<Guid> BillIds { get; set; } = [];
    public List<SponsoredItemSelection> Items { get; set; } = [];
}

public sealed class SponsoredItemSelection
{
    public Guid BillId { get; set; }
    public Guid BillLineId { get; set; }
    public decimal Quantity { get; set; }
}

public sealed class CollectionPaymentRequest
{
    public Guid CashShiftId { get; set; }
    public decimal? CashReceived { get; set; }
}

public sealed record CollectionAmount(decimal SubTotal, decimal DiscountAmount, decimal VatAmount,
    decimal ServiceAmount, decimal TotalAmount);

public sealed record CollectionBillPreview(Guid BillId, string BillNumber, CollectionAmount Amount,
    decimal RemainingBefore, decimal RemainingAfter, string Status);

public sealed record PaymentCollectionResult(Guid PaymentCollectionId, string Code, string Status,
    DateTime CreatedAt, DateTime? PaidAt, PaymentCollectionPreview Preview,
    IReadOnlyList<CollectionAttemptResult> Attempts)
{
    public decimal CollectedAmount => Status == "Paid" ? Preview.Amount.TotalAmount : 0;
    public decimal RemainingAmount => Preview.Amount.TotalAmount - CollectedAmount;
}

public sealed record CollectionAttemptResult(Guid AttemptId, string MethodCode, string Status, decimal Amount,
    decimal? CashReceived, decimal? ChangeAmount, string? CheckoutUrl, string? QrCode, string? ReconciliationReason = null);

public sealed record PaymentCollectionPreview(Guid RestaurantId, Guid CashShiftId, Guid? PayerBillId,
    CollectionAmount Amount, IReadOnlyList<CollectionBillPreview> Bills);

public sealed record SponsoredLineAllocationDTO(Guid BillLineId, decimal AllocatedQuantity);

public sealed record BillPaymentCollectionsDTO(IReadOnlyList<PaymentCollectionResult> Collections,
    IReadOnlyList<SponsoredLineAllocationDTO> Allocations);
