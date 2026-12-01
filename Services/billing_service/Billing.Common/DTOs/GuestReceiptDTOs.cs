namespace Billing.Common.DTOs;

public sealed record GuestReceiptAccessDTO(
    Guid TableSessionId,
    Guid RestaurantId,
    string SessionStatus,
    DateTimeOffset? ClosedAt,
    Guid? CustomerId);

public sealed record GuestReceiptPaymentDTO(
    Guid PaymentId,
    string MethodCode,
    decimal Amount,
    DateTimeOffset PaidAt);

public sealed record GuestReceiptItemDTO(
    Guid BillLineId,
    Guid OrderRef,
    Guid OrderItemRef,
    Guid ItemId,
    string Name,
    decimal Quantity,
    decimal UnitPrice,
    decimal LineTotal,
    IReadOnlyList<BillOptionSnapshot> Options);

public sealed record GuestReceiptOrderDTO(
    Guid OrderRef,
    int ItemCount,
    bool HasFeedback,
    Guid? FeedbackId,
    DateTimeOffset? SubmittedAt);

public sealed record GuestFeedbackOrderStatusDTO(
    Guid OrderRef,
    bool HasFeedback,
    Guid? FeedbackId,
    DateTimeOffset? SubmittedAt);

public sealed record GuestFeedbackAccessDTO(
    Guid OrderRef,
    string AccessToken,
    DateTimeOffset ExpiresAt);

public sealed record GuestReceiptDTO(
    Guid BillId,
    string BillNumber,
    Guid TableSessionId,
    Guid RestaurantId,
    string SessionStatus,
    string Status,
    string Currency,
    decimal SubTotal,
    decimal DiscountAmount,
    decimal VatAmount,
    decimal ServiceAmount,
    decimal TotalAmount,
    decimal AmountPaid,
    string PaymentMethod,
    IReadOnlyList<string> PaymentMethods,
    DateTimeOffset PaidAt,
    IReadOnlyList<GuestReceiptPaymentDTO> Payments,
    IReadOnlyList<GuestReceiptItemDTO> Items,
    IReadOnlyList<GuestReceiptOrderDTO> Orders);
