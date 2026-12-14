using System.Globalization;
using System.Text.Json;
using Billing.Common.Constants;
using Billing.Common.Exceptions;
using Billing.BLL.Interfaces;
using Billing.Common.DTOs;
using Billing.Common.Settings;
using Billing.DAL.Interfaces;
using Billing.DAL.Models;
using Microsoft.Extensions.Options;

namespace Billing.BLL.Implements;

public sealed class RestaurantSalesReportService(IRestaurantReportService periods,
    IRestaurantReportRepository repository, IOptions<CashPaymentSettings> cash, IRestaurantReportOrderClient orderChannels, IRestaurantReportItemsClient? historical = null) : IRestaurantSalesReportService
{
    public async Task<RestaurantSalesReportDTO> GetSales(Guid restaurantId, ReportPeriodQueryDTO query, CancellationToken ct, SalesReportFilterDTO? filters = null)
    {
        var period = await periods.GetPeriod(restaurantId, query, ct);
        filters = ReportFilterRules.Normalize(filters, cash.Value.MethodCode);
        var source = await repository.GetSourceAsync(restaurantId, period.FromUtc.UtcDateTime, period.ToUtc.UtcDateTime, ct, filters);
        var warnings = new Dictionary<string, ReportWarningDTO>();
        var recovered = await ReportSnapshotRecovery.LoadAsync(restaurantId,
            source.Payments.SelectMany(payment => payment.Bill.BillLines)
                .Concat(source.DineInRefunds.SelectMany(refund => refund.Payment.Bill.BillLines)), historical, ct);
        Guid[]? OrderIds(Bill bill, IReadOnlySet<Guid>? selected = null)
        {
            return ReadOrderIds(bill, recovered, selected);
        }

        var refundsComplete = source.MissingRefundTimes == 0
            && (filters.Channel == "Takeaway" || (source.RefundLedgerAvailable && source.UnverifiedDineInRefunds == 0));
        if (filters.Channel != "Takeaway" && !source.RefundLedgerAvailable)
        {
            Warn(warnings, "DineInRefundsUnavailable", "Báo cáo hoàn tiền tại bàn chưa có đủ nguồn xác minh.");
        }
        var entries = new List<Entry>();
        var ids = source.Payments.SelectMany(value => OrderIds(value.Bill) ?? [])
            .Concat(source.DineInRefunds.SelectMany(value => OrderIds(value.Payment.Bill) ?? []))
            .Distinct().ToArray();
        var channels = ids.Length == 0 ? new Dictionary<Guid, string>()
            : await orderChannels.GetChannelsAsync(restaurantId, ids, ct);
        var collectionsComplete = source.MissingPaymentTimes == 0;
        if (!collectionsComplete)
        {
            Warn(warnings, "MissingPaymentTime", "Có khoản thanh toán thiếu thời điểm xác nhận, chưa thể phân bổ vào kỳ.");
        }

        if (source.MissingRefundTimes > 0 || (filters.Channel != "Takeaway" && source.UnverifiedDineInRefunds > 0))
        {
            Warn(warnings, "UnverifiedRefundRecords", "Có bản ghi hoàn tiền thiếu nguồn xác minh hoặc thời điểm hợp lệ; chưa tính vào số đã xác minh.");
        }

        var duplicatedTransactions = source.Payments.Where(value => !string.IsNullOrWhiteSpace(value.ProviderTransactionId))
            .Select(value => value.ProviderTransactionId)
            .Concat(source.OnlineSales.Where(value => !string.IsNullOrWhiteSpace(value.TransactionReference))
                .Select(value => value.TransactionReference!))
            .GroupBy(value => value, StringComparer.Ordinal).Where(group => group.Count() > 1)
            .Select(group => group.Key).ToHashSet(StringComparer.Ordinal);
        foreach (var payment in source.Payments)
        {
            if (!ReportPaymentValidation.DineIn(payment, cash.Value.MethodCode)
                || duplicatedTransactions.Contains(payment.ProviderTransactionId ?? string.Empty))
            {
                collectionsComplete = false;
                Warn(warnings, "UnverifiedCollection", "Có giao dịch trong kỳ chưa đủ chứng cứ hoặc trùng tham chiếu; không cộng vào số đã xác minh.");
                continue;
            }

            var allocation = payment.CollectionAllocation;
            var revenueComplete = BillReportValidation.RevenueMatches(payment.Bill);
            var selectedLines = allocation?.Collection.SponsoredItems
                .Where(item => payment.Bill.BillLines.Any(line => line.BillLineId == item.BillLineId))
                .Select(item => item.BillLineId).ToHashSet();
            var orders = OrderIds(payment.Bill, selectedLines is { Count: > 0 } ? selectedLines : null);
            var settlingPaymentId = allocation is not null && payment.Bill.Status == "Paid"
                ? payment.Bill.Payments
                    .Where(value => value.Status == "Paid" && value.PaidAt == payment.Bill.PaidAt)
                    .OrderBy(value => value.PaymentId)
                    .Select(value => (Guid?)value.PaymentId)
                    .LastOrDefault()
                : null;
            var paidOrderIds = allocation is null
                ? orders
                : settlingPaymentId == payment.PaymentId
                    ? OrderIds(payment.Bill)
                    : [];
            if (!revenueComplete)
            {
                Warn(warnings, "InconsistentBillRevenue", "Snapshot tiền món, giảm giá hoặc phân bổ dòng không nhất quán; chưa tính doanh thu đầy đủ.");
            }

            if (orders is null || paidOrderIds is null)
            {
                Warn(warnings, "MissingOrderSnapshot", "Snapshot hóa đơn thiếu mã đơn hợp lệ; không dùng mã hóa đơn thay mã đơn.");
            }

            var subTotal = allocation?.SubTotal ?? payment.Bill.SubTotal;
            var discount = allocation?.DiscountAmount ?? payment.Bill.DiscountAmount;
            var vat = allocation?.VatAmount ?? payment.Bill.VatAmount;
            var service = allocation?.ServiceAmount ?? payment.Bill.ServiceAmount;

            entries.Add(new Entry(
                At: Utc(payment.PaidAt!.Value),
                Collected: payment.Amount,
                Revenue: revenueComplete ? subTotal - discount : 0,
                Discount: revenueComplete ? discount : 0,
                Vat: revenueComplete ? vat : 0,
                Service: revenueComplete ? service : 0,
                Rounding: revenueComplete ? payment.Amount - (subTotal - discount + vat + service) : 0,
                RevenueComplete: revenueComplete,
                OrderIds: paidOrderIds,
                Channel: ReportFilterRules.Channel(orders, channels),
                Method: payment.MethodCode,
                ShiftId: payment.CashShiftId));
        }

        foreach (var payment in source.OnlineSales.Where(_ => filters.Channel is "all" or "Takeaway"))
        {
            if (!ReportPaymentValidation.OnlineSale(payment)
                || duplicatedTransactions.Contains(payment.TransactionReference ?? string.Empty))
            {
                collectionsComplete = false;
                Warn(warnings, "UnverifiedCollection", "Có giao dịch trong kỳ chưa đủ chứng cứ hoặc trùng tham chiếu; không cộng vào số đã xác minh.");
                continue;
            }

            var financial = OnlineReportSnapshotDTO.Read(payment.ReportSnapshot, payment.OrderId, restaurantId, payment.Amount);
            entries.Add(new Entry(
                At: Utc(payment.PaidAt!.Value),
                Collected: payment.Amount,
                Revenue: financial is not null ? financial.SubTotal - financial.DiscountAmount : 0,
                Discount: financial?.DiscountAmount ?? 0,
                Vat: financial?.VatAmount ?? 0,
                Service: financial?.ServiceAmount ?? 0,
                Rounding: financial is not null ? payment.Amount - (financial.SubTotal - financial.DiscountAmount + financial.VatAmount + financial.ServiceAmount) : 0,
                RevenueComplete: financial is not null,
                OrderIds: [payment.OrderId],
                Channel: "Takeaway",
                Method: PayOsStates.Method,
                IsOnline: true));
            if (financial is null)
            {
                Warn(warnings, "TakeawayRevenueBreakdownUnavailable", "Một số đơn mang về cũ chưa đủ chi tiết doanh thu. Số tiền đã thu vẫn được ghi nhận.");
            }
        }

        foreach (var payment in source.OnlineRefunds.Where(_ => filters.Channel is "all" or "Takeaway"))
        {
            if (!ReportPaymentValidation.OnlineRefund(payment))
            {
                refundsComplete = false;
                Warn(warnings, "UnverifiedRefundRecords", "Có bản ghi hoàn tiền thiếu nguồn xác minh hoặc thời điểm hợp lệ; chưa tính vào số đã xác minh.");
                continue;
            }

            var financial = OnlineReportSnapshotDTO.Read(payment.ReportSnapshot, payment.OrderId, restaurantId, payment.Amount);
            entries.Add(new Entry(
                At: Utc(payment.RefundedAt!.Value),
                Refunded: payment.Amount,
                RefundRevenue: financial is not null ? financial.SubTotal - financial.DiscountAmount : 0,
                RefundRevenueComplete: financial is not null,
                RevenueComplete: false,
                OrderIds: [],
                Channel: "Takeaway",
                Method: PayOsStates.Method,
                IsOnline: true));
            if (financial is null)
            {
                Warn(warnings, "RefundRevenueBreakdownUnavailable", "Một số giao dịch hoàn tiền cũ chưa có đủ chi tiết doanh thu.");
            }
        }

        if (filters.Channel != "Takeaway")
        {
            var duplicatedRefunds = source.DineInRefunds
                .GroupBy(value => (value.PaymentId, value.IdempotencyKey))
                .Where(group => group.Count() > 1).Select(group => group.Key).ToHashSet();
            foreach (var refund in source.DineInRefunds)
            {
                if (filters.Shift == "unassigned"
                    || (filters.MethodCode != "all" && refund.Payment.MethodCode != filters.MethodCode))
                {
                    continue;
                }

                var movement = ReportRefundValidation.VerifiedCash(refund, restaurantId, cash.Value.MethodCode);
                if (movement is null || duplicatedRefunds.Contains((refund.PaymentId, refund.IdempotencyKey)))
                {
                    refundsComplete = false;
                    Warn(warnings, "UnverifiedRefundRecords", "Có hoàn tiền chưa đủ chứng cứ đối soát.");
                    continue;
                }

                if ((filters.MethodCode != "all" && filters.MethodCode != cash.Value.MethodCode)
                    || filters.Shift == "unassigned"
                    || (Guid.TryParse(filters.Shift, out var refundShift) && movement.CashShiftId != refundShift))
                {
                    continue;
                }

                var revenue = ReportRefundValidation.DishRevenue(refund);
                if (revenue is null)
                {
                    Warn(warnings, "RefundRevenueBreakdownUnavailable", "Hoàn tiền đã xác nhận nhưng chưa đủ chi tiết phân bổ doanh thu.");
                }

                entries.Add(new Entry(
                    At: Utc(refund.CompletedAt!.Value),
                    Refunded: refund.Amount,
                    RefundRevenue: revenue ?? 0,
                    RefundRevenueComplete: revenue.HasValue,
                    OrderIds: [],
                    Channel: ReportFilterRules.Channel(OrderIds(refund.Payment.Bill), channels),
                    Method: cash.Value.MethodCode,
                    ShiftId: movement.CashShiftId));
            }
        }

        if (entries.Any(value => value.Channel == "Unclassified"))
        {
            Warn(warnings, "OrderChannelUnavailable", "Thiếu nguồn kênh của một số hóa đơn; khoản thu giữ ở Unclassified, không suy đoán DineIn/Takeaway.");
        }

        if (filters.Channel != "all")
        {
            if (entries.Any(value => value.Channel == "Unclassified") && filters.Channel != "Unclassified")
            {
                collectionsComplete = false;
                refundsComplete = false;
            }

            Warn(warnings, "ExclusiveChannelFilter", "Bộ lọc chỉ lấy đúng nhóm kênh được chọn; Mixed và Unclassified không thuộc DineIn/Takeaway thuần. Xem all để đối chiếu toàn bộ khoản thu.");
            entries = entries.Where(value => value.Channel == filters.Channel).ToList();
        }

        var zone = TimeZoneInfo.FindSystemTimeZoneById(period.TimeZone);
        var groups = entries.GroupBy(value => Key(value.At, zone, period.GroupBy))
            .OrderBy(group => group.Min(value => value.At))
            .Select(group => new SalesReportGroupDTO(group.Key, Totals(group.ToArray(), collectionsComplete, refundsComplete)))
            .ToArray();
        return new RestaurantSalesReportDTO(period, "VND", Totals(entries, collectionsComplete, refundsComplete), groups,
            warnings.Values.OrderBy(value => value.Code, StringComparer.Ordinal).ToArray(),
            ChannelBreakdown(entries, collectionsComplete, refundsComplete),
            Breakdown(entries, value => value.Method, collectionsComplete, refundsComplete),
            Breakdown(entries, value => value.ShiftId?.ToString() ?? "unassigned", collectionsComplete, refundsComplete),
            filters);
    }

    private static SalesReportGroupDTO[] ChannelBreakdown(IReadOnlyCollection<Entry> entries, bool collectionsComplete, bool refundsComplete)
    {
        var hasUnclassified = entries.Any(value => value.Channel == "Unclassified");
        return entries.GroupBy(value => value.Channel).OrderBy(group => group.Key, StringComparer.Ordinal)
            .Select(group => new SalesReportGroupDTO(group.Key,
                Totals(group.ToArray(), collectionsComplete && (!hasUnclassified || group.Key == "Unclassified"), refundsComplete)))
            .ToArray();
    }

    private static SalesReportGroupDTO[] Breakdown(IEnumerable<Entry> entries, Func<Entry, string> key, bool complete, bool refundsComplete)
    {
        return entries.GroupBy(key).OrderBy(group => group.Key, StringComparer.Ordinal)
            .Select(group => new SalesReportGroupDTO(group.Key, Totals(group.ToArray(), complete, refundsComplete))).ToArray();
    }

    private static SalesReportTotalsDTO Totals(IReadOnlyCollection<Entry> entries, bool collectionsComplete, bool refundsComplete)
    {
        var collections = entries.Sum(value => value.Collected);
        var refunds = entries.Sum(value => value.Refunded);
        var revenue = entries.Sum(value => value.Revenue);
        var revenueComplete = collectionsComplete && entries.Where(value => value.Collected > 0).All(value => value.RevenueComplete);
        var ordersComplete = collectionsComplete && entries.All(value => value.OrderIds is not null);
        var orderCount = entries.SelectMany(value => (value.OrderIds ?? []).Select(id => (value.IsOnline, id))).Distinct().Count();
        return new SalesReportTotalsDTO(
            new ReportAmountDTO(collections, collectionsComplete ? collections : null),
            new ReportAmountDTO(refunds, refundsComplete ? refunds : null),
            new ReportAmountDTO(collections - refunds, collectionsComplete && refundsComplete ? collections - refunds : null),
            new ReportAmountDTO(revenue, revenueComplete ? revenue : null),
            new ReportAmountDTO(revenue - entries.Sum(value => value.RefundRevenue),
                revenueComplete && refundsComplete && entries.All(value => value.RefundRevenueComplete)
                    ? revenue - entries.Sum(value => value.RefundRevenue) : null),
            new ReportAmountDTO(entries.Sum(value => value.Discount), revenueComplete ? entries.Sum(value => value.Discount) : null),
            new ReportAmountDTO(entries.Sum(value => value.Vat), revenueComplete ? entries.Sum(value => value.Vat) : null),
            new ReportAmountDTO(entries.Sum(value => value.Service), revenueComplete ? entries.Sum(value => value.Service) : null),
            new ReportCountDTO(orderCount, ordersComplete ? orderCount : null),
            new ReportAmountDTO(entries.Sum(value => value.Rounding), revenueComplete ? entries.Sum(value => value.Rounding) : null));
    }

    private static Guid[]? ReadOrderIds(Bill bill, IReadOnlyDictionary<Guid, BillItemSnapshot> recovered, IReadOnlySet<Guid>? selected = null)
    {
        try
        {
            var lines = bill.BillLines.Where(value => value.Quantity > 0 && (selected is null || selected.Contains(value.BillLineId))).ToArray();
            var ids = lines.Select(value => (recovered.GetValueOrDefault(value.BillLineId) ?? ReportSnapshotReader.Read(value.ItemSnapshot))?.OrderId ?? Guid.Empty).ToArray();
            return lines.Length > 0 && ids.All(value => value != Guid.Empty) ? ids : null;
        }
        catch (Exception error) when (error is JsonException or ArgumentException)
        {
            return null;
        }
    }

    private static DateTimeOffset Utc(DateTime value)
    {
        return new DateTimeOffset(DateTime.SpecifyKind(value, DateTimeKind.Utc));
    }

    private static string Key(DateTimeOffset instant, TimeZoneInfo zone, string grouping)
    {
        var local = TimeZoneInfo.ConvertTime(instant, zone);
        if (grouping == "hour")
        {
            return new DateTimeOffset(local.Year, local.Month, local.Day, local.Hour, 0, 0, local.Offset)
                .ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture);
        }

        var date = local.Date;
        if (grouping == "week")
        {
            date = date.AddDays(-(((int)date.DayOfWeek + 6) % 7));
        }
        else if (grouping == "month")
        {
            date = new DateTime(date.Year, date.Month, 1);
        }

        return date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    }

    private static void Warn(IDictionary<string, ReportWarningDTO> warnings, string code, string message)
    {
        warnings.TryAdd(code, new ReportWarningDTO(code, message));
    }

    private sealed record Entry(DateTimeOffset At, decimal Collected = 0, decimal Refunded = 0,
        decimal Revenue = 0, decimal Discount = 0, decimal Vat = 0, decimal Service = 0, decimal Rounding = 0,
        decimal RefundRevenue = 0, bool RefundRevenueComplete = true,
        bool RevenueComplete = true, Guid[]? OrderIds = null,
        string Channel = "", string Method = "", Guid? ShiftId = null, bool IsOnline = false);
}
