using Shared.Common.Billing;

namespace Ordering.BLL.Interfaces;

public interface IJointCheckoutService
{
    Task Execute(JointCheckoutCommand command, string operation, CancellationToken ct);
}
