using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Billing.BLL.Interfaces;
using Billing.Common.Constants;
using Billing.Common.DTOs;
using Billing.Common.Exceptions;
using Billing.DAL.Interfaces;
using Billing.DAL.Models;
using Shared.Persistence.Interfaces;
using Billing.Common.Settings;
using Microsoft.Extensions.Options;

namespace Billing.BLL.Implements;

public sealed class PaymentCollectionService(IPaymentCollectionRepository repository, IBillRepository bills,
    IPaymentRepository payments, ICashShiftRepository shifts, IUnitOfWork work,
    IBillingAccess access, IBillService billService, TimeProvider clock, IOptions<CashPaymentSettings>? cash = null) : IPaymentCollectionService
{
    public Task<PaymentCollectionPreview> Preview(Guid restaurantId, PaymentCollectionRequest request, CancellationToken ct)
    {
        return work.ExecuteInTransactionAsync(async () =>
        {
            var draft = await Build(restaurantId, request, ct);
            return MapPreview(draft);
        }, ct);
    }

    public async Task<PaymentCollectionResult> Create(Guid restaurantId, string key, PaymentCollectionRequest request, CancellationToken ct)
    {
        if (!Guid.TryParse(key, out var parsedKey) || parsedKey == Guid.Empty)
        {
            throw new BillingException(400, "Idempotency-Key phải là UUID hợp lệ.");
        }

        Validate(request);
        var normalizedKey = parsedKey.ToString("N");
        var hash = RequestHash(request);
        return await work.ExecuteInTransactionAsync(async () =>
        {
            var actor = await RequireCashier(restaurantId, request.CashShiftId, ct, lockShift: false);
            if (!await payments.LockIdempotencyKeyAsync("Collection:" + normalizedKey, ct))
            {
                throw new BillingException(409, "Phiếu thanh toán đang được xử lý. Vui lòng thử lại cùng khóa.");
            }

            var existing = await repository.GetByKeyAsync(restaurantId, normalizedKey, ct);
            if (existing is not null)
            {
                if (existing.RestaurantId != restaurantId || existing.RequestHash != hash || existing.CreatedByRef != actor)
                {
                    throw new BillingException(409, "Idempotency-Key đã dùng với nội dung hoặc người thao tác khác.");
                }

                await RequireCashier(restaurantId, existing.CashShiftId, ct);
                return Map(existing);
            }

            var value = await Build(restaurantId, request, ct);
            value.CreatedByRef = actor;
            value.IdempotencyKey = normalizedKey;
            value.RequestHash = hash;
            await repository.AddAsync(value, ct);
            return Map(value);
        }, ct);
    }

    public Task<PaymentCollectionResult> GetById(Guid restaurantId, Guid id, CancellationToken ct)
    {
        return work.ExecuteInTransactionAsync(async () =>
        {
            var value = await Find(restaurantId, id, ct);
            await RequireCurrentCashier(value, ct);
            return Map(value);
        }, ct);
    }

    public Task<BillPaymentCollectionsDTO> GetByBill(Guid restaurantId, Guid billId, CancellationToken ct)
    {
        if (restaurantId == Guid.Empty || billId == Guid.Empty)
        {
            throw new BillingException(400, "Mã nhà hàng hoặc hóa đơn không hợp lệ.");
        }

        return work.ExecuteInTransactionAsync(async () =>
        {
            var actor = await access.GetCurrentScopeAsync(restaurantId, ct);
            if (actor.IsAdministrator || actor.RoleId != "cashier" || !actor.RestaurantIds.Contains(restaurantId))
            {
                throw new BillingException(403, "Chỉ thu ngân được phân công tại nhà hàng được xem phiếu thanh toán.");
            }

            var bill = await bills.GetDetailsAsync(billId, ct)
                ?? throw new BillingException(404, "Không tìm thấy hóa đơn.");
            if (bill.RestaurantId != restaurantId)
            {
                throw new BillingException(403, "Hóa đơn không thuộc nhà hàng đang thao tác.");
            }

            var list = await repository.GetByBillIdAsync(restaurantId, billId, ct);
            var lineIds = bill.BillLines.Select(line => line.BillLineId).ToArray();
            var sponsored = lineIds.Length == 0
                ? []
                : await repository.GetSponsoredItemsAsync(lineIds, ct);
            var allocations = sponsored
                .GroupBy(item => item.BillLineId)
                .Select(group => new SponsoredLineAllocationDTO(group.Key, group.Sum(item => item.Quantity)))
                .ToArray();
            return new BillPaymentCollectionsDTO(list.Select(Map).ToArray(), allocations);
        }, ct);
    }

    public Task<PaymentCollectionResult> Cancel(Guid restaurantId, Guid id, CancellationToken ct)
    {
        return work.ExecuteInTransactionAsync(async () =>
        {
            if (!await payments.LockIdempotencyKeyAsync("Collection:" + id.ToString("N"), ct))
            {
                throw new BillingException(409, "Phiếu thanh toán đang được xử lý.");
            }

            var value = await Find(restaurantId, id, ct);
            await RequireCurrentCashier(value, ct);
            if (value.Status == "Cancelled")
            {
                return Map(value);
            }

            if (value.Status != "Draft" || value.Attempts.Any(attempt => attempt.Status is not ("Cancelled" or "Expired" or "Failed")
                || attempt.VerificationSource != PayOsStates.ZeroVerified))
            {
                throw new BillingException(409, "Phiếu đã thu hoặc có giao dịch đang xử lý; cần đối soát trước khi bỏ gộp/trả hộ.",
                    "PendingReconciliation");
            }

            if (value.Code.StartsWith("SPL-", StringComparison.Ordinal))
            {
                throw new BillingException(409, "Hãy hủy phiếu tách tại phiên bàn.");
            }
            value.Status = "Cancelled";
            return Map(value);
        }, ct);
    }

    private async Task<PaymentCollection> Build(Guid restaurantId, PaymentCollectionRequest request, CancellationToken ct)
    {
        Validate(request);
        var actor = await RequireCashier(restaurantId, request.CashShiftId, ct, lockShift: false);
        var ids = request.BillIds.Concat(request.Items.Select(item => item.BillId))
            .Concat(request.PayerBillId.HasValue ? [request.PayerBillId.Value] : Array.Empty<Guid>())
            .Distinct().OrderBy(id => id).ToArray();
        var sessionsToLock = new HashSet<Guid>();
        foreach (var id in ids)
        {
            var initial = await bills.GetDetailsAsync(id, ct)
                ?? throw new BillingException(404, "Không tìm thấy hóa đơn đã chọn.");
            if (initial.RestaurantId != restaurantId)
            {
                throw new BillingException(403, "Hóa đơn không thuộc nhà hàng đang thao tác.");
            }

            if (initial.PrimarySessionRef.HasValue)
            {
                throw new BillingException(409, "Hóa đơn chung sử dụng luồng thu tiền của chính hóa đơn.", "JointBillReserved");
            }

            var sessions = initial.BillLines.Select(line => line.TableSessionRef).Distinct().ToArray();
            if (sessions.Length != 1 || sessions[0] == Guid.Empty)
            {
                throw new BillingException(409, "Hóa đơn phải thuộc đúng một phiên bàn.");
            }

            sessionsToLock.Add(sessions[0]);
        }

        foreach (var sessionId in sessionsToLock.Order())
        {
            if (!await bills.LockSessionAsync(sessionId, ct))
            {
                throw new BillingException(409, "Phiên bàn đang được xử lý.");
            }
        }

        await RequireCashier(restaurantId, request.CashShiftId, ct);
        var found = new Dictionary<Guid, Bill>();
        foreach (var id in ids)
        {
            var bill = await bills.GetDetailsAsync(id, ct)
                ?? throw new BillingException(404, "Không tìm thấy hóa đơn đã chọn.");
            if (bill.RestaurantId != restaurantId)
            {
                throw new BillingException(403, "Hóa đơn không thuộc nhà hàng đang thao tác.");
            }

            var sessions = bill.BillLines.Select(line => line.TableSessionRef).Distinct().ToArray();
            if (sessions.Length != 1 || !await bills.LockSessionAsync(sessions[0], ct))
            {
                throw new BillingException(409, "Hóa đơn thiếu phiên bàn hoặc đang được xử lý.");
            }

            var locked = await bills.GetForRefreshAsync(id, ct)
                ?? throw new BillingException(404, "Không tìm thấy hóa đơn.");
            if (locked.Status != "Unpaid" || locked.PaidAt.HasValue || locked.Currency != "VND"
                || locked.TotalAmount <= 0 || decimal.Truncate(locked.TotalAmount) != locked.TotalAmount
                || locked.DiscountAmount < 0 || locked.DiscountAmount > locked.SubTotal
                || locked.TotalAmount != decimal.Round(locked.SubTotal - locked.DiscountAmount + locked.VatAmount
                    + locked.ServiceAmount, 0, MidpointRounding.AwayFromZero))
            {
                throw new BillingException(409, "Chỉ thao tác với phần chưa thanh toán của hóa đơn VND hợp lệ.");
            }

            if (locked.Payments.Any(payment => PayOsPaymentRules.IsBlocking(payment)
                && !CollectionPaymentVerification.IsVerified(payment, cash?.Value.MethodCode ?? "Cash")))
            {
                throw new BillingException(409, "Hóa đơn có VietQR hoặc giao dịch đang xử lý. Vui lòng đối soát trước.",
                    "PendingReconciliation");
            }

            var current = await billService.GetById(id, ct);
            if (current.SourceStatus != "Current")
            {
                throw new BillingException(409, "Nguồn hóa đơn đã thay đổi hoặc chưa xác minh được. Vui lòng làm mới hóa đơn.");
            }

            found.Add(id, locked);
        }

        var allocated = await repository.GetAllocationsAsync(ids, ct);
        if (allocated.Any(value => value.Collection.Status != "Paid"))
        {
            throw new BillingException(409, "Có hóa đơn đã thuộc phiếu gộp/trả hộ chưa hoàn tất.", "CollectionReserved");
        }

        var previousItems = await repository.GetSponsoredItemsAsync(found.Values.SelectMany(bill => bill.BillLines)
            .Select(line => line.BillLineId).ToArray(), ct);
        var value = new PaymentCollection
        {
            PaymentCollectionId = Guid.NewGuid(),
            RestaurantId = restaurantId,
            CashShiftId = request.CashShiftId,
            CreatedByRef = actor,
            PayerBillId = request.PayerBillId,
            CreatedAt = clock.GetUtcNow().UtcDateTime
        };
        value.Code = "PC-" + value.PaymentCollectionId.ToString("N")[..12].ToUpperInvariant();

        foreach (var bill in found.Values)
        {
            var paid = allocated.Where(allocation => allocation.BillId == bill.BillId).Sum(allocation => allocation.TotalAmount);
            if (paid < 0 || paid >= bill.TotalAmount)
            {
                throw new BillingException(409, "Số dư hóa đơn không còn hợp lệ để thu.");
            }

            var selections = request.Items.Where(item => item.BillId == bill.BillId).ToArray();
            CollectionAmount amount;
            if (selections.Length == 0)
            {
                foreach (var line in bill.BillLines.Where(line => line.Quantity > 0))
                {
                    var previous = previousItems.Where(item => item.BillLineId == line.BillLineId).Sum(item => item.Quantity);
                    var remaining = line.Quantity - previous;
                    if (remaining <= 0)
                    {
                        continue;
                    }

                    var part = CollectionAllocation.Portion(bill, line, previous, remaining);
                    value.SponsoredItems.Add(new SponsoredItem
                    {
                        SponsoredItemId = Guid.NewGuid(),
                        RestaurantId = restaurantId,
                        PaymentCollectionId = value.PaymentCollectionId,
                        BillLineId = line.BillLineId,
                        Quantity = remaining,
                        SubTotal = part.SubTotal,
                        DiscountAmount = part.DiscountAmount,
                        VatAmount = part.VatAmount,
                        ServiceAmount = part.ServiceAmount,
                        TotalAmount = part.TotalAmount
                    });
                }

                // A full bill includes only its remaining balances.
                amount = new CollectionAmount(bill.SubTotal - allocated.Where(row => row.BillId == bill.BillId).Sum(row => row.SubTotal),
                    bill.DiscountAmount - allocated.Where(row => row.BillId == bill.BillId).Sum(row => row.DiscountAmount),
                    bill.VatAmount - allocated.Where(row => row.BillId == bill.BillId).Sum(row => row.VatAmount),
                    bill.ServiceAmount - allocated.Where(row => row.BillId == bill.BillId).Sum(row => row.ServiceAmount),
                    bill.TotalAmount - paid);
            }
            else
            {
                var parts = new List<CollectionAmount>();
                foreach (var selection in selections)
                {
                    var line = bill.BillLines.SingleOrDefault(line => line.BillLineId == selection.BillLineId)
                        ?? throw new BillingException(409, "Dòng món không thuộc hóa đơn đã chọn.");
                    var previous = previousItems.Where(item => item.BillLineId == line.BillLineId).Sum(item => item.Quantity);
                    var part = CollectionAllocation.Portion(bill, line, previous, selection.Quantity);
                    parts.Add(part);
                    value.SponsoredItems.Add(new SponsoredItem
                    {
                        SponsoredItemId = Guid.NewGuid(),
                        RestaurantId = restaurantId,
                        PaymentCollectionId = value.PaymentCollectionId,
                        BillLineId = line.BillLineId,
                        Quantity = selection.Quantity,
                        SubTotal = part.SubTotal,
                        DiscountAmount = part.DiscountAmount,
                        VatAmount = part.VatAmount,
                        ServiceAmount = part.ServiceAmount,
                        TotalAmount = part.TotalAmount
                    });
                }

                amount = CollectionAllocation.Sum(parts);
            }

            if (amount.TotalAmount <= 0 || amount.TotalAmount > bill.TotalAmount - paid)
            {
                throw new BillingException(409, "Số tiền chọn trả hộ không hợp lệ hoặc vượt dư nợ hóa đơn.");
            }

            value.Bills.Add(new PaymentCollectionBill
            {
                PaymentCollectionBillId = Guid.NewGuid(),
                RestaurantId = restaurantId,
                PaymentCollectionId = value.PaymentCollectionId,
                BillId = bill.BillId,
                SubTotal = amount.SubTotal,
                DiscountAmount = amount.DiscountAmount,
                VatAmount = amount.VatAmount,
                ServiceAmount = amount.ServiceAmount,
                TotalAmount = amount.TotalAmount,
                BillHash = BillHash(bill),
                BillNumber = bill.BillNumber,
                RemainingBefore = bill.TotalAmount - paid
            });
        }

        if (value.Bills.Sum(bill => bill.TotalAmount) > 9999999999999999m)
        {
            throw new BillingException(409, "Tổng tiền phiếu vượt giới hạn lưu trữ thanh toán.");
        }

        return value;
    }

    private async Task<Guid> RequireCashier(Guid restaurantId, Guid shiftId, CancellationToken ct, bool lockShift = true)
    {
        var actor = await access.GetCurrentScopeAsync(restaurantId, ct);
        if (actor.IsAdministrator || actor.RoleId != "cashier" || !actor.RestaurantIds.Contains(restaurantId))
        {
            throw new BillingException(403, "Chỉ thu ngân được phân công tại nhà hàng được thao tác.");
        }

        var shift = await (lockShift ? shifts.LockByIdAsync(shiftId, ct) : shifts.GetDetailsAsync(shiftId, ct))
            ?? throw new BillingException(404, "Không tìm thấy ca thu ngân.");
        var details = await shifts.GetDetailsAsync(shiftId, ct);
        if (shift.Status != CashShiftStatuses.Active || shift.ClosedAt.HasValue || shift.CashierUserRef != actor.UserId
            || details?.CashRegister.RestaurantId != restaurantId)
        {
            throw new BillingException(409, "Ca thu ngân phải đang mở và thuộc người thao tác tại đúng nhà hàng.");
        }

        var unclosed = await shifts.GetUnclosedAsync(shift.CashRegisterId, ct);
        if (unclosed.Count != 1 || unclosed[0].CashShiftId != shiftId)
        {
            throw new BillingException(409, "Quầy chưa có ca duy nhất đang tiếp quản.");
        }

        return actor.UserId;
    }

    private async Task RequireCurrentCashier(PaymentCollection value, CancellationToken ct)
    {
        var actor = await access.GetCurrentScopeAsync(value.RestaurantId, ct);
        if (actor.IsAdministrator || actor.RoleId != "cashier" || !actor.RestaurantIds.Contains(value.RestaurantId))
        {
            throw new BillingException(403, "Chỉ thu ngân được phân công tại nhà hàng được thao tác.");
        }

        var originalShift = await shifts.GetDetailsAsync(value.CashShiftId, ct);
        if (originalShift?.CashRegister.RestaurantId != value.RestaurantId)
        {
            throw new BillingException(409, "Quầy của phiếu thanh toán không còn hợp lệ.");
        }

        var current = await shifts.GetUnclosedAsync(originalShift.CashRegisterId, ct);
        if (current.Count != 1)
        {
            throw new BillingException(409, "Quầy phải có đúng một ca đang tiếp quản.");
        }

        await RequireCashier(value.RestaurantId, current[0].CashShiftId, ct);
    }

    private async Task<PaymentCollection> Find(Guid restaurantId, Guid id, CancellationToken ct)
    {
        var value = await repository.GetByIdAsync(id, ct)
            ?? throw new BillingException(404, "Không tìm thấy phiếu thanh toán.");
        if (value.RestaurantId != restaurantId)
        {
            throw new BillingException(403, "Phiếu không thuộc nhà hàng.");
        }

        return value;
    }

    private static void Validate(PaymentCollectionRequest request)
    {
        if (request.CashShiftId == Guid.Empty || request.BillIds is null || request.Items is null
            || request.BillIds.Count + request.Items.Count is < 1 or > 50
            || request.BillIds.Any(id => id == Guid.Empty)
            || request.BillIds.Distinct().Count() != request.BillIds.Count
            || request.Items.Any(item => item is null || item.BillId == Guid.Empty || item.BillLineId == Guid.Empty || item.Quantity <= 0)
            || request.Items.Select(item => item.BillLineId).Distinct().Count() != request.Items.Count
            || request.Items.Any(item => request.BillIds.Contains(item.BillId))
            || request.PayerBillId == Guid.Empty
            || (request.PayerBillId.HasValue && (request.Items.Count == 0
                || request.Items.Any(item => item.BillId == request.PayerBillId) || request.BillIds.Count != 0)))
        {
            throw new BillingException(400, "Chọn tối đa 50 hóa đơn hoặc dòng món hợp lệ; hóa đơn trả hộ phải khác hóa đơn nguồn.");
        }
    }

    private static string RequestHash(PaymentCollectionRequest request)
    {
        return Hash(JsonSerializer.Serialize(new
        {
            request.CashShiftId,
            request.PayerBillId,
            Bills = request.BillIds.OrderBy(id => id),
            Items = request.Items.OrderBy(item => item.BillLineId).Select(item => new
            {
                item.BillId,
                item.BillLineId,
                Quantity = Normalize(item.Quantity)
            })
        }));
    }

    internal static string BillHash(Bill bill)
    {
        return Hash(JsonSerializer.Serialize(new
        {
            bill.BillId,
            SubTotal = Normalize(bill.SubTotal),
            DiscountAmount = Normalize(bill.DiscountAmount),
            VatAmount = Normalize(bill.VatAmount),
            ServiceAmount = Normalize(bill.ServiceAmount),
            TotalAmount = Normalize(bill.TotalAmount),
            Lines = bill.BillLines.OrderBy(line => line.BillLineId).Select(line => new
            {
                line.BillLineId,
                Quantity = Normalize(line.Quantity),
                UnitPriceSnapshot = Normalize(line.UnitPriceSnapshot),
                DiscountAllocated = Normalize(line.DiscountAllocated),
                VatAllocated = Normalize(line.VatAllocated),
                ServiceAllocated = Normalize(line.ServiceAllocated)
            })
        }));
    }

    private static decimal Normalize(decimal value)
    {
        return decimal.Parse(value.ToString("0.############################", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
    }

    private static string Hash(string text)
    {
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    }

    private static CollectionAmount Amount(PaymentCollectionBill value)
    {
        return new CollectionAmount(value.SubTotal, value.DiscountAmount, value.VatAmount, value.ServiceAmount, value.TotalAmount);
    }

    private static PaymentCollectionPreview MapPreview(PaymentCollection value)
    {
        return new PaymentCollectionPreview(value.RestaurantId, value.CashShiftId, value.PayerBillId,
            CollectionAllocation.Sum(value.Bills.Select(Amount)),
            value.Bills.Select(bill => new CollectionBillPreview(bill.BillId, bill.BillNumber, Amount(bill),
                bill.RemainingBefore, bill.RemainingBefore - bill.TotalAmount,
                value.Status == "Paid" && bill.RemainingBefore == bill.TotalAmount ? "Paid" : "Unpaid")).ToArray());
    }

    internal static PaymentCollectionResult Map(PaymentCollection value)
    {
        return new PaymentCollectionResult(value.PaymentCollectionId, value.Code, value.Status,
            value.CreatedAt, value.PaidAt, MapPreview(value),
            value.Attempts.Select(attempt => new CollectionAttemptResult(attempt.PaymentCollectionAttemptId,
                attempt.MethodCode, attempt.Status, attempt.Amount, attempt.CashReceived, attempt.ChangeAmount,
                attempt.Status == "Pending" && value.Status == "Draft" ? attempt.CheckoutUrl : null,
                attempt.Status == "Pending" && value.Status == "Draft" ? attempt.QrCode : null,
                attempt.ReconciliationReason)).ToArray());
    }
}
