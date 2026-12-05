using Billing.BLL.Interfaces;
using Billing.Common.DTOs;
using Billing.DAL.Models;

namespace Billing.BLL.Implements;

internal static class ReportSnapshotRecovery
{
    public static async Task<IReadOnlyDictionary<Guid, BillItemSnapshot>> LoadAsync(Guid restaurantId,
        IEnumerable<BillLine> source, IRestaurantReportItemsClient? client, CancellationToken ct)
    {
        var result = new Dictionary<Guid, BillItemSnapshot>();
        if (client is null)
        {
            return result;
        }

        var lines = source.DistinctBy(line => line.BillLineId).Where(line => line.OrderItemRef != Guid.Empty
            && (ReportSnapshotReader.Read(line.ItemSnapshot) is not { } snapshot
                || snapshot.OrderId == Guid.Empty || snapshot.ItemId == Guid.Empty || string.IsNullOrWhiteSpace(snapshot.Name))).ToArray();
        if (lines.Length == 0)
        {
            return result;
        }

        var orders = await client.GetItemsByLinesAsync(restaurantId, lines.Select(line => line.OrderItemRef).Distinct().ToArray(), ct);
        var items = orders.Values.SelectMany(order => order.Items.Select(item => (Order: order, Item: item)))
            .GroupBy(value => value.Item.OrderItemId).Where(group => group.Count() == 1)
            .ToDictionary(group => group.Key, group => group.Single());
        foreach (var line in lines)
        {
            if (!items.TryGetValue(line.OrderItemRef, out var value) || value.Order.OrderId == Guid.Empty
                || value.Item.ItemId == Guid.Empty || string.IsNullOrWhiteSpace(value.Item.Name)
                || line.Quantity <= 0 || line.Quantity > value.Item.Quantity || value.Item.UnitPrice < 0
                || value.Item.Options.Any(option => option.OptionId == Guid.Empty || option.Quantity <= 0 || option.ExtraPrice < 0))
            {
                continue;
            }

            try
            {
                var existing = ReportSnapshotReader.Read(line.ItemSnapshot);
                if ((existing is not null && existing.OrderId != Guid.Empty && existing.OrderId != value.Order.OrderId)
                    || (existing is not null && existing.ItemId != Guid.Empty && existing.ItemId != value.Item.ItemId)
                    || decimal.Round(value.Item.UnitPrice + value.Item.Options.Sum(option => option.Quantity * option.ExtraPrice),
                        2, MidpointRounding.AwayFromZero) != line.UnitPriceSnapshot)
                {
                    continue;
                }

                result.Add(line.BillLineId, new BillItemSnapshot
                {
                    SourceFingerprint = existing?.SourceFingerprint ?? string.Empty,
                    OrderId = value.Order.OrderId,
                    ItemId = value.Item.ItemId,
                    Name = value.Item.Name,
                    Status = value.Item.Status,
                    BaseUnitPrice = value.Item.UnitPrice,
                    Options = value.Item.Options.ToList()
                });
            }
            catch (OverflowException)
            {
                // An invalid historical price remains incomplete; it never becomes a current Catalog price.
            }
        }

        return result;
    }
}
