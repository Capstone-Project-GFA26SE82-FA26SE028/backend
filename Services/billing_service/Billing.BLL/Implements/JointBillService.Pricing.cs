using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Billing.Common.DTOs;
using Billing.Common.Exceptions;
using Billing.DAL.Models;

namespace Billing.BLL.Implements;

public sealed partial class JointBillService
{
    private async Task<JointBillPlan> Build(Guid restaurantId, JointBillRequest request, Guid? operationId, CancellationToken ct, Action<Bill>? onPriced = null)
    {
        Validate(request);
        await RequireCashier(restaurantId, request.CashShiftId, ct);
        var ids = request.TableSessionIds.Prepend(request.PrimarySessionId).Distinct().ToArray();
        var display = await displays.GetByIdsAsync(restaurantId, ids, ct);
        var shift = await shifts.GetDetailsAsync(request.CashShiftId, ct);
        var plan = new JointBillPlan
        {
            Request = request,
            Preview = new JointBillPreview
            {
                RestaurantId = restaurantId
            }
        };
        var loadedSessions = new List<(Guid SessionId, IReadOnlyList<BillingTableDisplayDTO> Tables, BillSourceDTO Snapshot)>(ids.Length);
        foreach (var sessionId in ids)
        {
            if (!display.TryGetValue(sessionId, out var info) || info.RestaurantId != restaurantId)
            {
                throw new BillingException(409, "Phiên bàn không còn hoạt động trong nhà hàng.", "SessionUnavailable");
            }

            var active = await checkouts.GetActiveAsync(sessionId, ct);
            var isBareSubmitted = !operationId.HasValue
                && active is { Status: "Submitted", JointBillId: null, BillId: null, PreparedAt: null }
                && (!active.CashRegisterId.HasValue || (shift is not null && active.CashRegisterId == shift.CashRegisterId));
            if ((active is not null && active.JointBillId != operationId && !isBareSubmitted)
                || (!operationId.HasValue && await bills.SessionHasBillAsync(sessionId, ct)))
            {
                throw new BillingException(409, "Phiên đã thuộc hóa đơn hoặc yêu cầu thanh toán khác.", "SessionReserved");
            }

            var snapshot = await source.GetBySessionAsync(sessionId, operationId, ct);
            BillService.ValidateSource(snapshot, sessionId, requireItems: false);
            if (snapshot.RestaurantId != restaurantId)
            {
                throw new BillingException(409, "Các phiên phải cùng nhà hàng và không còn đơn chờ xác nhận.", "PendingOrders");
            }

            plan.Sources.Add(snapshot);
            plan.Hashes.Add(sessionId, BillService.Fingerprint(snapshot));
            loadedSessions.Add((sessionId, info.Tables, snapshot));
            plan.Preview.PendingOrderCount += snapshot.PendingOrderCount;
        }

        if (plan.Sources.SelectMany(value => value.Items).Select(value => value.OrderItemId).Distinct().Count()
            != plan.Sources.Sum(value => value.Items.Count))
        {
            throw new BillingException(409, "Nguồn món bị trùng giữa các phiên.", "InvalidOrderSnapshot");
        }

        var returnByItemId = (request.Returns ?? [])
            .ToDictionary(item => item.OrderItemId);
        var itemsById = plan.Sources
            .SelectMany(src => src.Items)
            .ToDictionary(item => item.OrderItemId);
        var pendingById = plan.Sources
            .SelectMany(src => src.PendingItems)
            .ToDictionary(item => item.OrderItemId);

        foreach (var (orderItemId, ret) in returnByItemId)
        {
            if (!itemsById.TryGetValue(orderItemId, out var target))
            {
                if (pendingById.ContainsKey(orderItemId))
                {
                    throw new BillingException(409, "Món đang chờ xác nhận, không thể trả chưa dùng.", "ReturnNotAllowed");
                }

                throw new BillingException(409, "Không tìm thấy món cần trả trong phiên bàn.", "ReturnItemNotFound");
            }

            if (target.OrderStatus == "PendingConfirmation" || target.ComboGroupId.HasValue)
            {
                throw new BillingException(409, "Món thuộc combo hoặc chưa xác nhận không được trả chưa dùng.", "ReturnNotAllowed");
            }

            if (!target.IsReturnable)
            {
                throw new BillingException(409, "Món ăn này không thuộc danh mục cho phép trả chưa dùng.", "ItemNotReturnable");
            }

            var maxReturn = Math.Max(0, target.Quantity - target.PendingCancellationQuantity);
            if (ret.Quantity > maxReturn)
            {
                throw new BillingException(409, $"Số lượng trả vượt quá số lượng còn có thể trả ({maxReturn}).", "ReturnQuantityExceeded");
            }
        }

        foreach (var (sessionId, tables, snapshot) in loadedSessions)
        {
            foreach (var line in snapshot.Items)
            {
                var returnedQty = returnByItemId.TryGetValue(line.OrderItemId, out var ret) ? ret.Quantity : 0;
                line.ReturnedQuantity = returnedQty;
                line.Item.ReturnedQuantity = returnedQty;
            }

            var postReturnSource = new BillSourceDTO
            {
                TableSessionId = snapshot.TableSessionId,
                RestaurantId = snapshot.RestaurantId,
                CustomerRef = snapshot.CustomerRef,
                PendingOrderCount = snapshot.PendingOrderCount,
                Items = snapshot.Items
                    .Where(line => line.Quantity - line.ReturnedQuantity > 0)
                    .Select(line => new BillSourceLineDTO
                    {
                        OrderStatus = line.OrderStatus,
                        OrderItemId = line.OrderItemId,
                        OriginalTableId = line.OriginalTableId,
                        ComboGroupId = line.ComboGroupId,
                        Quantity = line.Quantity - line.ReturnedQuantity,
                        Item = line.Item
                    })
                    .ToList()
            };
            plan.PostReturnHashes[sessionId] = BillService.Fingerprint(postReturnSource);

            plan.Preview.Sessions.Add(new JointBillSessionPreview(sessionId, tables, snapshot.CustomerRef,
                snapshot.Items.Sum(line => BillService.UnitPrice(line.Item) * Math.Max(0, line.Quantity - line.ReturnedQuantity)),
                snapshot.Items)
            {
                PendingOrderCount = snapshot.PendingOrderCount,
                PendingItems = snapshot.PendingItems
            });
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
        if (request.CollectionPreviewItems is not null)
        {
            plan.Preview.ItemCollection = PreviewItemCollection(draft, plan);
        }

        onPriced?.Invoke(draft);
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
                ReturnMeta = value.Items.OrderBy(item => item.OrderItemId).Select(item => new
                {
                    item.OrderItemId,
                    item.IsReturnable,
                    item.PendingCancellationQuantity
                }),
                Tables = plan.Preview.Sessions.Single(row => row.TableSessionId == value.TableSessionId)
                    .Tables.OrderBy(table => table.TableId).Select(table => new
                    {
                        table.TableId,
                        table.TableCode
                    })
            }),
            Returns = (request.Returns ?? []).OrderBy(item => item.OrderItemId).Select(item => new
            {
                item.OrderItemId,
                item.Quantity,
                Reason = item.Reason?.Trim() ?? string.Empty
            }),
            customerId,
            draft.VatRateSnapshot,
            draft.ServiceRateSnapshot,
            draft.SubTotal,
            draft.DiscountAmount,
            draft.TotalAmount,
            plan.VoucherId,
            Adjustments = draft.BillAdjustments.Select(value => new
            {
                value.Type,
                value.Amount,
                value.RuleSnapshot
            })
        });
        if (plan.Preview.ItemCollection is { } quote)
        {
            var reserved = collections is null ? null
                : await collections.GetActiveSessionDraftAsync(restaurantId, request.PrimarySessionId, ct);
            var activeDraft = reserved is null ? null : MapDraft(reserved);
            var previous = collections is null ? [] : await collections.ListSessionSplitsAsync(request.PrimarySessionId, ct);
            var paid = previous.Where(row => row.PaidAt.HasValue && row.RestaurantId == restaurantId)
                .SelectMany(row => MapDraft(row).Items).GroupBy(item => item.OrderItemRef)
                .ToDictionary(group => group.Key, group => group.Sum(item => item.Quantity));
            var held = activeDraft?.Items.ToDictionary(item => item.OrderItemRef, item => item.Quantity) ?? [];
            plan.Preview.ItemCollection = quote with
            {
                PreviewToken = Hash(new
                {
                    plan.Preview.PreviewToken,
                    Items = request.CollectionPreviewItems!.OrderBy(item => item.OrderItemRef),
                    quote.ToCollect
                }),
                ActiveDraft = activeDraft,
                Items = quote.Items.Select(item => item with
                {
                    Quantity = item.Quantity + paid.GetValueOrDefault(item.OrderItemRef),
                    PaidQuantity = paid.GetValueOrDefault(item.OrderItemRef),
                    ReservedQuantity = held.GetValueOrDefault(item.OrderItemRef),
                    AvailableQuantity = Math.Max(0, item.AvailableQuantity - held.GetValueOrDefault(item.OrderItemRef))
                }).ToArray()
            };
        }

        return plan;
    }

    private static void AddLines(Bill bill, JointBillPlan plan)
    {
        foreach (var snapshot in plan.Sources)
        {
            var fingerprint = plan.PostReturnHashes.GetValueOrDefault(snapshot.TableSessionId)
                ?? plan.Hashes[snapshot.TableSessionId];
            foreach (var item in snapshot.Items)
            {
                var billableQty = Math.Max(0, item.Quantity - item.ReturnedQuantity);
                item.Item.ReturnedQuantity = item.ReturnedQuantity;
                item.Item.SourceFingerprint = fingerprint;
                if (billableQty == 0)
                {
                    continue;
                }

                decimal? cogsSnapshot;
                if (item.CommittedReturnQuantity > 0 || !item.CogsSnapshot.HasValue || item.Quantity <= 0)
                {
                    cogsSnapshot = item.CogsSnapshot;
                }
                else
                {
                    cogsSnapshot = decimal.Round(
                        item.CogsSnapshot.Value * billableQty / item.Quantity,
                        2,
                        MidpointRounding.AwayFromZero);
                }

                var price = BillService.UnitPrice(item.Item);
                bill.BillLines.Add(new BillLine
                {
                    BillLineId = plan.Request.CollectionPreviewItems is null ? Guid.NewGuid() : item.OrderItemId,
                    BillId = bill.BillId,
                    TableSessionRef = snapshot.TableSessionId,
                    OriginalTableRef = item.OriginalTableId,
                    OrderItemRef = item.OrderItemId,
                    ComboGroupRef = item.ComboGroupId,
                    Quantity = billableQty,
                    UnitPriceSnapshot = price,
                    CogsSnapshot = cogsSnapshot,
                    ItemSnapshot = JsonSerializer.Serialize(item.Item)
                });
                bill.SubTotal += price * billableQty;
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

        if (request.Returns is null)
        {
            return;
        }

        var seen = new HashSet<Guid>();
        foreach (var item in request.Returns)
        {
            if (item is null || item.OrderItemId == Guid.Empty)
            {
                throw new BillingException(400, "Dòng món trả lại không hợp lệ.", "InvalidReturnRequest");
            }

            if (item.Quantity <= 0)
            {
                throw new BillingException(400, "Số lượng trả phải lớn hơn 0.", "InvalidReturnQuantity");
            }

            if (!string.IsNullOrWhiteSpace(item.Kind)
                && !string.Equals(item.Kind.Trim(), "Unused", StringComparison.OrdinalIgnoreCase))
            {
                throw new BillingException(400, "Loại trả món không hợp lệ.", "InvalidReturnRequest");
            }

            if ((item.Reason?.Trim().Length ?? 0) > 1000)
            {
                throw new BillingException(400, "Lý do trả món không được vượt quá 1000 ký tự.", "InvalidReturnRequest");
            }

            if (!seen.Add(item.OrderItemId))
            {
                throw new BillingException(400, "Không được trùng món trong danh sách trả lại.", "InvalidReturnRequest");
            }
        }
    }
}
