namespace Billing.BLL.Interfaces;

public interface ILoyaltySettlementService
{
    Task ProcessPending(CancellationToken ct);
}
