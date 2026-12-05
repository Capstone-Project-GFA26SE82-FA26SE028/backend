using Customer.Common.Validation;
using Customer.BLL.Interfaces;
using Customer.Common.DTOs;
using Customer.Common.Exceptions;
using Customer.DAL.Interfaces;
using Customer.DAL.Models;

namespace Customer.BLL.Implements;

public sealed class CustomerLoyaltyService(
    ICustomerRepository customers,
    ILoyaltyRepository loyalty,
    ICustomerTransaction transaction,
    TimeProvider clock,
    ILoyaltyManagerAccess managerAccess) : ICustomerLoyaltyService
{
    public async Task<CustomerDTO?> GetById(Guid id, CancellationToken ct)
    {
        if (id == Guid.Empty)
        {
            throw new CustomerException(400, "Mã khách hàng không hợp lệ.");
        }

        var customer = await customers.GetByIdAsync(id, ct);
        if (customer is null)
        {
            return null;
        }

        return await MapCustomerDTO(customer, ct);
    }

    public async Task<CustomerDTO?> GetByPhone(string phone, CancellationToken ct)
    {
        var normalized = CustomerPhoneNumber.Normalize(phone);
        if (string.IsNullOrWhiteSpace(normalized))
        {
            throw new CustomerException(400, "Số điện thoại là bắt buộc.");
        }

        var customer = await FindPhone(normalized, ct);
        if (customer is null)
        {
            return null;
        }

        return await MapCustomerDTO(customer, ct);
    }

    public async Task<CustomerDTO> GetOrCreate(CreateCustomerDTO request, CancellationToken ct)
    {
        if (request is null)
        {
            throw new CustomerException(400, "Thông tin khách hàng là bắt buộc.");
        }

        var normalized = CustomerPhoneNumber.Normalize(request.PhoneNumber);
        if (string.IsNullOrWhiteSpace(normalized))
        {
            throw new CustomerException(400, "Số điện thoại không hợp lệ.");
        }

        var existing = await FindPhone(normalized, ct);
        if (existing is not null)
        {
            return await MapCustomerDTO(existing, ct);
        }

        var name = string.IsNullOrWhiteSpace(request.CustomerName)
            ? $"Khách {normalized}"
            : request.CustomerName.Trim();

        var defaultTier = await loyalty.GetDefaultTierAsync(ct);
        if (defaultTier is null)
        {
            throw new CustomerException(500, "Chưa có hạng thành viên nào được cấu hình.");
        }

        return await transaction.ExecuteAsync(async () =>
        {
            await customers.LockPhoneAsync(normalized, ct);
            var checkAgain = await FindPhone(normalized, ct);
            if (checkAgain is not null)
            {
                return await MapCustomerDTO(checkAgain, ct);
            }

            var newCustomer = new Customer.DAL.Models.Customer
            {
                CustomerId = Guid.NewGuid(),
                NormalizedPhone = normalized,
                CustomerName = name,
                LoyaltyTierId = defaultTier.LoyaltyTierId
            };

            customers.Create(newCustomer);
            return await MapCustomerDTO(newCustomer, ct, defaultTier);
        }, ct);
    }

    public async Task<(List<CustomerDTO> Items, int Total)> GetAll(
        int page,
        int pageSize,
        string? keyword,
        CancellationToken ct)
    {
        if (page < 1 || pageSize < 1 || pageSize > 100)
        {
            throw new CustomerException(400, "Phân trang không hợp lệ.");
        }

        var (items, total) = await customers.GetPageAsync(page, pageSize, keyword, ct);
        var dtos = new List<CustomerDTO>(items.Count);

        foreach (var c in items)
        {
            dtos.Add(await MapCustomerDTO(c, ct));
        }

        return (dtos, total);
    }

    public async Task<(List<CustomerDTO> Items, int Total)> GetAllByRestaurant(
        Guid restaurantId,
        int page,
        int pageSize,
        string? keyword,
        CancellationToken ct)
    {
        if (restaurantId == Guid.Empty)
        {
            throw new CustomerException(400, "Mã nhà hàng không hợp lệ.");
        }

        await managerAccess.EnsureMemberReadAccessAsync(restaurantId, ct);
        return await GetAll(page, pageSize, keyword, ct);
    }

    public async Task<List<LoyaltyTierDTO>> GetTiers(CancellationToken ct)
    {
        var tiers = await loyalty.GetAllTiersAsync(ct);
        return tiers.Select(MapTierDTO).ToList();
    }

    public async Task<List<LoyaltyTierDTO>> GetTiersByRestaurant(Guid restaurantId, CancellationToken ct)
    {
        if (restaurantId == Guid.Empty)
        {
            throw new CustomerException(400, "Mã nhà hàng không hợp lệ.");
        }

        await managerAccess.EnsureManagerAccessAsync(restaurantId, ct);
        var tiers = await loyalty.GetAllTiersAsync(ct);
        return tiers.Select(MapTierDTO).ToList();
    }

    public async Task<LoyaltyTierDTO> CreateTier(Guid restaurantId, SaveLoyaltyTierDTO request, CancellationToken ct)
    {
        if (restaurantId == Guid.Empty)
        {
            throw new CustomerException(400, "Mã nhà hàng không hợp lệ.");
        }

        ValidateTierRequest(request);
        await managerAccess.EnsureManagerAccessAsync(restaurantId, ct);

        var code = request.LoyaltyTierCode.Trim().ToUpperInvariant();
        var existing = await loyalty.GetTierByCodeAsync(code, ct);
        if (existing is not null)
        {
            throw new CustomerException(409, $"Mã hạng '{code}' đã tồn tại trong nhà hàng.");
        }

        var tier = new LoyaltyTier
        {
            LoyaltyTierId = Guid.NewGuid(),
            LoyaltyTierCode = code,
            LoyaltyTierName = request.LoyaltyTierName.Trim(),
            RequiredSpend = request.RequiredSpend,
            DiscountPercent = request.DiscountPercent,
            RestaurantId = restaurantId
        };

        return await transaction.ExecuteAsync(async () =>
        {
            loyalty.CreateTier(tier);
            return MapTierDTO(tier);
        }, ct);
    }

    public async Task<LoyaltyTierDTO> UpdateTier(Guid restaurantId, Guid tierId, SaveLoyaltyTierDTO request, CancellationToken ct)
    {
        if (restaurantId == Guid.Empty)
        {
            throw new CustomerException(400, "Mã nhà hàng không hợp lệ.");
        }

        if (tierId == Guid.Empty)
        {
            throw new CustomerException(400, "Mã hạng thành viên không hợp lệ.");
        }

        ValidateTierRequest(request);
        await managerAccess.EnsureManagerAccessAsync(restaurantId, ct);

        var tier = await loyalty.GetTierByIdAsync(tierId, ct);
        if (tier is null)
        {
            throw new CustomerException(404, "Không tìm thấy hạng thành viên.");
        }

        var code = request.LoyaltyTierCode.Trim().ToUpperInvariant();
        var duplicate = await loyalty.GetTierByCodeAsync(code, ct);
        if (duplicate is not null && duplicate.LoyaltyTierId != tierId)
        {
            throw new CustomerException(409, $"Mã hạng '{code}' đã được sử dụng cho hạng khác.");
        }

        return await transaction.ExecuteAsync(async () =>
        {
            tier.LoyaltyTierCode = code;
            tier.LoyaltyTierName = request.LoyaltyTierName.Trim();
            tier.RequiredSpend = request.RequiredSpend;
            tier.DiscountPercent = request.DiscountPercent;
            return MapTierDTO(tier);
        }, ct);
    }

    public async Task DeleteTier(Guid restaurantId, Guid tierId, CancellationToken ct)
    {
        if (restaurantId == Guid.Empty)
        {
            throw new CustomerException(400, "Mã nhà hàng không hợp lệ.");
        }

        if (tierId == Guid.Empty)
        {
            throw new CustomerException(400, "Mã hạng thành viên không hợp lệ.");
        }

        await managerAccess.EnsureManagerAccessAsync(restaurantId, ct);

        var tier = await loyalty.GetTierByIdAsync(tierId, ct);
        if (tier is null)
        {
            throw new CustomerException(404, "Không tìm thấy hạng thành viên.");
        }

        var totalTiers = await loyalty.CountTiersAsync(ct);
        if (totalTiers <= 1)
        {
            throw new CustomerException(400, "Không thể xóa hạng thành viên duy nhất của nhà hàng.");
        }

        var hasCustomers = await loyalty.HasAssignedCustomersAsync(tierId, ct);
        if (hasCustomers)
        {
            throw new CustomerException(400, "Không thể xóa hạng thành viên đang có khách hàng sử dụng.");
        }

        await transaction.ExecuteAsync(async () =>
        {
            loyalty.DeleteTier(tier);
            return true;
        }, ct);
    }

    public async Task<LoyaltyPolicyDTO> GetPolicyByRestaurant(Guid restaurantId, CancellationToken ct)
    {
        if (restaurantId == Guid.Empty)
        {
            throw new CustomerException(400, "Mã nhà hàng không hợp lệ.");
        }

        await managerAccess.EnsureManagerAccessAsync(restaurantId, ct);
        var policy = await loyalty.GetCurrentPolicyAsync(ct);
        if (policy is null)
        {
            return new LoyaltyPolicyDTO
            {
                PolicyId = Guid.Empty,
                RestaurantId = restaurantId,
                Version = 1,
                SpendPerPoint = 1000m,
                MoneyPerRedeemedPoint = 100m,
                EffectiveFrom = clock.GetUtcNow().UtcDateTime
            };
        }

        return MapPolicyDTO(policy);
    }

    public async Task<LoyaltyPolicyDTO> SavePolicy(Guid restaurantId, SaveLoyaltyPolicyDTO request, CancellationToken ct)
    {
        if (restaurantId == Guid.Empty)
        {
            throw new CustomerException(400, "Mã nhà hàng không hợp lệ.");
        }

        if (request is null)
        {
            throw new CustomerException(400, "Dữ liệu chính sách tích điểm không được để trống.");
        }

        if (request.SpendPerPoint <= 0)
        {
            throw new CustomerException(400, "Số tiền để tích 1 điểm phải lớn hơn 0.");
        }

        if (request.MoneyPerRedeemedPoint <= 0)
        {
            throw new CustomerException(400, "Số tiền quy đổi cho 1 điểm tiêu phải lớn hơn 0.");
        }

        await managerAccess.EnsureManagerAccessAsync(restaurantId, ct);

        var current = await loyalty.GetCurrentPolicyAsync(ct);
        var nextVersion = (current?.Version ?? 0) + 1;
        var now = clock.GetUtcNow().UtcDateTime;

        var newPolicy = new LoyaltyPolicy
        {
            PolicyId = Guid.NewGuid(),
            Version = nextVersion,
            SpendPerPoint = request.SpendPerPoint,
            MoneyPerRedeemedPoint = request.MoneyPerRedeemedPoint,
            EffectiveFrom = now,
            RestaurantId = restaurantId
        };

        return await transaction.ExecuteAsync(async () =>
        {
            loyalty.CreatePolicy(newPolicy);
            return MapPolicyDTO(newPolicy);
        }, ct);
    }

    private static void ValidateTierRequest(SaveLoyaltyTierDTO request)
    {
        if (request is null)
        {
            throw new CustomerException(400, "Thông tin hạng thành viên không được để trống.");
        }

        if (string.IsNullOrWhiteSpace(request.LoyaltyTierCode))
        {
            throw new CustomerException(400, "Mã hạng thành viên là bắt buộc.");
        }

        if (request.LoyaltyTierCode.Trim().Length > 50)
        {
            throw new CustomerException(400, "Mã hạng thành viên tối đa 50 ký tự.");
        }

        if (string.IsNullOrWhiteSpace(request.LoyaltyTierName))
        {
            throw new CustomerException(400, "Tên hạng thành viên là bắt buộc.");
        }

        if (request.LoyaltyTierName.Trim().Length > 100)
        {
            throw new CustomerException(400, "Tên hạng thành viên tối đa 100 ký tự.");
        }

        if (request.RequiredSpend < 0)
        {
            throw new CustomerException(400, "Mức chi tiêu yêu cầu không được âm.");
        }

        if (request.DiscountPercent < 0 || request.DiscountPercent > 100)
        {
            throw new CustomerException(400, "Tỷ lệ giảm giá phải từ 0% đến 100%.");
        }
    }

    private static LoyaltyTierDTO MapTierDTO(LoyaltyTier t) => new()
    {
        LoyaltyTierId = t.LoyaltyTierId,
        LoyaltyTierCode = t.LoyaltyTierCode,
        LoyaltyTierName = t.LoyaltyTierName,
        RequiredSpend = t.RequiredSpend,
        DiscountPercent = t.DiscountPercent
    };

    private static LoyaltyPolicyDTO MapPolicyDTO(LoyaltyPolicy p) => new()
    {
        PolicyId = p.PolicyId,
        RestaurantId = p.RestaurantId,
        Version = p.Version,
        SpendPerPoint = p.SpendPerPoint,
        MoneyPerRedeemedPoint = p.MoneyPerRedeemedPoint,
        EffectiveFrom = p.EffectiveFrom
    };

    public async Task<LoyaltyEarnResultDTO> EarnPoints(LoyaltyEarnRequestDTO request, CancellationToken ct)
    {
        if (request is null || request.CustomerId == Guid.Empty || request.BillId == Guid.Empty)
        {
            throw new CustomerException(400, "Mã khách hàng và mã hóa đơn là bắt buộc.");
        }

        if (request.FinalAmount <= 0)
        {
            return new LoyaltyEarnResultDTO
            {
                PointsEarned = 0,
                NewTotalPoints = await loyalty.GetAvailablePointsAsync(request.CustomerId, ct),
                TierUpgraded = false
            };
        }

        return await transaction.ExecuteAsync(async () =>
        {
            await loyalty.LockBillAsync(request.BillId, ct);
            await loyalty.LockCustomerAsync(request.CustomerId, ct);
            var customer = await customers.GetByIdAsync(request.CustomerId, ct);
            if (customer is null)
            {
                throw new CustomerException(404, "Không tìm thấy khách hàng.");
            }

            var existingEarn = await loyalty.GetEarnEntryByBillAsync(request.BillId, ct);
            if (existingEarn is not null)
            {
                if (existingEarn.CustomerId != customer.CustomerId || existingEarn.EligibleSpend != request.FinalAmount)
                {
                    throw new CustomerException(409, "Hóa đơn đã có giao dịch tích điểm cho khách hàng hoặc số tiền khác.");
                }

                var currentPoints = await loyalty.GetAvailablePointsAsync(customer.CustomerId, ct);
                return new LoyaltyEarnResultDTO
                {
                    PointsEarned = existingEarn.SignedPoint,
                    NewTotalPoints = currentPoints,
                    LoyaltyTierName = customer.LoyaltyTier?.LoyaltyTierName ?? "Thành viên",
                    TierUpgraded = false
                };
            }

            var now = clock.GetUtcNow().UtcDateTime;
            var policy = await loyalty.GetCurrentPolicyAsync(ct);
            var spendPerPoint = policy is { SpendPerPoint: > 0 } ? policy.SpendPerPoint : 1000m;
            var calculatedPoints = Math.Floor(request.FinalAmount / spendPerPoint);
            if (calculatedPoints > int.MaxValue)
            {
                throw new CustomerException(400, "Số điểm vượt giới hạn xử lý. Vui lòng kiểm tra chính sách tích điểm.");
            }

            var pointsToEarn = (int)calculatedPoints;

            if (policy is null)
            {
                policy = new LoyaltyPolicy
                {
                    PolicyId = Guid.NewGuid(),
                    Version = 1,
                    SpendPerPoint = 1000m,
                    MoneyPerRedeemedPoint = 100m,
                    EffectiveFrom = now,
                    RestaurantId = customer.RestaurantId
                };
                loyalty.CreatePolicy(policy);
            }

            loyalty.CreateEntry(new LoyaltyEntry
            {
                LoyaltyEntryId = Guid.NewGuid(),
                CustomerId = customer.CustomerId,
                BillRef = request.BillId,
                PolicyId = policy.PolicyId,
                Type = "Earn",
                SignedPoint = pointsToEarn,
                EligibleSpend = request.FinalAmount,
                SourceEventId = $"BILL-{request.BillId:N}",
                PostedAt = now
            });

            // Check Tier upgrade based on total spend
            var totalSpent = await loyalty.GetTotalSpentAsync(customer.CustomerId, ct) + request.FinalAmount;
            var targetTier = await loyalty.GetTierForSpendAsync(totalSpent, ct);
            var upgraded = false;

            if (targetTier is not null && targetTier.LoyaltyTierId != customer.LoyaltyTierId)
            {
                customer.LoyaltyTierId = targetTier.LoyaltyTierId;
                customer.LoyaltyTier = targetTier;
                upgraded = true;
            }

            var availablePoints = await loyalty.GetAvailablePointsAsync(customer.CustomerId, ct);

            return new LoyaltyEarnResultDTO
            {
                PointsEarned = pointsToEarn,
                NewTotalPoints = availablePoints + pointsToEarn,
                LoyaltyTierName = targetTier?.LoyaltyTierName ?? customer.LoyaltyTier?.LoyaltyTierName ?? "Thành viên",
                TierUpgraded = upgraded
            };
        }, ct);
    }

    public async Task<PointReservationResultDTO> ReservePoints(PointReservationRequestDTO request, CancellationToken ct)
    {
        if (request is null || request.CustomerId == Guid.Empty || request.BillId == Guid.Empty)
        {
            throw new CustomerException(400, "Mã khách hàng và mã hóa đơn là bắt buộc.");
        }

        if (request.Points <= 0)
        {
            throw new CustomerException(400, "Số điểm tích lũy cần giữ phải lớn hơn 0.");
        }

        return await transaction.ExecuteAsync(async () =>
        {
            await loyalty.LockBillAsync(request.BillId, ct);
            await loyalty.LockCustomerAsync(request.CustomerId, ct);
            if (await customers.GetByIdAsync(request.CustomerId, ct) is null)
            {
                throw new CustomerException(404, "Không tìm thấy khách hàng.");
            }

            var available = await loyalty.GetAvailablePointsAsync(request.CustomerId, ct);
            var existing = await loyalty.GetReservationByBillAsync(request.BillId, ct);
            if (existing is not null && existing.CustomerId != request.CustomerId)
            {
                throw new CustomerException(409, "Hóa đơn đang giữ điểm của khách hàng khác.");
            }

            var existingPoints = existing is not null && existing.ExpiredAt > clock.GetUtcNow().UtcDateTime ? existing.Point : 0;
            available += existingPoints;
            if (available < request.Points)
            {
                throw new CustomerException(400, $"Không đủ điểm tích lũy. Điểm hiện có: {available}, điểm yêu cầu: {request.Points}.");
            }

            var policy = await loyalty.GetCurrentPolicyAsync(ct);
            var moneyPerPoint = policy is { MoneyPerRedeemedPoint: > 0 } ? policy.MoneyPerRedeemedPoint : 100m;
            var discount = request.Points * moneyPerPoint;

            // Replace a reservation only after including its currently held points in availability.
            if (existing is not null)
            {
                existing.Status = "Cancelled";
            }

            var now = clock.GetUtcNow().UtcDateTime;
            var reservation = new PointReservation
            {
                PointReservationId = Guid.NewGuid(),
                CustomerId = request.CustomerId,
                BillRef = request.BillId,
                Point = request.Points,
                Status = "Pending",
                ExpiredAt = now.AddMinutes(30)
            };

            loyalty.CreateReservation(reservation);

            return new PointReservationResultDTO
            {
                PointReservationId = reservation.PointReservationId,
                ReservedPoints = request.Points,
                DiscountAmount = discount,
                RemainingPoints = available - request.Points
            };
        }, ct);
    }

    public async Task CommitPoints(Guid billId, CancellationToken ct)
    {
        if (billId == Guid.Empty)
        {
            throw new CustomerException(400, "Mã hóa đơn không hợp lệ.");
        }

        await transaction.ExecuteAsync(async () =>
        {
            await loyalty.LockBillAsync(billId, ct);
            var reservation = await loyalty.GetReservationByBillAsync(billId, ct);
            if (reservation is null || reservation.Status != "Pending")
            {
                return true;
            }

            await loyalty.LockCustomerAsync(reservation.CustomerId, ct);
            reservation.Status = "Committed";
            var existingRedeem = await loyalty.GetRedeemEntryByBillAsync(billId, ct);
            if (existingRedeem is not null)
            {
                return true;
            }

            var now = clock.GetUtcNow().UtcDateTime;
            var policy = await loyalty.GetCurrentPolicyAsync(ct);
            if (policy is null)
            {
                policy = new LoyaltyPolicy
                {
                    PolicyId = Guid.NewGuid(),
                    Version = 1,
                    SpendPerPoint = 1000m,
                    MoneyPerRedeemedPoint = 100m,
                    EffectiveFrom = now
                };
                loyalty.CreatePolicy(policy);
            }

            loyalty.CreateEntry(new LoyaltyEntry
            {
                LoyaltyEntryId = Guid.NewGuid(),
                CustomerId = reservation.CustomerId,
                BillRef = billId,
                PolicyId = policy.PolicyId,
                Type = "Redeem",
                SignedPoint = -reservation.Point,
                EligibleSpend = 0m,
                SourceEventId = $"REDEEM-{billId:N}",
                PostedAt = now
            });

            return true;
        }, ct);
    }

    public async Task CancelPoints(Guid billId, CancellationToken ct)
    {
        if (billId == Guid.Empty)
        {
            throw new CustomerException(400, "Mã hóa đơn không hợp lệ.");
        }

        await transaction.ExecuteAsync(async () =>
        {
            await loyalty.LockBillAsync(billId, ct);
            var reservation = await loyalty.GetReservationByBillAsync(billId, ct);
            if (reservation is not null && reservation.Status == "Pending")
            {
                await loyalty.LockCustomerAsync(reservation.CustomerId, ct);
                reservation.Status = "Cancelled";
            }

            return true;
        }, ct);
    }

    private async Task<Customer.DAL.Models.Customer?> FindPhone(string normalized, CancellationToken ct)
    {
        var matches = await customers.GetByPhonesAsync([normalized, normalized[1..]], ct);
        if (matches.Count > 1)
        {
            throw new CustomerException(409, "Số điện thoại đang có nhiều hồ sơ thành viên tại nhà hàng. Vui lòng liên hệ nhà hàng đối soát; hệ thống không tự gộp điểm.");
        }

        return matches.SingleOrDefault();
    }

    private async Task<CustomerDTO> MapCustomerDTO(
        Customer.DAL.Models.Customer customer,
        CancellationToken ct,
        LoyaltyTier? tier = null)
    {
        var resolvedTier = tier ?? customer.LoyaltyTier ?? await loyalty.GetTierByIdAsync(customer.LoyaltyTierId, ct);
        var points = await loyalty.GetAvailablePointsAsync(customer.CustomerId, ct);
        var totalSpent = await loyalty.GetTotalSpentAsync(customer.CustomerId, ct);
        var policy = await loyalty.GetCurrentPolicyAsync(ct);
        var moneyPerRedeemedPoint = policy is { MoneyPerRedeemedPoint: > 0 } ? policy.MoneyPerRedeemedPoint : 100m;

        return new CustomerDTO
        {
            CustomerId = customer.CustomerId,
            NormalizedPhone = CustomerPhoneNumber.TryNormalize(customer.NormalizedPhone, out var canonicalPhone) ? canonicalPhone : customer.NormalizedPhone,
            CustomerName = customer.CustomerName,
            LoyaltyTierId = customer.LoyaltyTierId,
            LoyaltyTierName = resolvedTier?.LoyaltyTierName ?? "Thành viên",
            LoyaltyTierCode = resolvedTier?.LoyaltyTierCode ?? "BRONZE",
            DiscountPercent = resolvedTier?.DiscountPercent ?? 0m,
            AvailablePoints = points,
            TotalSpent = totalSpent,
            MoneyPerRedeemedPoint = moneyPerRedeemedPoint
        };
    }
}

