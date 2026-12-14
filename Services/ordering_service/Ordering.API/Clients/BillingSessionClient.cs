using Backend.Contracts.Restaurant;
using Grpc.Core;
using Microsoft.Extensions.Options;
using Ordering.BLL.Interfaces;
using Ordering.Common.Exceptions;
using Ordering.Common.Settings;

namespace Ordering.API.Clients;

public sealed class BillingSessionClient(BillingSessionGrpc.BillingSessionGrpcClient client,
    IHttpContextAccessor http, IOptions<OrderingSettings> settings) : IBillingSessionClient
{
    public async Task<Guid> GetRestaurantIdAsync(Guid sessionId, CancellationToken ct)
    {
        var (branch, _) = await GetSessionInfoAsync(sessionId, ct);
        return branch;
    }

    public async Task<(Guid RestaurantId, Guid? CustomerRef)> GetSessionInfoAsync(Guid sessionId, CancellationToken ct)
    {
        return await GetSessionInfo(sessionId, forBilling: false, ct);
    }

    public async Task<(Guid RestaurantId, Guid? CustomerRef)> GetSessionInfoForBillingAsync(Guid sessionId, CancellationToken ct)
    {
        return await GetSessionInfo(sessionId, forBilling: true, ct);
    }

    private async Task<(Guid RestaurantId, Guid? CustomerRef)> GetSessionInfo(Guid sessionId, bool forBilling, CancellationToken ct)
    {
        var authorization = http.HttpContext?.Request.Headers.Authorization.ToString();
        if (string.IsNullOrWhiteSpace(authorization))
        {
            throw new OrderingException(401, "Yêu cầu phiên làm việc của nhân viên hợp lệ.");
        }

        var request = new BillingSessionRequest
        {
            TableSessionId = sessionId.ToString()
        };
        var metadata = new Metadata
        {
            { "authorization", authorization }
        };
        var deadline = DateTime.UtcNow.AddSeconds(settings.Value.DependencyTimeoutSeconds);
        var reply = forBilling
            ? await client.GetForBillingAsync(request, metadata, deadline: deadline, cancellationToken: ct)
            : await client.GetByIdAsync(request, metadata, deadline: deadline, cancellationToken: ct);
        if (!Guid.TryParse(reply.TableSessionId, out var returnedId) || returnedId != sessionId
            || !Guid.TryParse(reply.RestaurantId, out var branch) || branch == Guid.Empty)
        {
            throw new OrderingException(503, "Dịch vụ nhà hàng trả về phiên thanh toán không hợp lệ.");
        }

        Guid? customerRef = reply.HasCustomerRef && Guid.TryParse(reply.CustomerRef, out var cRef) ? cRef : null;
        return (branch, customerRef);
    }
}
