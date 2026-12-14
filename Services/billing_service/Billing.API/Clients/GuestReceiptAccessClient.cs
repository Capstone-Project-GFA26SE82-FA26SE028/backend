using System.Globalization;
using Backend.Contracts.Restaurant;
using Billing.API.Settings;
using Billing.BLL.Interfaces;
using Billing.Common.DTOs;
using Billing.Common.Exceptions;
using Grpc.Core;
using Microsoft.Extensions.Options;

namespace Billing.API.Clients;

public sealed class GuestReceiptAccessClient(
    GuestAccessGrpc.GuestAccessGrpcClient client,
    IOptions<RestaurantAccessSettings> settings) : IGuestReceiptAccessClient
{
    public async Task<GuestReceiptAccessDTO> VerifyAsync(Guid sessionId, string guestToken, CancellationToken ct)
    {
        if (sessionId == Guid.Empty)
        {
            throw new BillingException(400, "Mã phiên bàn không hợp lệ.");
        }

        if (string.IsNullOrWhiteSpace(guestToken))
        {
            throw new BillingException(401, "Yêu cầu quyền truy cập của đúng phiên bàn để xem hóa đơn.");
        }

        var options = new CallOptions(
            deadline: DateTime.UtcNow.AddSeconds(settings.Value.TimeoutSeconds),
            cancellationToken: ct);
        try
        {
            var reply = await client.VerifyReceiptAccessAsync(new GuestAccessRequest
            {
                TableSessionId = sessionId.ToString(),
                Token = guestToken
            }, options);

            if (!Guid.TryParse(reply.TableSessionId, out var verifiedSessionId) || verifiedSessionId != sessionId
                || !Guid.TryParse(reply.RestaurantId, out var restaurantId) || restaurantId == Guid.Empty)
            {
                throw new BillingException(503, "Dịch vụ nhà hàng trả về thông tin phiên bàn không hợp lệ.");
            }

            DateTimeOffset? closedAt = reply.HasClosedAt
                && DateTimeOffset.TryParse(reply.ClosedAt, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsedClosedAt)
                ? parsedClosedAt
                : null;
            Guid? customerId = reply.HasCustomerId && Guid.TryParse(reply.CustomerId, out var parsedCustomerId)
                ? parsedCustomerId
                : null;

            return new GuestReceiptAccessDTO(
                verifiedSessionId,
                restaurantId,
                reply.SessionStatus,
                closedAt,
                customerId);
        }
        catch (RpcException error) when (!ct.IsCancellationRequested)
        {
            throw error.StatusCode switch
            {
                StatusCode.InvalidArgument => new BillingException(400, error.Status.Detail),
                StatusCode.Unauthenticated => new BillingException(401, error.Status.Detail),
                StatusCode.PermissionDenied => new BillingException(403, error.Status.Detail),
                StatusCode.NotFound => new BillingException(404, error.Status.Detail),
                StatusCode.AlreadyExists or StatusCode.FailedPrecondition => new BillingException(409, error.Status.Detail),
                StatusCode.DeadlineExceeded => new BillingException(504, "Quá thời gian xác minh phiên bàn."),
                _ => new BillingException(503, "Không thể xác minh quyền truy cập phiên bàn. Vui lòng thử lại.")
            };
        }
    }
}
