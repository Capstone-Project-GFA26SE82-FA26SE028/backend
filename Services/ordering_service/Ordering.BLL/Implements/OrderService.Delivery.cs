using System.Text.Json;
using Ordering.BLL.Interfaces;
using Ordering.Common.DTOs;
using Ordering.Common.Exceptions;
using Ordering.DAL.Models;

namespace Ordering.BLL.Implements;

public sealed partial class OrderService
{
    private const string LalamoveProvider = "Lalamove";

    public async Task<TakeawayDeliveryQuoteDTO> QuoteTakeawayDelivery(
        Guid restaurantId, TakeawayDeliveryQuoteRequestDTO request, CancellationToken ct)
    {
        var actor = await takeawayAccess.GetActorAsync(restaurantId, ct);
        if (!actor.IsCustomer)
        {
            throw new OrderingException(403, "Chỉ khách hàng đã đăng nhập mới được báo giá giao hàng.");
        }

        var address = string.IsNullOrWhiteSpace(request.DeliveryAddress) ? null : request.DeliveryAddress.Trim();
        ValidateDeliveryAddress(address, request.DeliveryLatitude, request.DeliveryLongitude, null);
        var quote = await QuoteDeliveryStopAsync(
            restaurantId,
            address!,
            request.DeliveryLatitude,
            request.DeliveryLongitude,
            request.ServiceType,
            ct);
        var fee = decimal.Round(quote.FeeAmount, 0, MidpointRounding.AwayFromZero);
        return new TakeawayDeliveryQuoteDTO
        {
            QuotationId = quote.QuotationId,
            ServiceType = quote.ServiceType,
            FeeAmount = fee,
            Currency = quote.Currency,
            ExpiresAt = quote.ExpiresAt,
            DistanceMeters = quote.DistanceMeters
        };
    }

    public async Task<OrderDTO> DispatchTakeawayDelivery(Guid restaurantId, Guid id, string version, CancellationToken ct)
    {
        var actor = await takeawayAccess.GetActorAsync(restaurantId, ct);
        RequireCashier(actor);
        var (current, origin) = await transaction.ExecuteAsync(async () =>
        {
            var found = await FindTakeaway(restaurantId, id, actor, ct);
            if (!string.Equals(found.FulfillmentType, "Delivery", StringComparison.OrdinalIgnoreCase))
            {
                throw new OrderingException(409, "Đơn hàng này là đơn nhận tại quán, không hỗ trợ gọi tài xế giao hàng.");
            }

            if (found.PaymentStatus != "Paid" || found.CancellationRequested
                || found.Status is not ("Accepted" or "Cooking" or "ReadyForPickup"))
            {
                throw new OrderingException(409, "Chỉ được gọi tài xế cho đơn giao hàng đã thanh toán và đang được xử lý.");
            }

            if (found.OrderDelivery is not null
                && !string.IsNullOrWhiteSpace(found.OrderDelivery.ExternalOrderId)
                && found.OrderDelivery.Status is not ("CANCELED" or "REJECTED" or "EXPIRED" or "PendingDispatch" or "Failed"))
            {
                return (Order: found, Origin: (RestaurantLocationInfo?)null);
            }

            CheckTakeawayVersion(found, version);
            if (string.IsNullOrWhiteSpace(found.DeliveryAddress) || !found.DeliveryLatitude.HasValue || !found.DeliveryLongitude.HasValue)
            {
                throw new OrderingException(409, "Đơn hàng thiếu địa chỉ hoặc tọa độ giao hàng.");
            }

            return (Order: found, Origin: await RequireDeliveryRestaurantAsync(restaurantId, requireHotline: true, ct));
        }, ct);

        if (origin is null)
        {
            return MapTakeaway(current, actor);
        }

        EnsureLalamoveConfigured();
        var quotation = await lalamove!.GetQuotationAsync(
            new LalamoveStop(origin.Latitude!.Value, origin.Longitude!.Value, origin.Address),
            new LalamoveStop(current.DeliveryLatitude!.Value, current.DeliveryLongitude!.Value, current.DeliveryAddress!),
            current.OrderDelivery?.ServiceType,
            ct);

        var remarks = string.IsNullOrWhiteSpace(current.DeliveryNote)
            ? $"Don {current.OrderNumber} - Ma nhan {current.PickupCode}"
            : $"Don {current.OrderNumber} - Ma nhan {current.PickupCode} - {current.DeliveryNote}";

        LalamoveOrderSnapshot dispatched;
        try
        {
            dispatched = await lalamove.CreateOrderAsync(new LalamoveOrderDispatchCommand(
                quotation.QuotationId,
                quotation.PickupStopId,
                origin.Name,
                origin.Hotline,
                quotation.DropoffStopId,
                current.PickupName,
                current.PickupPhone,
                remarks,
                current.OrderNumber), ct);
        }
        catch (OrderingException error)
        {
            await transaction.ExecuteAsync(async () =>
            {
                var found = await FindTakeaway(restaurantId, id, actor, ct);
                var delivery = EnsureOrderDeliveryRecord(found, restaurantId, quotation.ServiceType);
                delivery.LastError = error.Message.Length > 1000 ? error.Message[..1000] : error.Message;
                delivery.UpdatedAt = clock.GetUtcNow().UtcDateTime;
                return true;
            }, ct);
            throw;
        }

        var updated = await transaction.ExecuteAsync(async () =>
        {
            var found = await FindTakeaway(restaurantId, id, actor, ct);
            var now = clock.GetUtcNow().UtcDateTime;
            var delivery = EnsureOrderDeliveryRecord(found, restaurantId, quotation.ServiceType);
            delivery.QuotationId = quotation.QuotationId;
            delivery.PickupStopId = quotation.PickupStopId;
            delivery.DropoffStopId = quotation.DropoffStopId;
            delivery.ExternalOrderId = dispatched.ExternalOrderId;
            delivery.Status = dispatched.Status;
            if (dispatched.FeeAmount.HasValue)
            {
                delivery.FeeAmount = dispatched.FeeAmount.Value;
            }

            if (!string.IsNullOrWhiteSpace(dispatched.Currency))
            {
                delivery.Currency = dispatched.Currency;
            }

            delivery.ShareLink = dispatched.ShareLink ?? delivery.ShareLink;
            delivery.DriverId = dispatched.DriverId ?? delivery.DriverId;
            delivery.DriverName = dispatched.DriverName ?? delivery.DriverName;
            delivery.DriverPhone = dispatched.DriverPhone ?? delivery.DriverPhone;
            delivery.DriverPlate = dispatched.DriverPlate ?? delivery.DriverPlate;
            delivery.LastError = null;
            delivery.UpdatedAt = now;
            return found;
        }, ct);

        return MapTakeaway(updated, actor);
    }

    public async Task<OrderDTO> SyncTakeawayDelivery(Guid restaurantId, Guid id, CancellationToken ct)
    {
        var actor = await takeawayAccess.GetActorAsync(restaurantId, ct);
        var existing = await transaction.ExecuteAsync(() => FindTakeaway(restaurantId, id, actor, ct), ct);
        var externalId = existing.OrderDelivery?.ExternalOrderId;
        if (string.IsNullOrWhiteSpace(externalId))
        {
            return MapTakeaway(existing, actor);
        }

        EnsureLalamoveConfigured();
        var snapshot = await lalamove!.GetOrderAsync(externalId, ct);
        LalamoveDriverSnapshot? driver = null;
        if (!string.IsNullOrWhiteSpace(snapshot.DriverId)
            && (string.IsNullOrWhiteSpace(snapshot.DriverName) || string.IsNullOrWhiteSpace(existing.OrderDelivery?.DriverName)))
        {
            driver = await TryGetDriverAsync(externalId, snapshot.DriverId, ct);
        }

        var updated = await transaction.ExecuteAsync(async () =>
        {
            var found = await FindTakeaway(restaurantId, id, actor, ct);
            if (found.OrderDelivery is null)
            {
                return found;
            }

            var now = clock.GetUtcNow().UtcDateTime;
            ApplySnapshotToDelivery(found.OrderDelivery, snapshot, driver, now);
            if (string.Equals(found.OrderDelivery.Status, "COMPLETED", StringComparison.OrdinalIgnoreCase)
                && found.Status == "ReadyForPickup"
                && !found.OrderItems.Any(item => item.Status != "Ready"))
            {
                CompleteReadyTakeawayOrder(found, actor.IsCustomer ? null : actor.UserId, now);
            }

            return found;
        }, ct);

        return MapTakeaway(updated, actor);
    }

    public async Task<OrderDTO> CancelTakeawayDelivery(Guid restaurantId, Guid id, string version, CancellationToken ct)
    {
        var actor = await takeawayAccess.GetActorAsync(restaurantId, ct);
        RequireCashier(actor);
        var externalId = await transaction.ExecuteAsync(async () =>
        {
            var found = await FindTakeaway(restaurantId, id, actor, ct);
            if (found.OrderDelivery is null || string.IsNullOrWhiteSpace(found.OrderDelivery.ExternalOrderId))
            {
                throw new OrderingException(409, "Đơn hàng chưa có cuốc giao Lalamove để hủy.");
            }

            if (found.OrderDelivery.Status is "CANCELED" or "REJECTED" or "EXPIRED")
            {
                return null;
            }

            CheckTakeawayVersion(found, version);
            if (found.OrderDelivery.Status is not ("ASSIGNING_DRIVER" or "ON_GOING"))
            {
                throw new OrderingException(409, "Chỉ được hủy cuốc giao hàng khi tài xế chưa lấy món.");
            }

            return found.OrderDelivery.ExternalOrderId;
        }, ct);

        if (externalId is null)
        {
            var current = await transaction.ExecuteAsync(() => FindTakeaway(restaurantId, id, actor, ct), ct);
            return MapTakeaway(current, actor);
        }

        EnsureLalamoveConfigured();
        await lalamove!.CancelOrderAsync(externalId, ct);

        var updated = await transaction.ExecuteAsync(async () =>
        {
            var found = await FindTakeaway(restaurantId, id, actor, ct);
            if (found.OrderDelivery is not null)
            {
                found.OrderDelivery.Status = "CANCELED";
                found.OrderDelivery.LastError = null;
                found.OrderDelivery.UpdatedAt = clock.GetUtcNow().UtcDateTime;
            }

            return found;
        }, ct);

        return MapTakeaway(updated, actor);
    }

    public async Task<LalamoveWebhookResultDTO> ProcessLalamoveWebhook(string rawBody, string requestPath, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(rawBody))
        {
            throw new OrderingException(400, "Nội dung webhook Lalamove trống.");
        }

        EnsureLalamoveConfigured();
        if (!lalamove!.TryVerifyAndParseWebhook(rawBody, requestPath, out var webhookEvent) || webhookEvent is null)
        {
            throw new OrderingException(401, "Chữ ký hoặc dữ liệu webhook Lalamove không hợp lệ.");
        }

        if (await orders.HasDeliveryWebhookAsync(LalamoveProvider, webhookEvent.EventId, ct))
        {
            return new LalamoveWebhookResultDTO(true);
        }

        LalamoveDriverSnapshot? driver = null;
        if (!string.IsNullOrWhiteSpace(webhookEvent.DriverId) && !string.IsNullOrWhiteSpace(webhookEvent.ExternalOrderId))
        {
            driver = await TryGetDriverAsync(webhookEvent.ExternalOrderId, webhookEvent.DriverId, ct);
        }

        var result = await transaction.ExecuteAsync(async () =>
        {
            if (await orders.HasDeliveryWebhookAsync(LalamoveProvider, webhookEvent.EventId, ct))
            {
                return new LalamoveWebhookResultDTO(true);
            }

            var now = clock.GetUtcNow().UtcDateTime;
            orders.AddDeliveryWebhook(new DeliveryWebhook
            {
                DeliveryWebhookId = Guid.NewGuid(),
                Provider = LalamoveProvider,
                EventId = webhookEvent.EventId,
                EventType = webhookEvent.EventType,
                ExternalOrderId = webhookEvent.ExternalOrderId,
                EventTimestamp = webhookEvent.Timestamp,
                Payload = rawBody.Length > 32768 ? rawBody[..32768] : rawBody,
                ProcessedAt = now
            });

            var order = await orders.GetByExternalDeliveryIdAsync(LalamoveProvider, webhookEvent.ExternalOrderId, ct);
            if (order?.OrderDelivery is null)
            {
                return new LalamoveWebhookResultDTO(true);
            }

            if (order.RestaurantRef.HasValue)
            {
                orders.SelectRestaurantScope(order.RestaurantRef.Value);
            }

            var delivery = order.OrderDelivery;
            if (!delivery.LastEventTimestamp.HasValue || webhookEvent.Timestamp >= delivery.LastEventTimestamp.Value)
            {
                if (!string.IsNullOrWhiteSpace(webhookEvent.Status))
                {
                    delivery.Status = webhookEvent.Status;
                }

                if (!string.IsNullOrWhiteSpace(webhookEvent.ShareLink))
                {
                    delivery.ShareLink = webhookEvent.ShareLink;
                }

                if (!string.IsNullOrWhiteSpace(webhookEvent.DriverId))
                {
                    delivery.DriverId = webhookEvent.DriverId;
                }

                if (driver is not null)
                {
                    delivery.DriverName = driver.Name ?? delivery.DriverName;
                    delivery.DriverPhone = driver.Phone ?? delivery.DriverPhone;
                    delivery.DriverPlate = driver.PlateNumber ?? delivery.DriverPlate;
                }

                delivery.LastEventTimestamp = webhookEvent.Timestamp;
                delivery.LastError = null;
                delivery.UpdatedAt = now;

                if (string.Equals(delivery.Status, "COMPLETED", StringComparison.OrdinalIgnoreCase)
                    && order.Status == "ReadyForPickup"
                    && !order.OrderItems.Any(item => item.Status != "Ready"))
                {
                    CompleteReadyTakeawayOrder(order, null, now);
                }
            }

            return new LalamoveWebhookResultDTO(
                true,
                order.OrderId,
                order.RestaurantRef,
                order.CustomerUserRef,
                order.Status,
                delivery.Status);
        }, ct);

        return result;
    }

    public async Task<IReadOnlyList<TakeawayRealtimeUpdateDTO>> ReconcileTakeawayDeliveries(CancellationToken ct, DateTime? staleBefore = null)
    {
        if (lalamove is null || !lalamove.IsConfigured)
        {
            return [];
        }

        var candidates = await orders.GetOnlineActiveDeliveriesAsync(staleBefore, ct);
        if (candidates.Count == 0)
        {
            return [];
        }

        var updates = new List<TakeawayRealtimeUpdateDTO>();
        foreach (var candidate in candidates)
        {
            var restaurantId = candidate.RestaurantRef;
            var customerUserId = candidate.CustomerUserRef;
            var externalOrderId = candidate.OrderDelivery?.ExternalOrderId;
            if (!restaurantId.HasValue || !customerUserId.HasValue || string.IsNullOrWhiteSpace(externalOrderId))
            {
                continue;
            }

            try
            {
                var actor = new TakeawayActor(customerUserId.Value, true, "customer");
                var snapshot = await lalamove.GetOrderAsync(externalOrderId, ct);
                LalamoveDriverSnapshot? driver = null;
                if (!string.IsNullOrWhiteSpace(snapshot.DriverId)
                    && (string.IsNullOrWhiteSpace(candidate.OrderDelivery?.DriverName)
                        || !string.Equals(candidate.OrderDelivery?.DriverId, snapshot.DriverId, StringComparison.Ordinal)))
                {
                    driver = await TryGetDriverAsync(externalOrderId, snapshot.DriverId, ct);
                }

                var changed = await transaction.ExecuteAsync(async () =>
                {
                    var found = await FindTakeaway(restaurantId.Value, candidate.OrderId, actor, ct);
                    if (found.OrderDelivery is null)
                    {
                        return (TakeawayRealtimeUpdateDTO?)null;
                    }

                    var delivery = found.OrderDelivery;
                    var previousOrderStatus = found.Status;
                    var previousStatus = delivery.Status;
                    var previousShareLink = delivery.ShareLink;
                    var previousDriverId = delivery.DriverId;
                    var previousDriverName = delivery.DriverName;
                    var previousDriverPhone = delivery.DriverPhone;
                    var previousDriverPlate = delivery.DriverPlate;

                    var now = clock.GetUtcNow().UtcDateTime;
                    ApplySnapshotToDelivery(delivery, snapshot, driver, now);
                    if (string.Equals(delivery.Status, "COMPLETED", StringComparison.OrdinalIgnoreCase)
                        && found.Status == "ReadyForPickup"
                        && !found.OrderItems.Any(item => item.Status != "Ready"))
                    {
                        CompleteReadyTakeawayOrder(found, null, now);
                    }

                    var updated = !string.Equals(previousOrderStatus, found.Status, StringComparison.Ordinal)
                        || !string.Equals(previousStatus, delivery.Status, StringComparison.Ordinal)
                        || !string.Equals(previousShareLink, delivery.ShareLink, StringComparison.Ordinal)
                        || !string.Equals(previousDriverId, delivery.DriverId, StringComparison.Ordinal)
                        || !string.Equals(previousDriverName, delivery.DriverName, StringComparison.Ordinal)
                        || !string.Equals(previousDriverPhone, delivery.DriverPhone, StringComparison.Ordinal)
                        || !string.Equals(previousDriverPlate, delivery.DriverPlate, StringComparison.Ordinal);

                    return updated
                        ? new TakeawayRealtimeUpdateDTO(
                            found.OrderId,
                            restaurantId.Value,
                            found.CustomerUserRef,
                            "delivery_updated",
                            found.Status,
                            found.PaymentStatus,
                            delivery.Status)
                        : null;
                }, ct);

                if (changed is not null)
                {
                    updates.Add(changed);
                }
            }
            catch (Exception) when (!ct.IsCancellationRequested)
            {
                // Transient Lalamove or concurrency errors retry on the next reconciliation tick.
            }
        }

        return updates;
    }

    private async Task<LalamoveQuotationResult> QuoteDeliveryStopAsync(
        Guid restaurantId,
        string address,
        decimal latitude,
        decimal longitude,
        string? serviceType,
        CancellationToken ct)
    {
        EnsureLalamoveConfigured();
        var origin = await RequireDeliveryRestaurantAsync(restaurantId, requireHotline: false, ct);
        return await lalamove!.GetQuotationAsync(
            new LalamoveStop(origin.Latitude!.Value, origin.Longitude!.Value, origin.Address),
            new LalamoveStop(latitude, longitude, address),
            serviceType,
            ct);
    }

    private async Task<RestaurantLocationInfo> RequireDeliveryRestaurantAsync(
        Guid restaurantId, bool requireHotline, CancellationToken ct)
    {
        if (restaurantLocations is null)
        {
            throw new OrderingException(503, "Dịch vụ tra cứu địa chỉ nhà hàng chưa được cấu hình.");
        }

        var origin = await restaurantLocations.GetLocationAsync(restaurantId, ct);
        if (string.IsNullOrWhiteSpace(origin.Address) || !origin.Latitude.HasValue || !origin.Longitude.HasValue)
        {
            throw new OrderingException(409, "Nhà hàng chưa cấu hình đầy đủ địa chỉ và tọa độ để giao hàng qua Lalamove.");
        }

        if (requireHotline && string.IsNullOrWhiteSpace(origin.Hotline))
        {
            throw new OrderingException(409, "Nhà hàng chưa cấu hình số hotline để gọi tài xế Lalamove.");
        }

        return origin;
    }

    private void EnsureLalamoveConfigured()
    {
        if (lalamove is null || !lalamove.IsConfigured)
        {
            throw new OrderingException(503, "Dịch vụ giao hàng Lalamove Sandbox chưa được cấu hình API Key.");
        }
    }

    private OrderDelivery EnsureOrderDeliveryRecord(Order order, Guid restaurantId, string serviceType)
    {
        if (order.OrderDelivery is not null)
        {
            return order.OrderDelivery;
        }

        var created = new OrderDelivery
        {
            OrderDeliveryId = Guid.NewGuid(),
            OrderId = order.OrderId,
            RestaurantId = restaurantId,
            Provider = LalamoveProvider,
            ServiceType = serviceType,
            Status = "PendingDispatch",
            FeeAmount = order.DeliveryFee,
            Currency = "VND",
            CreatedAt = clock.GetUtcNow().UtcDateTime,
            UpdatedAt = clock.GetUtcNow().UtcDateTime
        };
        order.OrderDelivery = created;
        orders.AddDelivery(created);
        return created;
    }

    private static void ApplySnapshotToDelivery(
        OrderDelivery delivery, LalamoveOrderSnapshot snapshot, LalamoveDriverSnapshot? driver, DateTime now)
    {
        if (!string.IsNullOrWhiteSpace(snapshot.Status))
        {
            delivery.Status = snapshot.Status;
        }

        if (snapshot.FeeAmount.HasValue)
        {
            delivery.FeeAmount = snapshot.FeeAmount.Value;
        }

        if (!string.IsNullOrWhiteSpace(snapshot.Currency))
        {
            delivery.Currency = snapshot.Currency;
        }

        delivery.ShareLink = snapshot.ShareLink ?? delivery.ShareLink;
        delivery.DriverId = snapshot.DriverId ?? delivery.DriverId;
        delivery.DriverName = driver?.Name ?? snapshot.DriverName ?? delivery.DriverName;
        delivery.DriverPhone = driver?.Phone ?? snapshot.DriverPhone ?? delivery.DriverPhone;
        delivery.DriverPlate = driver?.PlateNumber ?? snapshot.DriverPlate ?? delivery.DriverPlate;
        delivery.LastError = null;
        delivery.UpdatedAt = now;
    }

    private async Task<LalamoveDriverSnapshot?> TryGetDriverAsync(string externalOrderId, string driverId, CancellationToken ct)
    {
        try
        {
            return await lalamove!.GetDriverAsync(externalOrderId, driverId, ct);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            return null;
        }
    }

    private static string NormalizeFulfillmentType(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || string.Equals(value.Trim(), "Pickup", StringComparison.OrdinalIgnoreCase))
        {
            return "Pickup";
        }

        if (string.Equals(value.Trim(), "Delivery", StringComparison.OrdinalIgnoreCase))
        {
            return "Delivery";
        }

        throw new OrderingException(400, "Hình thức nhận món phải là Pickup hoặc Delivery.");
    }

    private static void ValidateDeliveryAddress(string? address, decimal? latitude, decimal? longitude, string? note)
    {
        if (string.IsNullOrWhiteSpace(address) || address.Length > 500)
        {
            throw new OrderingException(400, "Vui lòng nhập địa chỉ giao hàng hợp lệ (tối đa 500 ký tự).");
        }

        if (!latitude.HasValue || !longitude.HasValue || latitude.Value is < -90m or > 90m || longitude.Value is < -180m or > 180m)
        {
            throw new OrderingException(400, "Vui lòng cung cấp tọa độ vĩ độ/kinh độ hợp lệ cho điểm giao hàng.");
        }

        if (note is not null && note.Length > 500)
        {
            throw new OrderingException(400, "Ghi chú giao hàng tối đa 500 ký tự.");
        }
    }
}
