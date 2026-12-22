using System.Globalization;
using Backend.Contracts.Ordering;
using Grpc.Core;
using Ordering.BLL.Interfaces;
using Ordering.Common.DTOs;
using Shared.Persistence.RestaurantIsolation;
using Ordering.Common.Exceptions;

namespace Ordering.API.GrpcServices;

public sealed class OrderGrpcService(IOrderService service, RestaurantDataScope scope) : OrderGrpc.OrderGrpcBase
{
    public override async Task<PopularItemsReply> GetPopularItems(PopularItemsRequest request, ServerCallContext context)
    {
        var access = request.Access ?? new OrderingAccess();
        var tableSessionId = string.IsNullOrWhiteSpace(access.TableSessionId)
            ? Guid.Empty
            : Guid.Parse(access.TableSessionId);
        Guid? customerRef = request.HasCustomerRef && Guid.TryParse(request.CustomerRef, out var parsedRef) && parsedRef != Guid.Empty
            ? parsedRef
            : null;
        var result = await service.GetPopularItems(
            tableSessionId,
            access.GuestToken,
            scope.RestaurantId,
            customerRef,
            request.Limit,
            request.Days,
            context.CancellationToken);

        var reply = new PopularItemsReply
        {
            RestaurantId = result.RestaurantId.ToString(),
            IsCustomerAuthenticated = result.IsCustomerAuthenticated
        };
        if (!string.IsNullOrWhiteSpace(result.CustomerName))
        {
            reply.CustomerName = result.CustomerName;
        }

        reply.Items.AddRange(result.Items.Select(item => new PopularItemInfo
        {
            ItemId = item.ItemId.ToString(),
            TotalQuantity = item.TotalQuantity,
            OrderCount = item.OrderCount
        }));
        reply.CustomerFavorites.AddRange(result.CustomerFavorites.Select(item => new PopularItemInfo
        {
            ItemId = item.ItemId.ToString(),
            TotalQuantity = item.TotalQuantity,
            OrderCount = item.OrderCount
        }));
        return reply;
    }

    public override async Task<RefundAccountInfo> GetRefundAccount(TakeawayIdRequest request, ServerCallContext context)
    {
        return MapRefund(await service.GetRefundAccount(Guid.Parse(request.RestaurantId), Guid.Parse(request.OrderId), context.CancellationToken));
    }

    public override async Task<RefundAccountInfo> SaveRefundAccount(RefundAccountRequest request, ServerCallContext context)
    {
        return MapRefund(await service.SaveRefundAccount(Guid.Parse(request.RestaurantId), Guid.Parse(request.OrderId), new RefundAccountDTO
        {
            BankName = request.BankName,
            AccountNumber = request.AccountNumber,
            AccountHolder = request.AccountHolder
        }, context.CancellationToken));
    }

    private static RefundAccountInfo MapRefund(RefundAccountDTO value)
    {
        return new RefundAccountInfo
        {
            Submitted = value.Submitted,
            BankName = value.BankName,
            AccountNumber = value.AccountNumber,
            AccountHolder = value.AccountHolder
        };
    }

    public override async Task<CreateOrderReply> CreateTakeaway(TakeawayCreateRequest request, ServerCallContext context)
    {
        if (request.Items.Count > 0)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Vui lòng gửi giỏ hàng của khách hàng thay vì danh sách món do nhân viên nhập."));
        }

        decimal? deliveryLatitude = null;
        if (request.HasDeliveryLatitude)
        {
            if (!decimal.TryParse(request.DeliveryLatitude, NumberStyles.Any, CultureInfo.InvariantCulture, out var parsedLat))
            {
                throw new OrderingException(400, "Vĩ độ giao hàng không hợp lệ.");
            }

            deliveryLatitude = parsedLat;
        }

        decimal? deliveryLongitude = null;
        if (request.HasDeliveryLongitude)
        {
            if (!decimal.TryParse(request.DeliveryLongitude, NumberStyles.Any, CultureInfo.InvariantCulture, out var parsedLng))
            {
                throw new OrderingException(400, "Kinh độ giao hàng không hợp lệ.");
            }

            deliveryLongitude = parsedLng;
        }

        var (order, created) = await service.CreateTakeaway(Guid.Parse(request.RestaurantId),
            request.IdempotencyKey, new SubmitTakeawayDTO
            {
                CartId = Guid.Parse(request.CartId),
                CartVersion = request.CartVersion,
                PickupName = request.PickupName,
                PickupPhone = request.PickupPhone,
                FulfillmentType = string.IsNullOrWhiteSpace(request.FulfillmentType) ? "Pickup" : request.FulfillmentType,
                DeliveryAddress = request.HasDeliveryAddress ? request.DeliveryAddress : null,
                DeliveryLatitude = deliveryLatitude,
                DeliveryLongitude = deliveryLongitude,
                DeliveryNote = request.HasDeliveryNote ? request.DeliveryNote : null,
                DeliveryQuotationId = request.HasDeliveryQuotationId ? request.DeliveryQuotationId : null
            }, context.CancellationToken);
        return new CreateOrderReply
        {
            Result = OrderingMapping.Map(order),
            Created = created
        };
    }

    public override async Task<TakeawayDeliveryQuoteReply> QuoteTakeawayDelivery(
        TakeawayDeliveryQuoteRequest request, ServerCallContext context)
    {
        if (!decimal.TryParse(request.DeliveryLatitude, NumberStyles.Any, CultureInfo.InvariantCulture, out var latitude)
            || !decimal.TryParse(request.DeliveryLongitude, NumberStyles.Any, CultureInfo.InvariantCulture, out var longitude))
        {
            throw new OrderingException(400, "Tọa độ giao hàng không hợp lệ.");
        }

        var quote = await service.QuoteTakeawayDelivery(
            Guid.Parse(request.RestaurantId),
            new TakeawayDeliveryQuoteRequestDTO
            {
                DeliveryAddress = request.DeliveryAddress,
                DeliveryLatitude = latitude,
                DeliveryLongitude = longitude,
                ServiceType = request.HasServiceType ? request.ServiceType : null
            },
            context.CancellationToken);
        var reply = new TakeawayDeliveryQuoteReply
        {
            QuotationId = quote.QuotationId,
            ServiceType = quote.ServiceType,
            FeeAmount = quote.FeeAmount.ToString(CultureInfo.InvariantCulture),
            Currency = quote.Currency,
            ExpiresAt = quote.ExpiresAt.ToString("O", CultureInfo.InvariantCulture)
        };
        if (quote.DistanceMeters.HasValue)
        {
            reply.DistanceMeters = quote.DistanceMeters.Value;
        }

        return reply;
    }

    public override async Task<OrderInfo> DispatchTakeawayDelivery(TakeawayIdRequest request, ServerCallContext context)
    {
        return OrderingMapping.Map(await service.DispatchTakeawayDelivery(
            Guid.Parse(request.RestaurantId),
            Guid.Parse(request.OrderId),
            request.Version,
            context.CancellationToken));
    }

    public override async Task<OrderInfo> SyncTakeawayDelivery(TakeawayIdRequest request, ServerCallContext context)
    {
        return OrderingMapping.Map(await service.SyncTakeawayDelivery(
            Guid.Parse(request.RestaurantId),
            Guid.Parse(request.OrderId),
            context.CancellationToken));
    }

    public override async Task<OrderInfo> CancelTakeawayDelivery(TakeawayIdRequest request, ServerCallContext context)
    {
        return OrderingMapping.Map(await service.CancelTakeawayDelivery(
            Guid.Parse(request.RestaurantId),
            Guid.Parse(request.OrderId),
            request.Version,
            context.CancellationToken));
    }

    public override async Task<LalamoveWebhookReply> ProcessLalamoveWebhook(
        LalamoveWebhookRequest request, ServerCallContext context)
    {
        var result = await service.ProcessLalamoveWebhook(request.RawBody, request.RequestPath, context.CancellationToken);
        var reply = new LalamoveWebhookReply
        {
            Received = result.Received
        };
        if (result.OrderId.HasValue)
        {
            reply.OrderId = result.OrderId.Value.ToString();
        }

        if (result.RestaurantId.HasValue)
        {
            reply.RestaurantId = result.RestaurantId.Value.ToString();
        }

        if (result.CustomerUserId.HasValue)
        {
            reply.CustomerUserId = result.CustomerUserId.Value.ToString();
        }

        if (!string.IsNullOrEmpty(result.OrderStatus))
        {
            reply.OrderStatus = result.OrderStatus;
        }

        if (!string.IsNullOrEmpty(result.DeliveryStatus))
        {
            reply.DeliveryStatus = result.DeliveryStatus;
        }

        return reply;
    }

    public override async Task<OrderInfo> GetTakeawayById(TakeawayIdRequest request, ServerCallContext context)
    {
        return OrderingMapping.Map(await service.GetTakeawayById(Guid.Parse(request.RestaurantId),
            Guid.Parse(request.OrderId), context.CancellationToken));
    }

    public override async Task<OrderListReply> GetAllTakeaway(TakeawayListRequest request, ServerCallContext context)
    {
        var orders = await service.GetAllTakeaway(Guid.Parse(request.RestaurantId),
            request.HasStatus ? request.Status : null, request.Page, request.PageSize, context.CancellationToken);
        var reply = new OrderListReply();
        reply.Items.AddRange(orders.Select(OrderingMapping.Map));
        return reply;
    }

    public override async Task<MyTakeawayOrdersReply> GetMyTakeawayOrders(MyTakeawayOrdersRequest request,
        ServerCallContext context)
    {
        var (items, totalCount) = await service.GetMyTakeawayOrders(
            request.HasStatus ? request.Status : null, request.Page, request.PageSize, context.CancellationToken);
        var reply = new MyTakeawayOrdersReply
        {
            TotalCount = totalCount
        };
        reply.Items.AddRange(items.Select(OrderingMapping.Map));
        return reply;
    }

    public override async Task<OrderInfo> CollectTakeaway(TakeawayIdRequest request, ServerCallContext context)
    {
        return OrderingMapping.Map(await service.CollectTakeaway(Guid.Parse(request.RestaurantId),
            Guid.Parse(request.OrderId), request.Version, request.PickupCode, request.HandoverConfirmed, context.CancellationToken));
    }

    public override async Task<OrderInfo> CancelTakeaway(TakeawayIdRequest request, ServerCallContext context)
    {
        return OrderingMapping.Map(await service.CancelTakeaway(Guid.Parse(request.RestaurantId),
            Guid.Parse(request.OrderId), request.Version, context.CancellationToken, request.Reason));
    }

    public override async Task<OrderInfo> AcceptTakeaway(TakeawayIdRequest request, ServerCallContext context)
    {
        return OrderingMapping.Map(await service.AcceptTakeaway(Guid.Parse(request.RestaurantId),
            Guid.Parse(request.OrderId), request.Version, context.CancellationToken));
    }

    public override async Task<OrderInfo> RejectTakeaway(TakeawayIdRequest request, ServerCallContext context)
    {
        return OrderingMapping.Map(await service.RejectTakeaway(Guid.Parse(request.RestaurantId),
            Guid.Parse(request.OrderId), request.Version, request.Reason, context.CancellationToken));
    }

    public override async Task<OrderInfo> VerifyTakeawayRefund(TakeawayIdRequest request, ServerCallContext context)
    {
        return OrderingMapping.Map(await service.VerifyTakeawayRefund(
            Guid.Parse(request.RestaurantId),
            Guid.Parse(request.OrderId),
            request.RefundReceiptImage.ToByteArray(),
            request.RefundReference,
            context.CancellationToken));
    }

    public override async Task<CreateOrderReply> Create(CreateOrderRequest request, ServerCallContext context)
    {
        var access = request.Access ?? new OrderingAccess();
        var (order, created) = await service.Create(
            Guid.Parse(access.TableSessionId),
            request.IdempotencyKey,
            new CreateOrderDTO
            {
                CartId = request.HasCartId ? Guid.Parse(request.CartId) : null,
                CartVersion = request.HasCartVersion ? request.CartVersion : null,
                TableId = request.HasTableId ? Guid.Parse(request.TableId) : null,
                Channel = request.HasChannel ? request.Channel : null,
                Items = request.Items.Select(OrderingMapping.ReadSelection).ToList()
            },
            access.GuestToken,
            context.CancellationToken);

        return new CreateOrderReply
        {
            Result = OrderingMapping.Map(order),
            Created = created
        };
    }

    public override async Task<OrderInfo> GetById(OrderIdRequest request, ServerCallContext context)
    {
        var access = request.Access ?? new OrderingAccess();
        return OrderingMapping.Map(await service.GetById(
            Guid.Parse(access.TableSessionId),
            Guid.Parse(request.OrderId),
            access.GuestToken,
            context.CancellationToken));
    }

    public override async Task<OrderListReply> GetAll(OrderListRequest request, ServerCallContext context)
    {
        var access = request.Access ?? new OrderingAccess();
        var orders = await service.GetAll(
            Guid.Parse(access.TableSessionId),
            request.Page,
            request.PageSize,
            access.GuestToken,
            context.CancellationToken);

        var reply = new OrderListReply();
        reply.Items.AddRange(orders.Select(OrderingMapping.Map));
        return reply;
    }

    public override async Task<OrderInfo> Confirm(OrderIdRequest request, ServerCallContext context)
    {
        var access = request.Access ?? new OrderingAccess();
        return OrderingMapping.Map(await service.Confirm(
            Guid.Parse(access.TableSessionId),
            Guid.Parse(request.OrderId),
            request.Version,
            context.CancellationToken));
    }

    public override async Task<OrderInfo> ServeItem(ServeOrderItemRequest request, ServerCallContext context)
    {
        var access = request.Access ?? new OrderingAccess();
        return OrderingMapping.Map(await service.ServeItem(
            Guid.Parse(access.TableSessionId),
            Guid.Parse(request.OrderId),
            Guid.Parse(request.OrderItemId),
            request.HasVersion ? request.Version : null,
            context.CancellationToken));
    }
}
