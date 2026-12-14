using System.ComponentModel.DataAnnotations;

namespace ApiGateway.DTOs.Billing;

public sealed class CollectionRequest : IValidatableObject
{
    public Guid CashShiftId { get; set; }
    public Guid? PayerBillId { get; set; }
    public List<Guid> BillIds { get; set; } = [];
    public List<CollectionItemRequest> Items { get; set; } = [];

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (Items is not null && Items.Any(item => item is null))
        {
            yield return new ValidationResult("Dòng món trả hộ không được rỗng.", [nameof(Items)]);
        }
    }
}

public sealed class CollectionPaymentDTO
{
    public Guid CashShiftId { get; set; }
    public decimal? CashReceived { get; set; }
}

public sealed class CollectionItemRequest
{
    public Guid BillId { get; set; }
    public Guid BillLineId { get; set; }
    public decimal Quantity { get; set; }
}

public sealed record CollectionAmountDTO(decimal SubTotal, decimal DiscountAmount, decimal VatAmount,
    decimal ServiceAmount, decimal TotalAmount);

public sealed record CollectionBillDTO(Guid BillId, string BillNumber, CollectionAmountDTO Amount,
    decimal RemainingBefore, decimal RemainingAfter, string Status);

public sealed record CollectionPreviewDTO(Guid RestaurantId, Guid CashShiftId, Guid? PayerBillId,
    CollectionAmountDTO Amount, IReadOnlyList<CollectionBillDTO> Bills);

public sealed record PaymentCollectionDTO(Guid PaymentCollectionId, string Code, string Status,
    DateTime CreatedAt, DateTime? PaidAt, CollectionPreviewDTO Preview, IReadOnlyList<CollectionAttemptDTO> Attempts)
{
    public decimal CollectedAmount => Status == "Paid" ? Preview.Amount.TotalAmount : 0;
    public decimal RemainingAmount => Preview.Amount.TotalAmount - CollectedAmount;
}

public sealed record CollectionAttemptDTO(Guid AttemptId, string MethodCode, string Status, decimal Amount,
    decimal? CashReceived, decimal? ChangeAmount, string? CheckoutUrl, string? QrCode, string? ReconciliationReason = null);
