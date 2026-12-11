using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Billing.Common.DTOs;
using Billing.Common.Exceptions;
using Billing.DAL.Models;

namespace Billing.BLL.Implements;

public sealed partial class JointBillService
{
    private async Task<JointBillPlan> Build(Guid restaurantId, JointBillRequest request, Guid? operationId, CancellationToken ct)
    {
        Validate(request);
        await RequireCashier(restaurantId, request.CashShiftId, ct);
        var ids = request.TableSessionIds.Prepend(request.PrimarySessionId).Distinct().ToArray();
        var display = await displays.GetByIdsAsync(restaurantId, ids, ct);
        var plan = new JointBillPlan
        {
            Request = request,
            Preview = new JointBillPreview
            {
                RestaurantId = restaurantId
            }
        };
        foreach (var sessionId in ids)
        {
            if (!display.TryGetValue(sessionId, out var info) || info.RestaurantId != restaurantId)
            {
                throw new BillingException(409, "Phiên bàn không còn hoạt động trong nhà hàng.", "SessionUnavailable");
            }

            var active = await checkouts.GetActiveAsync(sessionId, ct);
            if ((active is not null && active.JointBillId != operationId)
                || (!operationId.HasValue && await bills.SessionHasBillAsync(sessionId, ct)))
            {
                throw new BillingException(409, "Phiên đã thuộc hóa đơn hoặc yêu cầu thanh toán khác.", "SessionReserved");
            }

            var snapshot = await source.GetBySessionAsync(sessionId, ct);
            BillService.ValidateSource(snapshot, sessionId, requireItems: false);
            if (snapshot.RestaurantId != restaurantId)
            {
                throw new BillingException(409, "Các phiên phải cùng nhà hàng và không còn đơn chờ xác nhận.", "PendingOrders");
            }

            plan.Sources.Add(snapshot);
            plan.Hashes.Add(sessionId, BillService.Fingerprint(snapshot));
            plan.Preview.Sessions.Add(new JointBillSessionPreview(sessionId, info.Tables, snapshot.CustomerRef,
                snapshot.Items.Sum(line => BillService.UnitPrice(line.Item) * line.Quantity), snapshot.Items)
            {
                PendingOrderCount = snapshot.PendingOrderCount,
                PendingItems = snapshot.PendingItems
            });
            plan.Preview.PendingOrderCount += snapshot.PendingOrderCount;
        }

        if (plan.Sources.SelectMany(value => value.Items).Select(value => value.OrderItemId).Distinct().Count()
            != plan.Sources.Sum(value => value.Items.Count))
        {
            throw new BillingException(409, "Nguồn món bị trùng giữa các phiên.", "InvalidOrderSnapshot");
        }

        var customerIds = plan.Sources.Where(value => value.CustomerRef.HasValue)
            .Select(value => value.CustomerRef!.Value).Distinct().Order().ToList();
        plan.Preview.SessionCustomerRefs = customerIds;
        plan.Preview.RequiresCustomerConfirmation = customerIds.Count > 1
            && (!request.ConfirmLoyaltyCustomer || string.IsNullOrWhiteSpace(request.PhoneNumber));
        Guid? customerId = customerIds.Count == 1 ? customerIds[0] : null;
        if (!string.IsNullOrWhiteSpace(request.PhoneNumber))
        {
            // A three-digit table access code is never accepted as a loyalty phone.
            if (!System.Text.RegularExpressions.Regex.IsMatch(request.PhoneNumber, @"^0[0-9]{9}$"))
            {
                throw new BillingException(400, "Số nhận điểm phải đủ 10 chữ số, bắt đầu bằng 0.", "InvalidLoyaltyPhone");
            }

            customerId = await customers.ResolveForBillAsync(restaurantId, null, request.PhoneNumber, ct);
        }

        plan.Preview.CustomerRef = customerId;
        var effective = await policies.GetEffectiveAsync(clock.GetUtcNow().UtcDateTime, ct);
        if (effective.Count != 1 || effective[0].VatRate is < 0 or > 1 || effective[0].ServiceRate is < 0 or > 1
            || settings.Value.Currency != "VND" || settings.Value.OrderPriceBasis != "Exclusive")
        {
            throw new BillingException(409, "Cần chính sách VAT, phí và đơn vị tiền VND hợp lệ.", "InvalidTaxPolicy");
        }

        var draft = new Bill
        {
            RestaurantId = restaurantId,
            CustomerRef = customerId,
            Currency = "VND",
            Status = "Unpaid",
            VatRateSnapshot = effective[0].VatRate,
            ServiceRateSnapshot = effective[0].ServiceEnabled ? effective[0].ServiceRate : 0
        };
        BillItemReturns.Apply(plan);
        AddLines(draft, plan);
        if (customerId.HasValue)
        {
            var customer = await customers.GetCustomerAsync(restaurantId, customerId.Value, ct)
                ?? throw new BillingException(409, "Không tìm thấy khách nhận điểm tại nhà hàng.", "LoyaltyCustomerUnavailable");
            if (customer.DiscountPercent is < 0 or > 100)
            {
                throw new BillingException(409, "Ưu đãi hạng thành viên không hợp lệ.");
            }

            var discount = decimal.Round(draft.SubTotal * customer.DiscountPercent / 100m, 2, MidpointRounding.AwayFromZero);
            if (discount > 0)
            {
                draft.BillAdjustments.Add(new BillAdjustment
                {
                    BillAdjustmentId = Guid.NewGuid(),
                    Type = BillService.TierAdjustmentType,
                    Amount = discount,
                    RuleSnapshot = JsonSerializer.Serialize(new
                    {
                        customer.CustomerId,
                        customer.LoyaltyTierId,
                        customer.DiscountPercent
                    }),
                    Reason = "Ưu đãi hạng trên hóa đơn chung"
                });
                draft.DiscountAmount = discount;
            }
        }

        if (!string.IsNullOrWhiteSpace(request.VoucherCode))
        {
            var voucher = await vouchers.FindByCodeAsync(request.VoucherCode.Trim().ToUpperInvariant(), ct)
                ?? throw new BillingException(404, "Không tìm thấy voucher.", "VoucherUnavailable");
            var now = clock.GetUtcNow().UtcDateTime;
            if (!voucher.IsActive || voucher.StartAt > now || voucher.EndAt < now
                || (voucher.UsageLimit.HasValue && await vouchers.GetUsageCountAsync(voucher.VoucherId, ct) >= voucher.UsageLimit))
            {
                throw new BillingException(409, "Voucher không còn hiệu lực hoặc đã hết lượt.", "VoucherUnavailable");
            }

            var discount = voucher.DiscountType switch
            {
                "Percentage" => decimal.Round(draft.SubTotal * voucher.DiscountValue / 100m, 2, MidpointRounding.AwayFromZero),
                "FixedAmount" => voucher.DiscountValue,
                _ => throw new BillingException(409, "Quy tắc voucher không hợp lệ.", "VoucherUnavailable")
            };
            if (voucher.DiscountType == "Percentage")
            {
                discount = Math.Min(discount, voucher.MaximumDiscount ?? discount);
            }
            discount = Math.Min(discount, draft.SubTotal - draft.DiscountAmount);
            if (discount <= 0)
            {
                throw new BillingException(409, "Hóa đơn không còn phần tiền đủ điều kiện áp voucher.", "VoucherNotEligible");
            }

            plan.VoucherId = voucher.VoucherId;
            plan.VoucherAmount = discount;
            draft.DiscountAmount += discount;
            draft.BillAdjustments.Add(new BillAdjustment
            {
                BillAdjustmentId = Guid.NewGuid(),
                VoucherId = voucher.VoucherId,
                Type = "Voucher",
                Amount = discount,
                RuleSnapshot = JsonSerializer.Serialize(new
                {
                    Code = voucher.NormalizedVoucherCode,
                    voucher.DiscountType,
                    voucher.DiscountValue,
                    voucher.MaximumDiscount
                }),
                Reason = "Voucher trên hóa đơn chung"
            });
        }

        BillService.CalculateTotals(draft, draft.ServiceRateSnapshot, draft.VatRateSnapshot);
        plan.Preview.Bill = BillService.Map(draft);
        Enrich(plan.Preview);
        plan.Preview.PreviewToken = Hash(new
        {
            restaurantId,
            request.PrimarySessionId,
            Sessions = plan.Sources.OrderBy(value => value.TableSessionId).Select(value => new
            {
                value.TableSessionId,
                value.CustomerRef,
                value.PendingOrderCount,
                PendingHash = BillService.Fingerprint(new BillSourceDTO
                {
                    Items = value.PendingItems
                }),
                SourceHash = plan.Hashes[value.TableSessionId],
                Tables = plan.Preview.Sessions.Single(row => row.TableSessionId == value.TableSessionId)
                    .Tables.OrderBy(table => table.TableId).Select(table => new
                    {
                        table.TableId,
                        table.TableCode
                    })
            }),
            customerId,
            draft.VatRateSnapshot,
            draft.ServiceRateSnapshot,
            draft.SubTotal,
            draft.DiscountAmount,
            draft.TotalAmount,
            plan.VoucherId,
            Returns = request.Returns.Where(value => value.Quantity > 0).OrderBy(value => value.OrderItemId).Select(value => new
            {
                value.OrderItemId,
                value.Quantity,
                value.Kind,
                Reason = value.Quantity > 0 ? value.Reason?.Trim() : null
            }),
            ReturnStockProof = plan.Sources.SelectMany(value => value.Items)
                .Where(value => value.Item.ReturnedQuantity > 0 && value.Item.ReturnKind == "Unused")
                .OrderBy(value => value.OrderItemId).Select(value => new
                {
                    value.OrderItemId,
                    HasCompleteCost = value.CogsSnapshot.HasValue,
                    Tasks = value.ActiveCookingTaskIds.Order()
                }),
            Adjustments = draft.BillAdjustments.Select(value => new
            {
                value.Type,
                value.Amount,
                value.RuleSnapshot
            })
        });
        return plan;
    }

    private static void AddLines(Bill bill, JointBillPlan plan)
    {
        foreach (var snapshot in plan.Sources)
        {
            foreach (var item in snapshot.Items)
            {
                item.Item.SourceFingerprint = plan.Hashes[snapshot.TableSessionId];
                item.Item.StockReturnStatus = item.Item.ReturnedQuantity == 0 ? null
                    : bill.BillId == Guid.Empty ? "NotCommitted"
                    : item.Item.ReturnKind == "NotServed" ? "NotApplicable"
                    : plan.RestoredCosts.ContainsKey(item.OrderItemId) ? "Restocked" : "NotRestocked";
                var price = BillService.UnitPrice(item.Item);
                bill.BillLines.Add(new BillLine
                {
                    BillLineId = Guid.NewGuid(),
                    BillId = bill.BillId,
                    TableSessionRef = snapshot.TableSessionId,
                    OriginalTableRef = item.OriginalTableId,
                    OrderItemRef = item.OrderItemId,
                    ComboGroupRef = item.ComboGroupId,
                    Quantity = BillItemReturns.BillableQuantity(item),
                    UnitPriceSnapshot = price,
                    CogsSnapshot = BillItemReturns.Cost(item, plan),
                    ItemSnapshot = JsonSerializer.Serialize(item.Item)
                });
                bill.SubTotal += price * BillItemReturns.BillableQuantity(item);
            }
        }
    }

    private static string Hash(object value)
    {
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(value))));
    }

    private static void Validate(JointBillRequest request)
    {
        if (request is null || request.TableSessionIds is null || request.TableSessionIds.Count > 40 || request.PrimarySessionId == Guid.Empty
            || request.CashShiftId == Guid.Empty || request.TableSessionIds.Append(request.PrimarySessionId).Distinct().Count() is < 1 or > 20
            || request.TableSessionIds.Any(id => id == Guid.Empty) || request.VoucherCode?.Length > 50)
        {
            throw new BillingException(400, "Cần phiên chính, từ 1 đến 20 phiên và ca thu ngân hợp lệ.", "InvalidJointBillRequest");
        }

        BillItemReturns.Validate(request.Returns);
    }
}
