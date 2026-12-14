using System.Globalization;
using Billing.API.Settings;
using Billing.Common.DTOs;
using Billing.Common.Exceptions;
using Grpc.Core;
using Microsoft.Extensions.Options;
using Backend.Contracts.Customer;
using Billing.BLL.Interfaces;
using Microsoft.Extensions.Logging;

namespace Billing.API.Clients;

public sealed class CustomerLoyaltyClient(
    CustomerGrpc.CustomerGrpcClient client,
    ILogger<CustomerLoyaltyClient> logger,
    IHttpContextAccessor http, IOptions<RestaurantAccessSettings> settings) : ICustomerLoyaltyClient
{
    public async Task<Guid> ResolveForBillAsync(Guid restaurantId, Guid? customerId, string? phoneNumber, CancellationToken ct)
    {
        var options = CreateAuthenticatedOptions(restaurantId, ct);
        try
        {
            var customer = customerId.HasValue
                ? await client.GetByIdAsync(new CustomerIdRequest
                {
                    CustomerId = customerId.Value.ToString(),
                    RestaurantId = restaurantId.ToString()
                }, options)
                : await client.GetOrCreateAsync(new CreateCustomerRequest
                {
                    Phone = phoneNumber!.Trim(),
                    RestaurantId = restaurantId.ToString()
                }, options);
            if (!Guid.TryParse(customer.CustomerId, out var resolvedId) || resolvedId == Guid.Empty)
            {
                throw new BillingException(503, "Dịch vụ khách hàng trả về mã thành viên không hợp lệ.");
            }

            return resolvedId;
        }
        catch (RpcException error) when (!ct.IsCancellationRequested)
        {
            throw MapLookupError(error, "Không tìm thấy khách hàng tại nhà hàng của hóa đơn.", "Không thể tra cứu khách hàng. Vui lòng thử lại.");
        }
    }

    public async Task<BillingLoyaltyCustomerDTO?> GetCustomerAsync(Guid restaurantId, Guid customerId, CancellationToken ct)
    {
        var options = CreateLoyaltyCallOptions(restaurantId, ct, includeAuthorization: true);
        try
        {
            var info = await client.GetByIdAsync(new CustomerIdRequest
            {
                CustomerId = customerId.ToString(),
                RestaurantId = restaurantId.ToString()
            }, options);

            return new BillingLoyaltyCustomerDTO
            {
                CustomerId = Guid.TryParse(info.CustomerId, out var id) ? id : customerId,
                NormalizedPhone = info.NormalizedPhone,
                CustomerName = info.CustomerName,
                LoyaltyTierId = Guid.TryParse(info.LoyaltyTierId, out var tierId) ? tierId : Guid.Empty,
                LoyaltyTierName = info.LoyaltyTierName,
                LoyaltyTierCode = info.LoyaltyTierCode,
                DiscountPercent = ParseDecimal(info.DiscountPercent),
                AvailablePoints = info.AvailablePoints,
                TotalSpent = ParseDecimal(info.TotalSpent),
                MoneyPerRedeemedPoint = info.HasMoneyPerRedeemedPoint ? ParseDecimal(info.MoneyPerRedeemedPoint, 100m) : 100m
            };
        }
        catch (RpcException error) when (!ct.IsCancellationRequested && error.StatusCode == StatusCode.NotFound)
        {
            return null;
        }
        catch (RpcException error) when (!ct.IsCancellationRequested)
        {
            throw MapLookupError(error, "Không tìm thấy khách hàng tại nhà hàng của hóa đơn.", "Không thể tải thông tin thành viên. Vui lòng thử lại.");
        }
    }

    public async Task<BillingPointReservationDTO> ReservePointsAsync(Guid restaurantId, Guid customerId, Guid billId, int points, CancellationToken ct)
    {
        var options = CreateLoyaltyCallOptions(restaurantId, ct, includeAuthorization: true);
        try
        {
            var reply = await client.ReservePointsAsync(new ReservePointsRequest
            {
                CustomerId = customerId.ToString(),
                BillId = billId.ToString(),
                Points = points
            }, options);

            return new BillingPointReservationDTO
            {
                PointReservationId = Guid.TryParse(reply.PointReservationId, out var resId) ? resId : Guid.Empty,
                ReservedPoints = reply.ReservedPoints,
                DiscountAmount = ParseDecimal(reply.DiscountAmount),
                RemainingPoints = reply.RemainingPoints
            };
        }
        catch (RpcException error) when (!ct.IsCancellationRequested)
        {
            throw MapLookupError(error, "Không tìm thấy khách hàng để đổi điểm.", "Không thể giữ điểm tích lũy. Vui lòng thử lại.");
        }
    }

    public async Task CancelPointsAsync(Guid restaurantId, Guid billId, CancellationToken ct)
    {
        var options = CreateLoyaltyCallOptions(restaurantId, ct, includeAuthorization: true);
        try
        {
            await client.CancelPointsAsync(new BillIdRequest
            {
                BillId = billId.ToString()
            }, options);
        }
        catch (RpcException error) when (!ct.IsCancellationRequested)
        {
            throw MapLookupError(error, "Không tìm thấy yêu cầu giữ điểm của hóa đơn.", "Không thể hủy giữ điểm tích lũy. Vui lòng thử lại.");
        }
    }

    public async Task EarnPointsAsync(Guid restaurantId, Guid customerId, Guid billId, decimal finalAmount, CancellationToken ct)
    {
        try
        {
            var options = CreateLoyaltyCallOptions(restaurantId, ct);
            await client.EarnPointsAsync(new EarnPointsRequest
            {
                CustomerId = customerId.ToString(),
                BillId = billId.ToString(),
                FinalAmount = finalAmount.ToString("0.##", CultureInfo.InvariantCulture)
            }, options);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Không thể tích điểm thành viên cho khách hàng {CustomerId} tại hóa đơn {BillId}.", customerId, billId);
        }
    }

    public async Task CompleteSettlementAsync(Guid restaurantId, Guid customerId, Guid billId, decimal finalAmount, CancellationToken ct)
    {
        await client.EarnPointsAsync(new EarnPointsRequest
        {
            CustomerId = customerId.ToString(),
            BillId = billId.ToString(),
            FinalAmount = finalAmount.ToString("0.##", CultureInfo.InvariantCulture)
        }, CreateLoyaltyCallOptions(restaurantId, ct));
        await client.CommitPointsAsync(new BillIdRequest
        {
            BillId = billId.ToString()
        }, CreateLoyaltyCallOptions(restaurantId, ct));
    }

    public async Task CommitPointsAsync(Guid restaurantId, Guid billId, CancellationToken ct)
    {
        try
        {
            var options = CreateLoyaltyCallOptions(restaurantId, ct);
            await client.CommitPointsAsync(new BillIdRequest
            {
                BillId = billId.ToString()
            }, options);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Không thể xác nhận điểm thưởng đã giữ cho hóa đơn {BillId}.", billId);
        }
    }

    private CallOptions CreateAuthenticatedOptions(Guid restaurantId, CancellationToken ct)
    {
        var authorization = http.HttpContext?.Request.Headers.Authorization.ToString();
        if (string.IsNullOrWhiteSpace(authorization))
        {
            throw new BillingException(401, "Yêu cầu phiên làm việc của nhân viên hợp lệ.");
        }

        return CreateLoyaltyCallOptions(restaurantId, ct, includeAuthorization: true);
    }

    private CallOptions CreateLoyaltyCallOptions(Guid restaurantId, CancellationToken ct, bool includeAuthorization = false)
    {
        var headers = new Metadata();
        if (restaurantId != Guid.Empty)
        {
            headers.Add("x-restaurant-id", restaurantId.ToString());
        }

        if (includeAuthorization)
        {
            var authorization = http.HttpContext?.Request.Headers.Authorization.ToString();
            if (!string.IsNullOrWhiteSpace(authorization))
            {
                headers.Add("authorization", authorization);
            }
        }

        return new CallOptions(headers, DateTime.UtcNow.AddSeconds(settings.Value.TimeoutSeconds), ct);
    }

    private static BillingException MapLookupError(RpcException error, string notFoundMessage, string fallbackMessage)
    {
        return error.StatusCode switch
        {
            StatusCode.InvalidArgument => new BillingException(400, error.Status.Detail),
            StatusCode.Unauthenticated => new BillingException(401, error.Status.Detail),
            StatusCode.PermissionDenied => new BillingException(403, error.Status.Detail),
            StatusCode.NotFound => new BillingException(404, notFoundMessage),
            StatusCode.AlreadyExists or StatusCode.FailedPrecondition => new BillingException(409, error.Status.Detail),
            _ => new BillingException(503, fallbackMessage)
        };
    }

    private static decimal ParseDecimal(string? raw, decimal fallback = 0m)
    {
        return decimal.TryParse(raw, NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : fallback;
    }
}
