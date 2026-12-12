using System.Data;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Billing.BLL.Interfaces;
using Billing.Common.Constants;
using Billing.Common.DTOs;
using Billing.Common.Exceptions;
using Billing.Common.Settings;
using Billing.DAL.Interfaces;
using Billing.DAL.Models;
using Microsoft.Extensions.Options;
using Shared.Common.Billing;
using Shared.Persistence.Interfaces;

namespace Billing.BLL.Implements;

public sealed partial class JointBillService(IJointBillRepository repository, IBillRepository bills,
    IBillCheckoutRepository checkouts, IPaymentRepository payments, ICashShiftRepository shifts,
    ITaxFeePolicyRepository policies, IVoucherRepository vouchers, IUnitOfWork work,
    IBillingAccess access, IBillSourceClient source, IBillingSessionDisplayClient displays,
    ICustomerLoyaltyClient customers, IJointCheckoutSourceClient ordering, IPayOsPaymentService payOs,
    IOptions<CashRegisterAccessSettings> roles, IOptions<BillSettings> settings, TimeProvider clock,
    IPaymentCollectionRepository? collections = null) : IJointBillService
{
    public async Task<JointBillResult> Preview(Guid restaurantId, JointBillRequest request, CancellationToken ct)
    {
        var plan = await Build(restaurantId, request, null, ct);
        var activeDraft = plan.Preview.ItemCollection?.ActiveDraft;
        if (request.CollectionPreviewItems is null && collections is not null && plan.Sources.Count == 1)
        {
            var stored = await collections.GetActiveSessionDraftAsync(restaurantId, request.PrimarySessionId, ct);
            activeDraft = stored is null ? null : MapDraft(stored);
        }

        return new JointBillResult
        {
            Preview = plan.Preview,
            ItemCollectionDraft = activeDraft,
            Status = "Preview",
            ReturnStatus = (plan.Request.Returns?.Count ?? 0) > 0 ? "Draft" : "None",
            CanEditReturns = activeDraft is null,
            CanCreate = activeDraft is null && plan.Preview.PendingOrderCount == 0 && plan.Preview.Bill.Items.Count > 0
                && !plan.Preview.RequiresCustomerConfirmation,
            Code = activeDraft is not null ? "ItemCollectionReserved"
                : plan.Preview.PendingOrderCount > 0 ? "PendingOrders"
                : plan.Preview.Bill.Items.Count == 0 ? "NoBillableItems"
                : plan.Preview.RequiresCustomerConfirmation ? "LoyaltyConfirmationRequired" : null
        };
    }

    public async Task<JointBillResult> Create(Guid restaurantId, Guid id, JointBillRequest request, CancellationToken ct)
    {
        Validate(request);
        if (request.CollectionPreviewItems is not null)
        {
            throw new BillingException(400, "Dữ liệu xem trước phần thu riêng chỉ dùng ở bước tạm tính.");
        }

        if (id == Guid.Empty || request.PreviewToken?.Length != 64)
        {
            throw new BillingException(400, "Cần Idempotency-Key UUID và previewToken từ lần xem tạm tính.");
        }

        var normalizedReturns = (request.Returns ?? [])
            .OrderBy(item => item.OrderItemId)
            .Select(item => new
            {
                item.OrderItemId,
                item.Quantity,
                Reason = item.Reason?.Trim() ?? string.Empty
            })
            .ToArray();

        var requestHash = Hash(new
        {
            restaurantId,
            request.PrimarySessionId,
            Sessions = request.TableSessionIds.Append(request.PrimarySessionId).Distinct().Order(),
            request.CashShiftId,
            request.PhoneNumber,
            request.ConfirmLoyaltyCustomer,
            VoucherCode = request.VoucherCode?.Trim().ToUpperInvariant(),
            request.PreviewToken,
            Returns = normalizedReturns
        });
        var group = await work.ExecuteInTransactionAsync(async () =>
        {
            await RequireCashier(restaurantId, request.CashShiftId, ct);
            await LockOperation(id, ct);
            var stored = await repository.GetByIdAsync(id, ct);
            if (stored is not null)
            {
                if (stored.RestaurantId != restaurantId || stored.RequestHash != requestHash)
                {
                    throw new BillingException(409, "Idempotency-Key đã dùng với nội dung khác.", "IdempotencyConflict");
                }

                return stored;
            }

            foreach (var sessionId in request.TableSessionIds.Append(request.PrimarySessionId).Distinct().Order())
            {
                if (!await bills.LockSessionAsync(sessionId, ct))
                {
                    throw new BillingException(409, "Phiên đang được xử lý.", "SessionBusy");
                }
            }

            if (collections is not null)
            {
                foreach (var sessionId in request.TableSessionIds.Append(request.PrimarySessionId).Distinct())
                {
                    if (await collections.GetActiveSessionDraftAsync(restaurantId, sessionId, ct) is not null)
                    {
                        throw new BillingException(409, "Hãy xử lý phiếu tách trước khi lập hóa đơn.", "ItemCollectionReserved");
                    }
                }
            }

            var plan = await Build(restaurantId, request, null, ct);
            if (plan.Preview.PreviewToken != request.PreviewToken)
            {
                return new JointBill
                {
                    JointBillId = id,
                    RestaurantId = restaurantId,
                    CashShiftId = request.CashShiftId,
                    Status = "PreviewChanged",
                    PlanJson = JsonSerializer.Serialize(plan)
                };
            }

            if (plan.Preview.PendingOrderCount > 0)
            {
                throw new BillingException(409, "Còn món chờ xác nhận. Vui lòng xử lý trước khi lập hóa đơn.", "PendingOrders");
            }

            if (plan.Preview.Bill.Items.Count == 0)
            {
                throw new BillingException(409, "Chưa có món đủ điều kiện tính tiền.", "NoBillableItems");
            }

            if (plan.Preview.RequiresCustomerConfirmation
                && (!request.ConfirmLoyaltyCustomer || string.IsNullOrWhiteSpace(request.PhoneNumber)))
            {
                throw new BillingException(409, "Các phiên có khách tích điểm khác nhau. Chọn và xác nhận một số nhận điểm.", "LoyaltyConfirmationRequired");
            }

            var actor = await RequireCashier(restaurantId, request.CashShiftId, ct);
            var shift = await shifts.GetDetailsAsync(request.CashShiftId, ct)
                ?? throw new BillingException(404, "Không tìm thấy ca.");
            var value = new JointBill
            {
                JointBillId = id,
                RestaurantId = restaurantId,
                CashShiftId = request.CashShiftId,
                ActorUserRef = actor,
                PrimarySessionRef = request.PrimarySessionId,
                RequestHash = requestHash,
                PlanJson = JsonSerializer.Serialize(plan),
                CreatedAt = clock.GetUtcNow().UtcDateTime
            };
            repository.Add(value);
            foreach (var sessionId in plan.Hashes.Keys.Order())
            {
                await checkouts.ReleaseBareSubmittedAsync(sessionId, shift.CashRegisterId, value.CreatedAt, ct);
                checkouts.Add(new BillCheckout
                {
                    CheckoutId = CheckoutId(id, sessionId, request.PrimarySessionId),
                    JointBillId = id,
                    TableSessionRef = sessionId,
                    CashRegisterId = shift.CashRegisterId,
                    Status = "JointPreparing",
                    SourceHash = plan.PostReturnHashes.GetValueOrDefault(sessionId) ?? plan.Hashes[sessionId],
                    CreatedAt = value.CreatedAt,
                    SubmittedAt = value.CreatedAt
                });
            }

            return value;
        }, IsolationLevel.Serializable, ct);
        if (group.Status == "PreviewChanged")
        {
            var changedPlan = Plan(group);
            return new JointBillResult
            {
                HttpStatus = 409,
                Code = "PreviewChanged",
                Status = "PreviewChanged",
                ReturnStatus = (changedPlan.Request.Returns?.Count ?? 0) > 0 ? "Draft" : "None",
                CanEditReturns = true,
                Preview = changedPlan.Preview
            };
        }

        if (group.Status == "Preparing")
        {
            try
            {
                await ordering.FreezeAsync(await Command(group, false, ct), ct);
                await CompleteCreation(group, ct);
            }
            catch (BillingException error) when (error.Code == "PreviewChanged")
            {
                await Cancel(restaurantId, id, ct);
                var fresh = await Preview(restaurantId, request, ct);
                fresh.HttpStatus = 409;
                fresh.Code = "PreviewChanged";
                fresh.Status = "PreviewChanged";
                fresh.CanEditReturns = true;
                return fresh;
            }
        }

        if (group.Status == "Active")
        {
            await ordering.BindAsync(await Command(group, true, ct), ct);
        }

        return await GetById(restaurantId, id, ct);
    }

    private Task CompleteCreation(JointBill group, CancellationToken ct)
    {
        return work.ExecuteInTransactionAsync(async () =>
        {
            await LockOperation(group.JointBillId, ct);
            group = await Find(group.RestaurantId, group.JointBillId, ct);
            await LockPrimary(group, ct);
            if (group.Status == "Active")
            {
                return true;
            }

            if (group.Status != "Preparing")
            {
                throw new BillingException(409, "Yêu cầu đã thay đổi. Tải lại trạng thái hóa đơn chung.", "JointBillChanged");
            }

            var plan = Plan(group);
            var current = await Build(group.RestaurantId, plan.Request, group.JointBillId, ct);
            if (current.Preview.PreviewToken != plan.Preview.PreviewToken)
            {
                throw new BillingException(409, "Tạm tính đã thay đổi.", "PreviewChanged");
            }

            // Service progress and cooking cost may advance without changing the payable quote.
            // Keep those freshly verified facts when taking the immutable invoice snapshot.
            plan = current;
            group.PlanJson = JsonSerializer.Serialize(plan);
            var bill = new Bill
            {
                BillId = group.JointBillId,
                RestaurantId = group.RestaurantId,
                PrimarySessionRef = group.PrimarySessionRef,
                CustomerRef = plan.Preview.CustomerRef,
                BillNumber = "JB-" + group.JointBillId.ToString("N")[..12].ToUpperInvariant(),
                Currency = "VND",
                Status = "Unpaid",
                CreatedAt = clock.GetUtcNow().UtcDateTime,
                DiscountAmount = plan.Preview.Bill.DiscountAmount,
                VatRateSnapshot = plan.Preview.Bill.VatRateSnapshot,
                ServiceRateSnapshot = plan.Preview.Bill.ServiceRateSnapshot
            };
            AddLines(bill, plan);
            foreach (var adjustment in plan.Preview.Bill.Adjustments)
            {
                bill.BillAdjustments.Add(new BillAdjustment
                {
                    BillAdjustmentId = Guid.NewGuid(),
                    BillId = bill.BillId,
                    Type = adjustment.Type,
                    VoucherId = adjustment.VoucherId,
                    Amount = adjustment.Amount,
                    RuleSnapshot = adjustment.RuleSnapshot,
                    ActorUserRef = group.ActorUserRef,
                    Reason = adjustment.Reason
                });
            }

            if (plan.VoucherId.HasValue)
            {
                bill.VoucherRedemptions.Add(new VoucherRedemption
                {
                    VoucherRedemptionId = Guid.NewGuid(),
                    BillId = bill.BillId,
                    VoucherId = plan.VoucherId.Value,
                    Status = "Reserved",
                    ReservedUntil = clock.GetUtcNow().UtcDateTime.AddHours(2)
                });
            }

            BillService.CalculateTotals(bill, bill.ServiceRateSnapshot, bill.VatRateSnapshot);
            await bills.AddAsync(bill);
            group.BillId = bill.BillId;
            group.Status = "Active";
            foreach (var checkout in await repository.GetCheckoutsAsync(group.JointBillId, ct))
            {
                checkout.BillId = bill.BillId;
                checkout.PreparedByRef = group.ActorUserRef;
                checkout.PreparedAt = clock.GetUtcNow().UtcDateTime;
                checkout.Status = "Prepared";
                checkout.SourceHash = PayOsPaymentService.Hash(bill);
            }

            return true;
        }, IsolationLevel.Serializable, ct);
    }

    public async Task<JointBillResult> GetById(Guid restaurantId, Guid id, CancellationToken ct)
    {
        var group = await Find(restaurantId, id, ct);
        var plan = Plan(group);
        var preview = plan.Preview;
        Bill? bill = null;
        if (group.BillId.HasValue)
        {
            bill = await bills.GetDetailsAsync(group.BillId.Value, ct);
            if (bill is null)
            {
                throw new BillingException(409, "Không tìm thấy bản chụp hóa đơn chung.");
            }

            preview.Bill = BillService.Map(bill);
            preview.CustomerRef = bill.CustomerRef;
        }

        Enrich(preview);
        var unpaid = bill is { Status: "Unpaid", PaidAt: null };
        var pending = bill?.Payments.Any(PayOsPaymentRules.IsBlocking) == true;
        var pendingHandover = bill?.Payments.Any(PayOsPaymentRules.IsPendingCashHandover) == true;
        var review = bill?.Payments.Any(value => PayOsPaymentRules.IsBlocking(value)
            && !PayOsPaymentRules.IsPendingCashHandover(value)
            && value.Status is not ("Pending" or "Paid")) == true;
        var reservedCollection = group.BillId.HasValue && collections is not null
            && (await collections.GetAllocationsAsync([group.BillId.Value], ct)).Count > 0;
        var hasReturns = (plan.Request.Returns?.Count ?? 0) > 0;
        var returnStatus = !hasReturns
            ? "None"
            : group.Status switch
            {
                "Preparing" => "Pending",
                "Active" => "Committed",
                "Cancelling" => "ReversalPending",
                "Cancelled" => "Voided",
                _ => "Pending"
            };

        return new JointBillResult
        {
            JointBillId = group.JointBillId,
            CheckoutId = group.JointBillId,
            BillId = group.BillId,
            Status = bill?.Status == "Paid" ? "Paid" : group.Status == "Active"
                ? (group.PrintedAt.HasValue ? "Printed" : "Prepared") : group.Status,
            ReturnStatus = returnStatus,
            Preview = preview,
            CanEditReturns = false,
            CanPrint = group.Status == "Active" && !review && (bill?.Status is "Unpaid" or "Paid"),
            CanPay = group.Status == "Active" && unpaid && group.PrintedAt.HasValue && !review,
            CanRecall = group.Status == "Active" && unpaid && !review && !pendingHandover && !reservedCollection,
            CanCancel = !review && !pendingHandover && !reservedCollection
                && (group.Status is "Preparing" or "Cancelling" || (group.Status == "Active" && unpaid)),
            Code = review ? "PendingReconciliation"
                : pendingHandover ? "PendingCashHandover"
                : reservedCollection ? "CollectionReserved"
                : pending ? "PaymentInProgress"
                : null
        };
    }

    private static void Enrich(JointBillPreview preview)
    {
        preview.Items = preview.Sessions.SelectMany(session => session.Items.Select(item => (Item: item, Billable: true))
            .Concat(session.PendingItems.Select(item => (Item: item, Billable: false)))
            .Select(row =>
            {
                var returned = row.Billable ? row.Item.ReturnedQuantity : 0;
                var billableQty = row.Billable ? Math.Max(0, row.Item.Quantity - returned) : 0;
                var maxReturn = row.Billable && row.Item.IsReturnable
                    ? Math.Max(0, row.Item.Quantity - row.Item.PendingCancellationQuantity)
                    : 0;
                var unitPrice = BillService.UnitPrice(row.Item.Item);
                return new JointBillPreviewLine
                {
                    TableSessionId = session.TableSessionId,
                    OriginalTableId = row.Item.OriginalTableId,
                    SourceTableCode = session.Tables.FirstOrDefault(table => table.TableId == row.Item.OriginalTableId)?.TableCode
                        ?? string.Join(" + ", session.Tables.Select(table => table.TableCode)),
                    OrderItemId = row.Item.OrderItemId,
                    OrderStatus = row.Item.OrderStatus,
                    Item = row.Item.Item,
                    Quantity = row.Item.Quantity,
                    ReturnedQuantity = returned,
                    BillableQuantity = billableQty,
                    MaxReturnQuantity = maxReturn,
                    UnitPrice = unitPrice,
                    BillableLineTotal = row.Billable ? unitPrice * billableQty : null,
                    IsBillable = row.Billable
                };
            })).ToList();
        var order = preview.Sessions.Select((value, index) => (value.TableSessionId, index))
            .ToDictionary(value => value.TableSessionId, value => value.index);
        preview.Bill.Items = preview.Bill.Items.OrderBy(value => order[value.TableSessionRef])
            .ThenBy(value => value.OrderItemRef).ToList();
        foreach (var item in preview.Bill.Items)
        {
            item.SourceTableCode = preview.Sessions.SelectMany(value => value.Tables)
                .FirstOrDefault(value => value.TableId == item.OriginalTableRef)?.TableCode ?? string.Join(" + ", preview.Sessions.Single(value => value.TableSessionId == item.TableSessionRef)
                    .Tables.Select(value => value.TableCode));
        }

        preview.Sessions = preview.Sessions.Select((value, index) =>
        {
            var items = preview.Bill.Items.Where(line => line.TableSessionRef == value.TableSessionId).ToArray();
            var discount = items.Sum(line => line.DiscountAllocated);
            var vat = items.Sum(line => line.VatAllocated);
            var service = items.Sum(line => line.ServiceAllocated);
            return value with
            {
                DiscountAmount = discount,
                VatAmount = vat,
                ServiceAmount = service,
                TotalAmount = value.SubTotal - discount + vat + service
                    + (index == preview.Sessions.Count - 1 ? preview.Bill.RoundingAdjustment : 0)
            };
        }).ToList();
    }

    private async Task<Guid> RequireCashier(Guid restaurantId, Guid shiftId, CancellationToken ct)
    {
        var actor = await access.GetCurrentScopeAsync(restaurantId, ct);
        var shift = await shifts.GetDetailsAsync(shiftId, ct);
        if (actor.UserId == Guid.Empty || actor.IsAdministrator || !actor.RestaurantIds.Contains(restaurantId)
            || !roles.Value.CashierRoleIds.Contains(actor.RoleId, StringComparer.Ordinal)
            || shift is null || shift.CashierUserRef != actor.UserId || shift.CashRegister.RestaurantId != restaurantId
            || shift.Status != CashShiftStatuses.Active || shift.ClosedAt.HasValue)
        {
            throw new BillingException(403, "Cần thu ngân được phân công và đang mở ca tại nhà hàng.", "CashShiftRequired");
        }

        var open = await shifts.GetUnclosedAsync(shift.CashRegisterId, ct);
        if (open.Count != 1 || open[0].CashShiftId != shiftId)
        {
            throw new BillingException(409, "Ca thu ngân không còn hợp lệ.", "CashShiftRequired");
        }

        return actor.UserId;
    }

    private async Task<JointBill> Find(Guid restaurantId, Guid id, CancellationToken ct)
    {
        var group = await repository.GetByIdAsync(id, ct) ?? throw new BillingException(404, "Không tìm thấy hóa đơn chung.");
        if (group.RestaurantId != restaurantId)
        {
            throw new BillingException(403, "Hóa đơn không thuộc nhà hàng.");
        }

        await RequireCashier(restaurantId, group.CashShiftId, ct);
        return group;
    }

    private async Task LockOperation(Guid id, CancellationToken ct)
    {
        if (!await payments.LockIdempotencyKeyAsync("JointBill:" + id.ToString("N"), ct))
        {
            throw new BillingException(409, "Yêu cầu đang được xử lý. Thử lại cùng khóa.", "JointBillBusy");
        }
    }

    private async Task LockPrimary(JointBill group, CancellationToken ct)
    {
        if (!await bills.LockSessionAsync(group.PrimarySessionRef, ct))
        {
            throw new BillingException(409, "Hóa đơn đang được xử lý.", "JointBillBusy");
        }
    }

    private static JointBillPlan Plan(JointBill group)
    {
        return JsonSerializer.Deserialize<JointBillPlan>(group.PlanJson)
            ?? throw new BillingException(409, "Bản chụp hóa đơn chung không hợp lệ.");
    }

    private Task<JointCheckoutCommand> Command(JointBill group, bool postReturn, CancellationToken ct)
    {
        return BuildCommandAsync(group, postReturn, ct);
    }

    private async Task<JointCheckoutCommand> BuildCommandAsync(JointBill group, bool postReturn, CancellationToken ct)
    {
        var plan = Plan(group);
        var hashes = postReturn && plan.PostReturnHashes.Count > 0 ? plan.PostReturnHashes : plan.Hashes;
        return new JointCheckoutCommand
        {
            JointBillId = group.JointBillId,
            RestaurantId = group.RestaurantId,
            BillId = group.BillId,
            Members = (await repository.GetCheckoutsAsync(group.JointBillId, ct))
                .Select(value => new JointCheckoutMember(value.TableSessionRef, value.CheckoutId,
                    hashes.GetValueOrDefault(value.TableSessionRef) ?? plan.Hashes[value.TableSessionRef])).ToList(),
            Returns = (plan.Request.Returns ?? [])
                .OrderBy(ret => ret.OrderItemId)
                .Select(ret => new JointCheckoutReturnItem(ret.OrderItemId, ret.Quantity, ret.Reason?.Trim() ?? string.Empty))
                .ToList()
        };
    }

    private static Guid CheckoutId(Guid id, Guid sessionId, Guid primary)
    {
        if (sessionId == primary)
        {
            return id;
        }

        return new Guid(SHA256.HashData(Encoding.UTF8.GetBytes($"{id:N}:{sessionId:N}"))[..16]);
    }
}
