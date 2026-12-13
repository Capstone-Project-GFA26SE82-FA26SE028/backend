namespace ApiGateway.DTOs.Billing;

public sealed record SessionCollectionPreviewItemDTO(Guid OrderItemRef, int Quantity);

public sealed class SessionCollectionPreviewRequestDTO
{
    public Guid CashShiftId { get; set; }
    public string? PreviewToken { get; set; }
    public string? PhoneNumber { get; set; }
    public bool ConfirmLoyaltyCustomer { get; set; }
    public string? VoucherCode { get; set; }
    public List<JointBillReturnItemDTO> Returns { get; set; } = [];
    public List<SessionCollectionPreviewItemDTO> Items { get; set; } = [];
}
