using System.Globalization;
using Backend.Contracts.Customer;
using Billing.API.Settings;
using Billing.BLL.Interfaces;
using Billing.Common.DTOs;
using Billing.Common.Exceptions;
using Grpc.Core;
using Microsoft.Extensions.Options;

namespace Billing.API.Clients;

public sealed class GuestFeedbackClient(
    FeedbackGrpc.FeedbackGrpcClient client,
    IOptions<RestaurantAccessSettings> settings) : IGuestFeedbackClient
{
    public async Task<IReadOnlyDictionary<Guid, GuestFeedbackOrderStatusDTO>> GetOrderStatusesAsync(
        Guid restaurantId,
        IReadOnlyList<Guid> orderRefs,
        CancellationToken ct)
    {
        var result = new Dictionary<Guid, GuestFeedbackOrderStatusDTO>();
        if (orderRefs.Count == 0)
        {
            return result;
        }

        var request = new FeedbackStatusRequest
        {
            RestaurantId = restaurantId.ToString()
        };
        request.OrderRefs.AddRange(orderRefs.Distinct().Select(id => id.ToString()));

        var options = new CallOptions(
            deadline: DateTime.UtcNow.AddSeconds(settings.Value.TimeoutSeconds),
            cancellationToken: ct);
        try
        {
            var reply = await client.GetOrderStatusesAsync(request, options);
            foreach (var item in reply.Items)
            {
                if (!Guid.TryParse(item.OrderRef, out var orderRef) || orderRef == Guid.Empty)
                {
                    continue;
                }

                Guid? feedbackId = item.HasFeedbackId && Guid.TryParse(item.FeedbackId, out var parsedFeedbackId)
                    ? parsedFeedbackId
                    : null;
                DateTimeOffset? submittedAt = item.HasSubmittedAt
                    && DateTimeOffset.TryParse(item.SubmittedAt, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsedSubmittedAt)
                    ? parsedSubmittedAt
                    : null;

                result[orderRef] = new GuestFeedbackOrderStatusDTO(orderRef, item.HasFeedback, feedbackId, submittedAt);
            }

            return result;
        }
        catch (RpcException error) when (!ct.IsCancellationRequested)
        {
            throw MapError(error, "Không thể kiểm tra trạng thái đánh giá đơn hàng. Vui lòng thử lại.");
        }
    }

    public async Task<GuestFeedbackAccessDTO> CreateAccessAsync(Guid restaurantId, Guid orderRef, CancellationToken ct)
    {
        var options = new CallOptions(
            deadline: DateTime.UtcNow.AddSeconds(settings.Value.TimeoutSeconds),
            cancellationToken: ct);
        try
        {
            var reply = await client.CreateAccessAsync(new FeedbackAccessRequest
            {
                OrderRef = orderRef.ToString(),
                RestaurantId = restaurantId.ToString()
            }, options);

            if (string.IsNullOrWhiteSpace(reply.AccessToken))
            {
                throw new BillingException(503, "Dịch vụ khách hàng không trả về mã đánh giá hợp lệ.");
            }

            var expiresAt = reply.HasExpiresAt
                && DateTimeOffset.TryParse(reply.ExpiresAt, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsedExpiresAt)
                ? parsedExpiresAt
                : DateTimeOffset.UtcNow.AddDays(7);

            return new GuestFeedbackAccessDTO(orderRef, reply.AccessToken, expiresAt);
        }
        catch (RpcException error) when (!ct.IsCancellationRequested)
        {
            if (error.StatusCode == StatusCode.AlreadyExists)
            {
                throw new BillingException(409, error.Status.Detail, "AlreadyReviewed");
            }

            throw MapError(error, "Không thể cấp mã đánh giá lúc này. Vui lòng thử lại.");
        }
    }

    private static BillingException MapError(RpcException error, string fallbackMessage)
    {
        return error.StatusCode switch
        {
            StatusCode.InvalidArgument => new BillingException(400, error.Status.Detail),
            StatusCode.Unauthenticated => new BillingException(401, error.Status.Detail),
            StatusCode.PermissionDenied => new BillingException(403, error.Status.Detail),
            StatusCode.NotFound => new BillingException(404, error.Status.Detail),
            StatusCode.AlreadyExists or StatusCode.FailedPrecondition => new BillingException(409, error.Status.Detail),
            StatusCode.DeadlineExceeded => new BillingException(504, fallbackMessage),
            _ => new BillingException(503, fallbackMessage)
        };
    }
}
