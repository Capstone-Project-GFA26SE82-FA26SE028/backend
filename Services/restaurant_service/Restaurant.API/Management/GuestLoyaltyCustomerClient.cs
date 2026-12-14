using Backend.Contracts.Customer;
using Grpc.Core;
using Restaurant.BLL.Interfaces;
using Restaurant.Common.DTOs;
using Restaurant.Common.Exceptions;

namespace Restaurant.API.Management;

public sealed class GuestLoyaltyCustomerClient(CustomerGrpc.CustomerGrpcClient client) : IGuestLoyaltyCustomerClient
{
    public async Task<GuestLoyaltyCustomerDto> GetOrCreate(Guid sessionId, Guid restaurantId, string phone, CancellationToken ct)
    {
        try
        {
            var reply = await client.GetOrCreateForGuestAsync(new GuestCustomerRequest
            {
                TableSessionId = sessionId.ToString(),
                Phone = phone
            }, deadline: DateTime.UtcNow.AddSeconds(8), cancellationToken: ct);
            if (!Guid.TryParse(reply.RestaurantId, out var owner) || owner != restaurantId
                || reply.Customer is null || !Guid.TryParse(reply.Customer.CustomerId, out var customerId) || customerId == Guid.Empty)
            {
                throw new ManagementException(503, "Chưa thể xác minh khách tích điểm thuộc nhà hàng của phiên.", "LoyaltyLinkUnavailable");
            }

            return new GuestLoyaltyCustomerDto(customerId, reply.Customer.CustomerName,
                reply.Customer.AvailablePoints, reply.Customer.LoyaltyTierName);
        }
        catch (RpcException error) when (!ct.IsCancellationRequested)
        {
            if (error.StatusCode is StatusCode.AlreadyExists or StatusCode.FailedPrecondition)
            {
                throw new ManagementException(409, error.Status.Detail, "LoyaltyCustomerConflict");
            }

            if (error.StatusCode is StatusCode.InvalidArgument or StatusCode.PermissionDenied or StatusCode.NotFound)
            {
                var status = error.StatusCode == StatusCode.InvalidArgument ? 400 : error.StatusCode == StatusCode.NotFound ? 404 : 403;
                throw new ManagementException(status, error.Status.Detail, "LoyaltyLinkRejected");
            }

            throw new ManagementException(503, "Chưa thể gắn số điện thoại tích điểm. Vui lòng thử lại; chưa cấp quyền vào bàn cho yêu cầu này.", "LoyaltyLinkUnavailable");
        }
    }
}
