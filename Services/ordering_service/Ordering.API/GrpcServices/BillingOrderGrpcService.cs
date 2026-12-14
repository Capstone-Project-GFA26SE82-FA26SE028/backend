using System.Globalization;
using Backend.Contracts.Ordering;
using Grpc.Core;
using Ordering.BLL.Interfaces;
using Ordering.Common.DTOs;
using Shared.Persistence.RestaurantIsolation;

namespace Ordering.API.GrpcServices;

public sealed class BillingOrderGrpcService(IBillingOrderService service, IOrderingAccess access, RestaurantDataScope scope)
    : BillingOrderGrpc.BillingOrderGrpcBase
{
    public override async Task<BillingOrderSnapshot> GetBySession(BillingOrderRequest request, ServerCallContext context)
    {
        return Map(await service.GetBySession(
            ParseSessionId(request.TableSessionId),
            ParseOptionalJointBillId(request),
            context.CancellationToken));
    }

    public override async Task<BillingOrderSnapshot> GetForPaymentReview(BillingOrderRequest request, ServerCallContext context)
    {
        var id = ParseSessionId(request.TableSessionId);
        await access.RequireAsync(id, null, string.Empty, context.CancellationToken);
        var restaurantId = scope.RestaurantId
            ?? throw new RpcException(new Status(StatusCode.PermissionDenied, "Không xác định được phạm vi nhà hàng."));
        return Map(await service.GetForRestaurant(
            id,
            restaurantId,
            ParseOptionalJointBillId(request),
            context.CancellationToken));
    }

    public override async Task<OrderReportChannelsReply> GetReportChannels(OrderReportChannelsRequest request, ServerCallContext context)
    {
        if (!Guid.TryParse(request.RestaurantId, out var restaurantId)
            || request.OrderIds.Any(value => !Guid.TryParse(value, out _)))
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Mã nhà hàng hoặc đơn không hợp lệ."));
        }

        var values = await service.GetReportChannels(restaurantId, request.OrderIds.Select(Guid.Parse).ToArray(), context.CancellationToken);
        var reply = new OrderReportChannelsReply
        {
            RestaurantId = restaurantId.ToString()
        };
        reply.Items.AddRange(values.Select(value => new OrderReportChannelInfo
        {
            OrderId = value.OrderId.ToString(),
            Channel = value.Channel
        }));
        return reply;
    }

    public override async Task<ReportOrdersReply> GetReportItems(OrderReportChannelsRequest request, ServerCallContext context)
    {
        if (!Guid.TryParse(request.RestaurantId, out var restaurantId)
            || request.OrderIds.Any(value => !Guid.TryParse(value, out _)))
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Mã nhà hàng hoặc đơn không hợp lệ."));
        }

        var values = await service.GetReportItems(restaurantId, request.OrderIds.Select(Guid.Parse).ToArray(), context.CancellationToken);
        return MapReports(restaurantId, values);
    }

    public override async Task<ReportOrdersReply> GetReportItemsByLines(OrderReportLineLookupRequest request, ServerCallContext context)
    {
        if (!Guid.TryParse(request.RestaurantId, out var restaurantId)
            || request.OrderItemIds.Any(value => !Guid.TryParse(value, out _)))
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Mã nhà hàng hoặc dòng món không hợp lệ."));
        }

        var values = await service.GetReportItemsByLines(restaurantId, request.OrderItemIds.Select(Guid.Parse).ToArray(), context.CancellationToken);
        return MapReports(restaurantId, values);
    }

    private static ReportOrdersReply MapReports(Guid restaurantId, IReadOnlyList<OrderReportSnapshotDTO> values)
    {
        var reply = new ReportOrdersReply
        {
            RestaurantId = restaurantId.ToString()
        };
        reply.Items.AddRange(values.Select(order =>
        {
            var snapshot = new ReportOrderSnapshotInfo
            {
                OrderId = order.OrderId.ToString(),
                Channel = order.Channel,
                Status = order.Status
            };
            snapshot.Items.AddRange(order.Items.Select(item =>
            {
                var line = new ReportOrderItemInfo
                {
                    OrderItemId = item.OrderItemId.ToString(),
                    ItemId = item.ItemId.ToString(),
                    Name = item.Name,
                    UnitPrice = item.UnitPrice.ToString(CultureInfo.InvariantCulture),
                    Quantity = item.Quantity,
                    CancelledQuantity = item.CancelledQuantity,
                    Status = item.Status,
                    CookingStarted = item.CookingStarted
                };
                if (item.CogsSnapshot.HasValue)
                {
                    line.CogsSnapshot = item.CogsSnapshot.Value.ToString(CultureInfo.InvariantCulture);
                }

                line.Options.AddRange(item.Options.Select(option => new QuotedOptionInfo
                {
                    OptionId = option.OptionId.ToString(),
                    Name = option.Name,
                    Quantity = option.Quantity,
                    ExtraPrice = option.ExtraPrice.ToString(CultureInfo.InvariantCulture)
                }));
                return line;
            }));
            return snapshot;
        }));
        return reply;
    }

    private static Guid ParseSessionId(string value)
    {
        if (!Guid.TryParse(value, out var id) || id == Guid.Empty)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Mã phiên bàn không hợp lệ hoặc bị trống."));
        }

        return id;
    }

    private static Guid? ParseOptionalJointBillId(BillingOrderRequest request)
    {
        if (!request.HasJointBillId || string.IsNullOrWhiteSpace(request.JointBillId))
        {
            return null;
        }

        if (!Guid.TryParse(request.JointBillId, out var id) || id == Guid.Empty)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Mã hóa đơn tạm/gộp không hợp lệ."));
        }

        return id;
    }

    private static BillingOrderSnapshot Map(BillingOrderSnapshotDTO source)
    {
        var reply = new BillingOrderSnapshot
        {
            TableSessionId = source.TableSessionId.ToString(),
            RestaurantId = source.RestaurantId.ToString(),
            PendingOrderCount = source.PendingOrderCount
        };
        if (source.CustomerRef.HasValue)
        {
            reply.CustomerRef = source.CustomerRef.Value.ToString();
        }
        reply.Items.AddRange(source.Items.Select(MapLine));
        reply.PendingItems.AddRange(source.PendingItems.Select(MapLine));
        return reply;
    }

    private static BillingOrderLine MapLine(BillingOrderLineDTO line)
    {
        var value = new BillingOrderLine
        {
            OrderStatus = line.OrderStatus,
            OrderId = line.OrderId.ToString(),
            OrderItemId = line.OrderItemId.ToString(),
            ItemId = line.ItemId.ToString(),
            OriginalTableId = line.OriginalTableId.ToString(),
            Name = line.Name,
            Quantity = line.Quantity,
            UnitPrice = line.UnitPrice.ToString(CultureInfo.InvariantCulture),
            Status = line.Status,
            IsReturnable = line.IsReturnable,
            PendingCancellationQuantity = line.PendingCancellationQuantity,
            CommittedReturnQuantity = line.CommittedReturnQuantity
        };
        if (line.ComboGroupId.HasValue)
        {
            value.ComboGroupId = line.ComboGroupId.Value.ToString();
        }

        if (line.CogsSnapshot.HasValue)
        {
            value.CogsSnapshot = line.CogsSnapshot.Value.ToString(CultureInfo.InvariantCulture);
        }

        value.Options.AddRange(line.Options.Select(option => new QuotedOptionInfo
        {
            OptionId = option.OptionId.ToString(),
            Name = option.Name,
            Quantity = option.Quantity,
            ExtraPrice = option.ExtraPrice.ToString(CultureInfo.InvariantCulture)
        }));
        return value;
    }

}
