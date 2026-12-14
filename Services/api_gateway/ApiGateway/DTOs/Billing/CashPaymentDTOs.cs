using System.Text.Json.Serialization;

namespace ApiGateway.DTOs.Billing;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class CreateCashPaymentDTO
{
    public Guid CheckoutId { get; set; }
    public Guid CashShiftId { get; set; }
    public decimal? CashReceived { get; set; }
}

public sealed class PaymentDTO
{
    public Guid PaymentId { get; set; }
    public Guid BillId { get; set; }
    public string BillNumber { get; set; } = string.Empty;
    public Guid RestaurantId { get; set; }
    public Guid CheckoutId { get; set; }
    public Guid CashShiftId { get; set; }
    public Guid CashRegisterId { get; set; }
    public string MethodCode { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public string Currency { get; set; } = string.Empty;
    public decimal Amount { get; set; }
    public decimal CashReceived { get; set; }
    public decimal ChangeAmount { get; set; }
    public Guid ConfirmedByRef { get; set; }
    public DateTimeOffset PaidAt { get; set; }
    public Guid CashMovementId { get; set; }
}

public sealed class PaymentListQueryDTO
{
    public Guid? RestaurantId { get; set; }
    public int Page { get; set; } = 1;
    public int PageSize { get; set; } = 20;
    public string? Search { get; set; }
    public string? Method { get; set; }
    public string? Status { get; set; }
    public string? From { get; set; }
    public string? To { get; set; }
}

public sealed class PaymentListItemDTO
{
    public Guid Id { get; set; }
    public Guid? BillId { get; set; }
    public string? BillNumber { get; set; }
    public Guid RestaurantId { get; set; }
    public string Channel { get; set; } = string.Empty;
    public string TableLabel { get; set; } = string.Empty;
    public string MethodCode { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public string RawStatus { get; set; } = string.Empty;
    public string Currency { get; set; } = "VND";
    public decimal Amount { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? PaidAt { get; set; }
    public Guid? CashierUserRef { get; set; }
    public string? CashierName { get; set; }
    public string? ShiftLabel { get; set; }
    public string? Reference { get; set; }
    public decimal? CashReceived { get; set; }
    public decimal? ChangeAmount { get; set; }
    public string? Note { get; set; }
}

public sealed class PaymentListSummaryDTO
{
    public decimal TotalPaidAmount { get; set; }
    public int PaidCount { get; set; }
    public decimal CashPaidAmount { get; set; }
    public decimal BankTransferPaidAmount { get; set; }
    public decimal PendingAmount { get; set; }
    public int PendingCount { get; set; }
}

public sealed class PaymentListPageDTO
{
    public IReadOnlyList<PaymentListItemDTO> Items { get; set; } = [];
    public int TotalCount { get; set; }
    public int Page { get; set; }
    public int PageSize { get; set; }
    public PaymentListSummaryDTO Summary { get; set; } = new();
}
