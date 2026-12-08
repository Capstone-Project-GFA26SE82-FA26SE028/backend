using Billing.DAL.Models;

namespace Billing.BLL.Interfaces;

public interface IJointBillEditAccess
{
    Task RequireAsync(Bill bill, CancellationToken ct);
}
