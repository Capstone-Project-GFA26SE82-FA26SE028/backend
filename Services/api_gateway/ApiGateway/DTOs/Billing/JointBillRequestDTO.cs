using System.Text.Json.Serialization;

namespace ApiGateway.DTOs.Billing;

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
    public List<BillItemReturnRequestDTO> Returns { get; set; } = [];
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class BillItemReturnRequestDTO
{
    public Guid OrderItemId { get; set; }
    public int Quantity { get; set; }
    public string Reason { get; set; } = string.Empty;
    public string Kind { get; set; } = "Unused";
}
