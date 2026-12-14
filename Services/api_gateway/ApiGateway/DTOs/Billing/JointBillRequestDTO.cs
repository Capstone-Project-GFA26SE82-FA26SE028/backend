using System.Text.Json.Serialization;

namespace ApiGateway.DTOs.Billing;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class JointBillReturnItemDTO
{
    public Guid OrderItemId { get; set; }
    public int Quantity { get; set; }
    public string? Kind { get; set; }
    public string? Reason { get; set; }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class JointBillRequestDTO
{
    public Guid PrimarySessionId { get; set; }
    public List<Guid> TableSessionIds { get; set; } = [];
    public Guid CashShiftId { get; set; }
    public string? PhoneNumber { get; set; }
    public bool ConfirmLoyaltyCustomer { get; set; }
    public string? VoucherCode { get; set; }
    public string? PreviewToken { get; set; }
    public List<JointBillReturnItemDTO> Returns { get; set; } = [];
}
