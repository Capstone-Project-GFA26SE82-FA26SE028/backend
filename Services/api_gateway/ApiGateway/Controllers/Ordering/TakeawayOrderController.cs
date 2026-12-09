using System.Globalization;
using ApiGateway.DTOs.Ordering;
using ApiGateway.Realtime;
using ApiGateway.Settings;
using ApiGateway.Swagger;
using Backend.Contracts.Ordering;
using Google.Protobuf;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Shared.Common.DTOs;
using Shared.Common.Images;

namespace ApiGateway.Controllers.Ordering;

[ApiController]
[Route("api/restaurants/{restaurantId:guid}/takeaway-orders")]
[RequireBearerToken]
public sealed class TakeawayOrderController(
    OrderGrpc.OrderGrpcClient client,
    ITakeawayRealtimePublisher realtimePublisher,
    IOptions<OrderingClientSettings> settings,
    IRestaurantStaffRealtimePublisher? staffRealtimePublisher = null,
    IKitchenRealtimePublisher? kitchenRealtimePublisher = null)
    : OrderingControllerBase(settings)
{
    [HttpGet("{id:guid}/refund/account")]
    public Task<IActionResult> GetRefundAccount(Guid restaurantId, Guid id, CancellationToken ct)
    {
        return Execute(async () => Result(MapRefund(await client.GetRefundAccountAsync(new TakeawayIdRequest
        {
            RestaurantId = restaurantId.ToString(),
            OrderId = id.ToString()
        }, Options(ct)))), ct);
    }

    [HttpPut("{id:guid}/refund/account")]
    public Task<IActionResult> SaveRefundAccount(Guid restaurantId, Guid id, RefundAccountDTO body, CancellationToken ct)
    {
        return Execute(async () =>
        {
            var reply = await client.SaveRefundAccountAsync(new RefundAccountRequest
            {
                RestaurantId = restaurantId.ToString(),
                OrderId = id.ToString(),
                BankName = body.BankName ?? "",
                AccountNumber = body.AccountNumber ?? "",
                AccountHolder = body.AccountHolder ?? ""
            }, Options(ct));
            await staffRealtimePublisher.PublishCashierAsync(
                restaurantId.ToString(),
                "takeaway",
                "refund_account_saved",
                ct,
                orderId: id);
            return Result(MapRefund(reply));
        }, ct);
    }

    private static RefundAccountDTO MapRefund(RefundAccountInfo value)
    {
        return new RefundAccountDTO
        {
            Submitted = value.Submitted,
            BankName = value.BankName,
            AccountNumber = value.AccountNumber,
            AccountHolder = value.AccountHolder
        };
    }

    [HttpPost("delivery-quote")]
    public Task<IActionResult> QuoteDelivery(Guid restaurantId, TakeawayDeliveryQuoteRequestDTO body, CancellationToken ct)
    {
        return Execute(async () =>
        {
            var request = new TakeawayDeliveryQuoteRequest
            {
                RestaurantId = restaurantId.ToString(),
                DeliveryAddress = body.DeliveryAddress ?? "",
                DeliveryLatitude = body.DeliveryLatitude.ToString(CultureInfo.InvariantCulture),
                DeliveryLongitude = body.DeliveryLongitude.ToString(CultureInfo.InvariantCulture)
            };
            if (!string.IsNullOrWhiteSpace(body.ServiceType))
            {
                request.ServiceType = body.ServiceType;
            }

            var reply = await client.QuoteTakeawayDeliveryAsync(request, Options(ct));
            return Result(new TakeawayDeliveryQuoteDTO
            {
                QuotationId = reply.QuotationId,
                ServiceType = reply.ServiceType,
                FeeAmount = decimal.Parse(reply.FeeAmount, CultureInfo.InvariantCulture),
                Currency = reply.Currency,
                ExpiresAt = DateTimeOffset.Parse(reply.ExpiresAt, CultureInfo.InvariantCulture),
                DistanceMeters = reply.HasDistanceMeters ? reply.DistanceMeters : null
            });
        }, ct);
    }

    [HttpPost]
    public Task<IActionResult> Create(Guid restaurantId, CreateTakeawayDTO body,
        [FromHeader(Name = "Idempotency-Key")] string key, CancellationToken ct)
    {
        return Execute(async () =>
        {
            var request = new TakeawayCreateRequest
            {
                RestaurantId = restaurantId.ToString(),
                IdempotencyKey = key,
                CartId = body.CartId.ToString(),
                CartVersion = body.CartVersion ?? "",
                PickupName = body.PickupName ?? "",
                PickupPhone = body.PickupPhone ?? "",
                FulfillmentType = string.IsNullOrWhiteSpace(body.FulfillmentType) ? "Pickup" : body.FulfillmentType
            };
            if (body.DeliveryAddress is not null)
            {
                request.DeliveryAddress = body.DeliveryAddress;
            }

            if (body.DeliveryLatitude.HasValue)
            {
                request.DeliveryLatitude = body.DeliveryLatitude.Value.ToString(CultureInfo.InvariantCulture);
            }

            if (body.DeliveryLongitude.HasValue)
            {
                request.DeliveryLongitude = body.DeliveryLongitude.Value.ToString(CultureInfo.InvariantCulture);
            }

            if (body.DeliveryNote is not null)
            {
                request.DeliveryNote = body.DeliveryNote;
            }

            if (body.DeliveryQuotationId is not null)
            {
                request.DeliveryQuotationId = body.DeliveryQuotationId;
            }

            var reply = await client.CreateTakeawayAsync(request, Options(ct));
            if (reply.Created)
            {
                Response.Headers.Location = $"/api/restaurants/{restaurantId}/takeaway-orders/{reply.Result.OrderId}";
                await PublishOrderUpdateAsync(reply.Result, "created", ct);
            }

            return Result(OrderingMapping.Map(reply.Result), reply.Created ? 201 : 200);
        }, ct);
    }

    [HttpGet]
    public Task<IActionResult> GetAll(Guid restaurantId, CancellationToken ct,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 20, [FromQuery] string? status = null)
    {
        return Execute(async () =>
        {
            var request = new TakeawayListRequest
            {
                RestaurantId = restaurantId.ToString(),
                Page = page,
                PageSize = pageSize
            };
            if (status is not null)
            {
                request.Status = status;
            }

            var reply = await client.GetAllTakeawayAsync(request, Options(ct));
            return Result(reply.Items.Select(OrderingMapping.Map).ToList());
        }, ct);
    }

    [HttpGet("{id:guid}")]
    public Task<IActionResult> GetById(Guid restaurantId, Guid id, CancellationToken ct)
    {
        return Execute(async () => Result(OrderingMapping.Map(await client.GetTakeawayByIdAsync(new TakeawayIdRequest
        {
            RestaurantId = restaurantId.ToString(),
            OrderId = id.ToString()
        }, Options(ct)))), ct);
    }

    [HttpPost("{id:guid}/collect")]
    public Task<IActionResult> Collect(Guid restaurantId, Guid id, TakeawayActionDTO body, CancellationToken ct)
    {
        return Execute(async () =>
        {
            var reply = await client.CollectTakeawayAsync(ActionRequest(restaurantId, id, body), Options(ct));
            await PublishOrderUpdateAsync(reply, "completed", ct);
            return Result(OrderingMapping.Map(reply));
        }, ct);
    }

    [HttpPost("{id:guid}/cancel")]
    public Task<IActionResult> Cancel(Guid restaurantId, Guid id, TakeawayActionDTO body, CancellationToken ct)
    {
        return Execute(async () =>
        {
            var reply = await client.CancelTakeawayAsync(ActionRequest(restaurantId, id, body), Options(ct));
            await PublishOrderUpdateAsync(reply, "cancelled", ct);
            if (string.Equals(reply.Status, "Cancelled", StringComparison.OrdinalIgnoreCase))
            {
                await PublishKitchenUpdateAsync(restaurantId, id, "order_updated", ct);
            }

            return Result(OrderingMapping.Map(reply));
        }, ct);
    }

    [HttpPost("{id:guid}/accept")]
    public Task<IActionResult> Accept(Guid restaurantId, Guid id, TakeawayActionDTO body, CancellationToken ct)
    {
        return Execute(async () =>
        {
            var reply = await client.AcceptTakeawayAsync(ActionRequest(restaurantId, id, body), Options(ct));
            await PublishOrderUpdateAsync(reply, "accepted", ct);
            await PublishKitchenUpdateAsync(restaurantId, id, "order_confirmed", ct, reply.KitchenStationIds);
            return Result(OrderingMapping.Map(reply));
        }, ct);
    }

    [HttpPost("{id:guid}/reject")]
    public Task<IActionResult> Reject(Guid restaurantId, Guid id, TakeawayActionDTO body, CancellationToken ct)
    {
        return Execute(async () =>
        {
            var reply = await client.RejectTakeawayAsync(ActionRequest(restaurantId, id, body), Options(ct));
            await PublishOrderUpdateAsync(reply, "rejected", ct);
            if (string.Equals(reply.Status, "Rejected", StringComparison.OrdinalIgnoreCase))
            {
                await PublishKitchenUpdateAsync(restaurantId, id, "order_updated", ct);
            }

            return Result(OrderingMapping.Map(reply));
        }, ct);
    }

    [HttpPost("{id:guid}/delivery/dispatch")]
    public Task<IActionResult> DispatchDelivery(Guid restaurantId, Guid id, TakeawayDeliveryActionDTO body, CancellationToken ct)
    {
        return Execute(async () =>
        {
            var reply = await client.DispatchTakeawayDeliveryAsync(new TakeawayIdRequest
            {
                RestaurantId = restaurantId.ToString(),
                OrderId = id.ToString(),
                Version = body.Version ?? ""
            }, Options(ct));
            await PublishOrderUpdateAsync(reply, "delivery_dispatched", ct);
            return Result(OrderingMapping.Map(reply));
        }, ct);
    }

    [HttpPost("{id:guid}/delivery/sync")]
    public Task<IActionResult> SyncDelivery(Guid restaurantId, Guid id, CancellationToken ct)
    {
        return Execute(async () =>
        {
            var reply = await client.SyncTakeawayDeliveryAsync(new TakeawayIdRequest
            {
                RestaurantId = restaurantId.ToString(),
                OrderId = id.ToString()
            }, Options(ct));
            await PublishOrderUpdateAsync(reply, "delivery_synced", ct);
            return Result(OrderingMapping.Map(reply));
        }, ct);
    }

    [HttpPost("{id:guid}/delivery/cancel")]
    public Task<IActionResult> CancelDelivery(Guid restaurantId, Guid id, TakeawayDeliveryActionDTO body, CancellationToken ct)
    {
        return Execute(async () =>
        {
            var reply = await client.CancelTakeawayDeliveryAsync(new TakeawayIdRequest
            {
                RestaurantId = restaurantId.ToString(),
                OrderId = id.ToString(),
                Version = body.Version ?? ""
            }, Options(ct));
            await PublishOrderUpdateAsync(reply, "delivery_cancelled", ct);
            return Result(OrderingMapping.Map(reply));
        }, ct);
    }

    [HttpPost("{id:guid}/refund/verify")]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(CloudinaryImageStorage.MaxImageBytes + 65536)]
    [RequestFormLimits(MultipartBodyLengthLimit = CloudinaryImageStorage.MaxImageBytes + 65536)]
    public Task<IActionResult> VerifyRefund(
        Guid restaurantId,
        Guid id,
        IFormFile? file,
        [FromForm] string? refundReference = null,
        CancellationToken ct = default)
    {
        return Execute(async () =>
        {
            if (file is null || file.Length == 0 || file.Length > CloudinaryImageStorage.MaxImageBytes)
            {
                return BadRequest(new ResponseDTO(
                    "Vui lòng chọn ảnh biên lai hoàn tiền định dạng JPEG, PNG hoặc WebP có dung lượng tối đa 2 MiB.",
                    400));
            }

            using var stream = file.OpenReadStream();
            var image = await ByteString.FromStreamAsync(stream, ct);
            if (image.IsEmpty || image.Length > CloudinaryImageStorage.MaxImageBytes)
            {
                return BadRequest(new ResponseDTO(
                    "Vui lòng chọn ảnh biên lai hoàn tiền định dạng JPEG, PNG hoặc WebP có dung lượng tối đa 2 MiB.",
                    400));
            }

            var reply = await client.VerifyTakeawayRefundAsync(new TakeawayIdRequest
            {
                RestaurantId = restaurantId.ToString(),
                OrderId = id.ToString(),
                RefundReference = refundReference?.Trim() ?? "",
                RefundReceiptImage = image
            }, Options(ct));
            await PublishOrderUpdateAsync(reply, "refund_verified", ct);
            return Result(OrderingMapping.Map(reply));
        }, ct);
    }

    private static TakeawayIdRequest ActionRequest(Guid restaurantId, Guid id, TakeawayActionDTO body)
    {
        return new TakeawayIdRequest
        {
            RestaurantId = restaurantId.ToString(),
            OrderId = id.ToString(),
            Version = body.Version ?? "",
            Reason = body.Reason ?? "",
            PickupCode = body.PickupCode ?? "",
            HandoverConfirmed = body.HandoverConfirmed,
            RefundReference = body.RefundReference ?? "",
            RefundEvidence = body.RefundEvidence ?? ""
        };
    }

    private async Task PublishOrderUpdateAsync(OrderInfo value, string action, CancellationToken ct)
    {
        var restaurantId = CashierRealtimeExtensions.ParseGuidOrNull(value.RestaurantId);
        var orderId = CashierRealtimeExtensions.ParseGuidOrNull(value.OrderId);
        if (!restaurantId.HasValue || !orderId.HasValue)
        {
            return;
        }

        if (value.HasCustomerUserId
            && Guid.TryParse(value.CustomerUserId, out var customerUserId)
            && customerUserId != Guid.Empty)
        {
            await realtimePublisher.PublishOrderUpdatedAsync(new TakeawayOrderRealtimeEvent
            {
                CustomerUserId = customerUserId,
                RestaurantId = restaurantId.Value,
                OrderId = orderId.Value,
                Action = action,
                Status = string.IsNullOrEmpty(value.Status) ? null : value.Status,
                PaymentStatus = string.IsNullOrEmpty(value.PaymentStatus) ? null : value.PaymentStatus
            }, ct);
        }

        await staffRealtimePublisher.PublishCashierAsync(
            restaurantId.Value.ToString(),
            "takeaway",
            action,
            ct,
            orderId: orderId);
    }

    private Task PublishKitchenUpdateAsync(
        Guid restaurantId,
        Guid orderId,
        string action,
        CancellationToken ct,
        IEnumerable<string>? stationIds = null)
    {
        if (kitchenRealtimePublisher is null || restaurantId == Guid.Empty || orderId == Guid.Empty)
        {
            return Task.CompletedTask;
        }

        var parsedStations = stationIds?
            .Select(value => Guid.TryParse(value, out var parsed) ? parsed : Guid.Empty)
            .Where(value => value != Guid.Empty)
            .Distinct()
            .ToArray();

        return kitchenRealtimePublisher.PublishKitchenUpdatedAsync(new KitchenRealtimeEvent
        {
            RestaurantId = restaurantId,
            OrderId = orderId,
            KitchenStationIds = parsedStations is { Length: > 0 } ? parsedStations : null,
            Action = action
        }, ct);
    }

}
