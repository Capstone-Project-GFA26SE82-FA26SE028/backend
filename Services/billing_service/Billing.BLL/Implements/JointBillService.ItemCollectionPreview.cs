using System.Text.Json;
using Billing.Common.DTOs;
using Billing.Common.Exceptions;
using Billing.DAL.Models;

namespace Billing.BLL.Implements;

public sealed partial class JointBillService
{
    public Task<JointBillResult> CreateItemCollection(Guid restaurantId, Guid id, JointBillRequest request, CancellationToken ct)
    {
        if (id == Guid.Empty || request.PrimarySessionId == Guid.Empty || request.CollectionPreviewItems is not { Count: > 0 }
            || string.IsNullOrWhiteSpace(request.PreviewToken))
        {
            throw new BillingException(400, "Cần chọn món, xem trước số tiền và gửi mã yêu cầu hợp lệ.", "InvalidItemCollection");
        }

        var storage = collections ?? throw new BillingException(503, "Chưa cấu hình lưu phiếu tách.");
        var requestHash = Hash(new
        {
            restaurantId,
            request.PrimarySessionId,
            request.CashShiftId,
            request.PreviewToken,
            Items = request.CollectionPreviewItems.OrderBy(item => item.OrderItemRef)
        });
        return work.ExecuteInTransactionAsync(async () =>
        {
            if (!await bills.LockSessionAsync(request.PrimarySessionId, ct)
                || !await payments.LockIdempotencyKeyAsync("SessionItemCollection:" + id.ToString("N"), ct))
            {
                throw new BillingException(409, "Phiên bàn đang được xử lý.", "SessionBusy");
            }

            var actor = await RequireCashier(restaurantId, request.CashShiftId, ct);
            var existing = await storage.GetSessionDraftAsync(id, ct);
            if (existing is not null)
            {
                if (existing.RestaurantId != restaurantId || existing.CashierId != actor || existing.RequestHash != requestHash)
                {
                    throw new BillingException(409, "Mã yêu cầu đã được sử dụng.", "IdempotencyConflict");
                }

                return DraftResult(existing);
            }

            if (await storage.GetActiveSessionDraftAsync(restaurantId, request.PrimarySessionId, ct) is not null)
            {
                throw new BillingException(409, "Bàn đang có phiếu tách chờ xử lý.", "ItemCollectionReserved");
            }

            if (await checkouts.GetActiveAsync(request.PrimarySessionId, ct) is not null)
            {
                throw new BillingException(409, "Phiên bàn đã có yêu cầu thanh toán.", "SessionReserved");
            }

            Bill? priced = null;
            var plan = await Build(restaurantId, request, null, ct, bill => priced = bill);
            var quote = plan.Preview.ItemCollection!;
            if (quote.PreviewToken != request.PreviewToken)
            {
                return new JointBillResult { HttpStatus = 409, Status = "PreviewChanged", Code = "PreviewChanged", Preview = plan.Preview };
            }

            if (quote.ToCollect.TotalAmount <= 0)
            {
                throw new BillingException(409, "Phần tách phải có số tiền lớn hơn không.", "InvalidItemCollectionAmount");
            }

            var draft = new SessionItemCollectionDraft
            {
                Id = id,
                RestaurantId = restaurantId,
                TableSessionId = request.PrimarySessionId,
                CashShiftId = request.CashShiftId,
                CashierId = actor,
                RequestHash = requestHash,
                Snapshot = JsonSerializer.Serialize(new SessionItemCollectionDraftDTO(
                    id, "Draft", quote.ToCollect, request.CollectionPreviewItems)),
                CreatedAt = clock.GetUtcNow().UtcDateTime
            };
            if (quote.RemainingAfter.SubTotal <= 0)
            {
                throw new BillingException(409, "Vui lòng lập hóa đơn tại quầy để thanh toán toàn bộ bàn.", "SplitRequiresRemainder");
            }
            if (plan.VoucherId.HasValue)
            {
                throw new BillingException(409, "Gỡ voucher trước khi tách và áp lại trên phần còn lại.", "SplitVoucherConflict");
            }

            var split = CreateSplitBill(priced!, draft, quote.ToCollect, request.CollectionPreviewItems);
            await bills.AddAsync(split.Bill);
            await storage.AddAsync(split.Collection, ct);
            storage.AddSessionDraft(draft);
            return DraftResult(draft);
        }, ct);
    }

    public Task<JointBillResult> CancelItemCollection(Guid restaurantId, Guid id, JointBillRequest request, CancellationToken ct)
    {
        var storage = collections ?? throw new BillingException(503, "Chưa cấu hình lưu phiếu tách.");
        return work.ExecuteInTransactionAsync(async () =>
        {
            if (!await payments.LockIdempotencyKeyAsync("Collection:" + id.ToString("N"), ct)
                || !await bills.LockSessionAsync(request.PrimarySessionId, ct))
            {
                throw new BillingException(409, "Phiên bàn đang được xử lý.", "SessionBusy");
            }

            await RequireCashier(restaurantId, request.CashShiftId, ct);
            var draft = await storage.GetSessionDraftAsync(id, ct);
            if (draft is null || draft.RestaurantId != restaurantId || draft.TableSessionId != request.PrimarySessionId)
            {
                throw new BillingException(404, "Không tìm thấy phiếu tách.");
            }

            var collection = await storage.GetByIdAsync(id, ct);
            if (collection is not null && !draft.CancelledAt.HasValue)
            {
                if (collection.Status != "Draft" || collection.Attempts.Any(a =>
                    a.Status is not ("Cancelled" or "Expired" or "Failed") ||
                    a.VerificationSource != Billing.Common.Constants.PayOsStates.ZeroVerified))
                {
                    throw new BillingException(409, "Phiếu đã thu hoặc cần đối soát VietQR.", "PendingReconciliation");
                }
                var bill = await bills.GetForRefreshAsync(id, ct);
                if (bill?.Status != "Unpaid" || bill.Payments.Count != 0)
                {
                    throw new BillingException(409, "Không thể hủy hóa đơn này.");
                }
                bill.Status = "Cancelled";
                collection.Status = "Cancelled";
            }
            draft.CancelledAt ??= clock.GetUtcNow().UtcDateTime;
            return DraftResult(draft);
        }, ct);
    }

    private static (Bill Bill, PaymentCollection Collection) CreateSplitBill(Bill priced,
        SessionItemCollectionDraft draft, CollectionAmount amount, IReadOnlyList<SessionCollectionPreviewItem> items)
    {
        var id = draft.Id;
        var bill = new Bill
        {
            BillId = id, RestaurantId = draft.RestaurantId, CustomerRef = priced.CustomerRef,
            BillNumber = "SPL-" + id.ToString("N"), CreatedAt = draft.CreatedAt,
            Currency = priced.Currency, Status = "Unpaid", SubTotal = amount.SubTotal,
            DiscountAmount = amount.DiscountAmount, VatAmount = amount.VatAmount,
            ServiceAmount = amount.ServiceAmount, TotalAmount = amount.TotalAmount,
            VatRateSnapshot = priced.VatRateSnapshot, ServiceRateSnapshot = priced.ServiceRateSnapshot
        };
        var collection = new PaymentCollection
        {
            PaymentCollectionId = id, RestaurantId = draft.RestaurantId, CashShiftId = draft.CashShiftId,
            CreatedByRef = draft.CashierId, CreatedAt = draft.CreatedAt, Code = "SPL-" + id.ToString("N")[..12],
            IdempotencyKey = id.ToString("N"), RequestHash = draft.RequestHash
        };
        foreach (var item in items)
        {
            var sourceLine = priced.BillLines.Single(line => line.OrderItemRef == item.OrderItemRef);
            var part = CollectionAllocation.Portion(priced, sourceLine, 0, item.Quantity);
            var line = new BillLine
            {
                BillLineId = Guid.NewGuid(), BillId = id, OrderItemRef = item.OrderItemRef,
                TableSessionRef = draft.TableSessionId, OriginalTableRef = sourceLine.OriginalTableRef,
                ItemSnapshot = sourceLine.ItemSnapshot, UnitPriceSnapshot = sourceLine.UnitPriceSnapshot,
                Quantity = item.Quantity, DiscountAllocated = part.DiscountAmount,
                VatAllocated = part.VatAmount, ServiceAllocated = part.ServiceAmount,
                CogsSnapshot = sourceLine.CogsSnapshot is decimal cost
                    ? decimal.Round(cost * item.Quantity / sourceLine.Quantity, 2, MidpointRounding.AwayFromZero) : null
            };
            bill.BillLines.Add(line);
            collection.SponsoredItems.Add(new SponsoredItem
            {
                SponsoredItemId = Guid.NewGuid(), RestaurantId = draft.RestaurantId, PaymentCollectionId = id,
                BillLineId = line.BillLineId, Quantity = item.Quantity, SubTotal = part.SubTotal,
                DiscountAmount = part.DiscountAmount, VatAmount = part.VatAmount,
                ServiceAmount = part.ServiceAmount, TotalAmount = part.TotalAmount
            });
        }
        collection.Bills.Add(new PaymentCollectionBill
        {
            PaymentCollectionBillId = Guid.NewGuid(), RestaurantId = draft.RestaurantId, PaymentCollectionId = id,
            BillId = id, BillNumber = bill.BillNumber, BillHash = PaymentCollectionService.BillHash(bill),
            SubTotal = amount.SubTotal, DiscountAmount = amount.DiscountAmount, VatAmount = amount.VatAmount,
            ServiceAmount = amount.ServiceAmount, TotalAmount = amount.TotalAmount, RemainingBefore = amount.TotalAmount
        });
        return (bill, collection);
    }

    private static SessionItemCollectionDraftDTO MapDraft(SessionItemCollectionDraft draft)
    {
        var result = JsonSerializer.Deserialize<SessionItemCollectionDraftDTO>(draft.Snapshot)!;
        return draft.PaidAt.HasValue ? result with { Status = "Paid" } : draft.CancelledAt.HasValue ? result with { Status = "Cancelled" } : result;
    }

    private static JointBillResult DraftResult(SessionItemCollectionDraft draft)
    {
        var result = MapDraft(draft);
        return new JointBillResult { Status = result.Status, ItemCollectionDraft = result };
    }

    private static SessionCollectionPreview PreviewItemCollection(Bill draft, JointBillPlan plan)
    {
        var selection = plan.Request.CollectionPreviewItems!;
        if (plan.Sources.Count != 1 || selection.Count > 100
            || selection.Any(item => item.OrderItemRef == Guid.Empty || item.Quantity is < 1 or > 1000)
            || selection.Select(item => item.OrderItemRef).Distinct().Count() != selection.Count)
        {
            throw new BillingException(400, "Danh sách món tách không hợp lệ.", "InvalidItemCollection");
        }

        var candidates = draft.BillLines.Where(line => !line.ComboGroupRef.HasValue && line.Quantity > 0)
            .ToDictionary(line => line.OrderItemRef);
        var source = plan.Sources[0].Items.ToDictionary(item => item.OrderItemId);
        decimal Available(BillLine line)
        {
            return Math.Max(0, line.Quantity - source[line.OrderItemRef].PendingCancellationQuantity);
        }

        var amounts = new List<CollectionAmount>();
        foreach (var item in selection)
        {
            if (!candidates.TryGetValue(item.OrderItemRef, out var line) || item.Quantity > Available(line))
            {
                throw new BillingException(409, "Số lượng món có thể tách đã thay đổi.", "ItemCollectionQuantityChanged");
            }

            amounts.Add(CollectionAllocation.Portion(draft, line, 0, item.Quantity));
        }

        var amount = CollectionAllocation.Sum(amounts);
        return new SessionCollectionPreview(amount, new CollectionAmount(
            draft.SubTotal - amount.SubTotal,
            draft.DiscountAmount - amount.DiscountAmount,
            draft.VatAmount - amount.VatAmount,
            draft.ServiceAmount - amount.ServiceAmount,
            draft.TotalAmount - amount.TotalAmount),
            candidates.Values.Select(line => new SessionCollectionPreviewLine(
                line.OrderItemRef, line.Quantity, 0, 0, line.Quantity, Available(line))).ToArray());
    }
}
