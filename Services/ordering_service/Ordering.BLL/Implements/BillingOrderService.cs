using System.Text.Json;
using Ordering.BLL.Interfaces;
using Ordering.Common.DTOs;
using Ordering.Common.Exceptions;
using Ordering.DAL.Interfaces;
using Ordering.DAL.Models;

namespace Ordering.BLL.Implements;

public sealed class BillingOrderService(
    IOrderRepository orders,
    IBillingSessionClient sessions,
    IOrderReportAccess reportAccess,
    IOrderItemReturnRepository? itemReturns = null, ISplitBalanceClient? splits = null) : IBillingOrderService
{
    public async Task<IReadOnlyList<OrderReportSnapshotDTO>> GetReportItemsByLines(Guid restaurantId, Guid[] lineIds, CancellationToken ct)
    {
        await RequireReportAccess(restaurantId, lineIds, ct);
        return await orders.GetReportItemsByLinesAsync(restaurantId, lineIds, ct);
    }

    public async Task<IReadOnlyList<OrderReportChannelDTO>> GetReportChannels(Guid restaurantId, Guid[] orderIds, CancellationToken ct)
    {
        await RequireReportAccess(restaurantId, orderIds, ct);
        return await orders.GetReportChannelsAsync(restaurantId, orderIds, ct);
    }

    public async Task<IReadOnlyList<OrderReportSnapshotDTO>> GetReportItems(Guid restaurantId, Guid[] orderIds, CancellationToken ct)
    {
        await RequireReportAccess(restaurantId, orderIds, ct);
        return await orders.GetReportItemsAsync(restaurantId, orderIds, ct);
    }

    private async Task RequireReportAccess(Guid restaurantId, Guid[] orderIds, CancellationToken ct)
    {
        if (restaurantId == Guid.Empty || orderIds.Length is < 1 or > 100
            || orderIds.Any(value => value == Guid.Empty) || orderIds.Distinct().Count() != orderIds.Length)
        {
            throw new OrderingException(400, "Yêu cầu nhà hàng hợp lệ và từ 1 đến 100 mã đơn khác nhau.");
        }

        await reportAccess.RequireManager(restaurantId, ct);
    }

    public Task<BillingOrderSnapshotDTO> GetBySession(Guid sessionId, CancellationToken ct)
    {
        return GetBySession(sessionId, null, ct);
    }

    public async Task<BillingOrderSnapshotDTO> GetBySession(Guid sessionId, Guid? jointBillId, CancellationToken ct)
    {
        if (sessionId == Guid.Empty)
        {
            throw new OrderingException(400, "Mã phiên bàn không hợp lệ hoặc bị trống.");
        }

        var (restaurantId, customerRef) = await sessions.GetSessionInfoForBillingAsync(sessionId, ct);
        var snapshot = await GetForRestaurant(sessionId, restaurantId, jointBillId, ct);
        snapshot.CustomerRef = customerRef;
        return snapshot;
    }

    public Task<BillingOrderSnapshotDTO> GetForRestaurant(Guid sessionId, Guid restaurantId, CancellationToken ct)
    {
        return GetForRestaurant(sessionId, restaurantId, null, ct);
    }

    public async Task<BillingOrderSnapshotDTO> GetForRestaurant(Guid sessionId, Guid restaurantId, Guid? jointBillId, CancellationToken ct)
    {
        var source = await orders.GetForBillingAsync(sessionId, ct);
        var paid = splits is null ? new Dictionary<Guid, int>() : await splits.GetAsync(sessionId, false, ct);
        Dictionary<Guid, OrderItemReturn> committedByItemId = [];
        if (jointBillId.HasValue && jointBillId.Value != Guid.Empty && itemReturns is not null)
        {
            var committed = await itemReturns.GetCommittedByJointBillIdAsync(jointBillId.Value, ct);
            committedByItemId = committed
                .Where(value => value.TableSessionRef == sessionId)
                .ToDictionary(value => value.OrderItemId);
        }

        var candidateOrders = source.Where(order =>
            order.Status is "PendingConfirmation" or "Confirmed" or "Ready" or "Served"
            || (jointBillId.HasValue
                && order.Status == "Cancelled"
                && order.OrderItems.Any(item => committedByItemId.ContainsKey(item.OrderItemId))))
            .ToList();

        var result = new BillingOrderSnapshotDTO
        {
            TableSessionId = sessionId,
            RestaurantId = restaurantId,
            PendingOrderCount = source.Count(order => order.Status == "PendingConfirmation")
        };

        foreach (var order in candidateOrders)
        {
            foreach (var item in order.OrderItems)
            {
                if (item.CancelledQuantity < 0 || item.CancelledQuantity > item.Quantity)
                {
                    throw new OrderingException(409, "Món ăn có số lượng hủy không nhất quán.");
                }

                committedByItemId.TryGetValue(item.OrderItemId, out var committedReturn);
                var committedReturnQty = committedReturn?.Quantity ?? 0;
                var beforeSplit = item.Quantity - item.CancelledQuantity + committedReturnQty;
                var remainingQty = beforeSplit - paid.GetValueOrDefault(item.OrderItemId);
                if (remainingQty < 0)
                {
                    throw new OrderingException(409, "Số lượng đã thanh toán vượt số lượng món.");
                }

                if ((item.Status == "Cancelled" && committedReturnQty == 0) || remainingQty <= 0)
                {
                    continue;
                }

                if (!item.OriginalTableRef.HasValue || item.OriginalTableRef == Guid.Empty)
                {
                    throw new OrderingException(409, "Món ăn bị thiếu thông tin bàn phục vụ gốc.");
                }

                var pendingCancellation = item.CancellationRequests
                    .Where(req => req.Status == "Pending")
                    .Sum(req => req.Quantity);

                var lineStatus = item.Status == "Cancelled" && committedReturn is not null
                    ? ReadStatusBefore(committedReturn.SnapshotJson)
                    : item.Status;

                var target = order.Status == "PendingConfirmation" ? result.PendingItems : result.Items;
                target.Add(new BillingOrderLineDTO
                {
                    OrderStatus = order.Status == "Cancelled" && committedReturn is not null ? lineStatus : order.Status,
                    OrderId = order.OrderId,
                    OrderItemId = item.OrderItemId,
                    ItemId = item.ItemRef,
                    OriginalTableId = item.OriginalTableRef.Value,
                    ComboGroupId = item.ComboGroupId,
                    Name = item.NameSnapshot,
                    Quantity = remainingQty,
                    UnitPrice = item.UnitPriceSnapshot,
                    CogsSnapshot = item.GetCookingCost() is decimal cost ? decimal.Round(cost * remainingQty / beforeSplit, 2, MidpointRounding.AwayFromZero) : null,
                    Status = lineStatus,
                    IsReturnable = !item.ComboGroupId.HasValue && order.Status != "PendingConfirmation",
                    PendingCancellationQuantity = pendingCancellation,
                    CommittedReturnQuantity = committedReturnQty,
                    Options = item.OrderItemOptions.OrderBy(option => option.OptionRef).Select(option => new QuotedOptionDTO
                    {
                        OptionId = option.OptionRef,
                        Name = option.NameSnapshot,
                        Quantity = option.Quantity,
                        ExtraPrice = option.ExtraPriceSnapshot
                    }).ToList()
                });
            }
        }

        return result;
    }

    private static string ReadStatusBefore(string snapshotJson)
    {
        if (string.IsNullOrWhiteSpace(snapshotJson))
        {
            return "Served";
        }

        try
        {
            using var doc = JsonDocument.Parse(snapshotJson);
            if (doc.RootElement.TryGetProperty("ItemStatusBefore", out var statusProp)
                && statusProp.ValueKind == JsonValueKind.String)
            {
                var status = statusProp.GetString();
                if (!string.IsNullOrWhiteSpace(status))
                {
                    return status;
                }
            }
        }
        catch (JsonException)
        {
        }

        return "Served";
    }
}
