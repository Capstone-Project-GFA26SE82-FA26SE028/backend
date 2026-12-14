using System.Linq.Expressions;
using System.Globalization;
using Billing.Common.Constants;
using System.Data;
using System.Security.Cryptography;
using System.Text;
using Billing.DAL.Interfaces;
using Billing.DAL.Models;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Shared.Persistence.Repositories;
using Shared.Common.Pagination;

namespace Billing.DAL.Implements;

public sealed class PaymentRepository(BillingDbContext db)
    : GenericRepository<Payment, BillingDbContext>(db), IPaymentRepository
{
    public async Task<bool> LockIdempotencyKeyAsync(string key, CancellationToken ct)
    {
        if (_context.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("Cần có giao dịch đang hoạt động để khóa yêu cầu thanh toán.");
        }

        if (!_context.Database.IsSqlServer())
        {
            return true;
        }

        var resource = new SqlParameter("@resource", SqlDbType.NVarChar, 255)
        {
            Value = "Billing.Payment.Key:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))
        };
        var result = new SqlParameter("@result", SqlDbType.Int)
        {
            Direction = ParameterDirection.Output
        };
        await _context.Database.ExecuteSqlRawAsync(
            "EXEC @result=sys.sp_getapplock @Resource=@resource,@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=10000;",
            [result, resource], ct);
        return (int)result.Value >= 0;
    }

    public async Task<IReadOnlyList<Payment>> GetByPayOsRequestKeyAsync(string key, CancellationToken ct)
    {
        return await Details().Where(value => value.IdempotencyKey == key || value.IdempotencyKey.StartsWith(key + ":"))
            .Take(2).ToListAsync(ct);
    }

    public Task<Payment?> GetByKeyAsync(string key, CancellationToken ct)
    {
        return Details().SingleOrDefaultAsync(payment => payment.IdempotencyKey == key, ct);
    }

    public Task<Payment?> GetDetailsAsync(Guid id, CancellationToken ct)
    {
        return Details().SingleOrDefaultAsync(payment => payment.PaymentId == id, ct);
    }

    public async Task<IReadOnlyList<Payment>> GetRestaurantPaymentsAsync(
        IReadOnlyList<Guid>? restaurantIds,
        Guid? restaurantId,
        CancellationToken ct)
    {
        var query = _context.Payments.AsNoTrackingWithIdentityResolution()
            .Include(payment => payment.Bill).ThenInclude(bill => bill.BillLines)
            .Include(payment => payment.CashShift)
            .Include(payment => payment.CashHandover)
            .AsQueryable();

        if (restaurantIds is not null)
        {
            query = query.Where(payment => restaurantIds.Contains(payment.Bill.RestaurantId));
        }

        if (restaurantId.HasValue)
        {
            query = query.Where(payment => payment.Bill.RestaurantId == restaurantId.Value);
        }

        return await query.AsSplitQuery().ToListAsync(ct);
    }

    public async Task<IReadOnlyDictionary<Guid, int>> GetBillPaymentCountsAsync(Guid shiftId, CancellationToken ct, Expression<Func<Payment, bool>>? include = null)
    {
        var billIds = _context.Payments.Where(value => value.CashShiftId == shiftId).Select(value => value.BillId);
        return await _context.Payments.AsNoTracking().Where(include ?? (value => true)).Where(value => billIds.Contains(value.BillId))
            .GroupBy(value => value.BillId).Select(group => new
            {
                BillId = group.Key,
                Count = group.Count()
            })
            .ToDictionaryAsync(value => value.BillId, value => value.Count, ct);
    }

    public async Task<IReadOnlyList<Payment>> GetForReconciliationAsync(Guid shiftId, CancellationToken ct)
    {
        return await _context.Payments.AsNoTrackingWithIdentityResolution().Where(value => value.CashShiftId == shiftId)
            .Include(value => value.CollectionAllocation).ThenInclude(value => value!.Collection).ThenInclude(value => value.Bills)
            .Include(value => value.CollectionAllocation).ThenInclude(value => value!.Collection).ThenInclude(value => value.Attempts)
            .Include(value => value.Bill).Include(value => value.CashMovements)
            .Include(value => value.CashHandover).Include(value => value.Refunds).ToListAsync(ct);
    }

    public void ResetProviderTracking()
    {
        if (_context.Database.CurrentTransaction is not null || _context.ChangeTracker.HasChanges())
        {
            throw new InvalidOperationException("Phải lưu và hoàn tất giao dịch trước đó trước khi thực hiện các bước với nhà cung cấp thanh toán.");
        }

        _context.ChangeTracker.Clear();
    }

    public Task<bool> LockProviderWorkAsync(Guid id, CancellationToken ct)
    {
        return LockResource("Billing.PayOS.Work:" + id.ToString("N"), 1000, ct);
    }

    public Task<bool> LockBankReferenceAsync(string reference, CancellationToken ct)
    {
        return LockResource("Billing.PayOS.Reference:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(reference))), 10000, ct);
    }

    public async Task<bool> BankReferenceUsedAsync(string reference, Guid exceptId, CancellationToken ct)
    {
        return await _context.Payments.IgnoreQueryFilters().AnyAsync(value => value.PaymentId != exceptId
            && value.ProviderTransactionId == reference, ct)
            || await _context.Set<PaymentCollectionAttempt>().IgnoreQueryFilters()
                .AnyAsync(value => value.ProviderTransactionId == reference, ct);
    }

    public async Task<string> AllocateOrderCodeAsync(CancellationToken ct)
    {
        if (!await LockResource("Billing.PayOS.OrderCode", 10000, ct))
        {
            throw new InvalidOperationException("Thao tác cấp mã đơn hàng của nhà cung cấp thanh toán đang bận.");
        }

        for (var attempt = 0; attempt < 10; attempt++)
        {
            var number = BitConverter.ToUInt64(RandomNumberGenerator.GetBytes(8)) & ((1UL << 53) - 1);
            if (number < 1000000000000UL)
            {
                continue;
            }

            var text = number.ToString(CultureInfo.InvariantCulture);
            if (!await _context.Payments.IgnoreQueryFilters().AnyAsync(value => value.ProviderOrderCode == text, ct)
                && !await _context.OnlinePayments.IgnoreQueryFilters().AnyAsync(value => value.ProviderOrderCode == (long)number, ct)
                  && !await _context.Set<PaymentCollectionAttempt>().IgnoreQueryFilters().AnyAsync(value => value.ProviderOrderCode == (long)number, ct))
            {
                return text;
            }
        }

        throw new InvalidOperationException("Không thể cấp mã đơn hàng duy nhất của nhà cung cấp thanh toán.");
    }

    public Task<Payment?> GetForProviderUpdateAsync(Guid id, CancellationToken ct)
    {
        return _context.Payments.Include(value => value.Bill).ThenInclude(bill => bill.VoucherRedemptions)
            .Include(value => value.Bill).ThenInclude(bill => bill.BillLines)
            .Include(value => value.Bill).ThenInclude(bill => bill.Payments).ThenInclude(value => value.CashMovements)
            .Include(value => value.Bill).ThenInclude(bill => bill.Payments).ThenInclude(value => value.Refunds)
            .Include(value => value.Bill).ThenInclude(bill => bill.Payments).ThenInclude(value => value.CashHandover)
            .Include(value => value.CashShift).ThenInclude(shift => shift.CashRegister)
            .AsSplitQuery().SingleOrDefaultAsync(value => value.PaymentId == id, ct);
    }

    public async Task<IReadOnlyList<Payment>> GetByProviderCodeAsync(string code, CancellationToken ct)
    {
        return await Details().Where(value => value.ProviderOrderCode == code).Take(2).ToListAsync(ct);
    }

    public async Task<(IReadOnlyList<Guid> Ids, int Total)> GetProviderBatchAsync(int skip, int take, DateTime paidSince, CancellationToken ct)
    {
        var query = _context.Payments.AsNoTracking().Where(value => value.MethodCode == PayOsStates.Method
            && value.IdempotencyKey.StartsWith(PayOsStates.KeyPrefix) && value.ProviderOrderCode != null
            && value.Status != PayOsStates.ReviewRequired
            && (value.Status != PaymentStatuses.Paid || value.CashShift.ClosedAt == null || value.PaidAt >= paidSince));
        var count = await query.CountAsync(ct);
        var ids = await query.OrderBy(value => value.PaymentId).Skip(skip).Take(take).Select(value => value.PaymentId).ToListAsync(ct);
        return (ids, count);
    }

    private async Task<bool> LockResource(string resource, int milliseconds, CancellationToken ct)
    {
        if (_context.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("Cần có giao dịch đang hoạt động để khóa dữ liệu nhà cung cấp thanh toán.");
        }

        if (!_context.Database.IsSqlServer())
        {
            return true;
        }

        var name = new SqlParameter("@resource", SqlDbType.NVarChar, 255)
        {
            Value = resource
        };
        var timeout = new SqlParameter("@timeout", SqlDbType.Int)
        {
            Value = milliseconds
        };
        var result = new SqlParameter("@result", SqlDbType.Int)
        {
            Direction = ParameterDirection.Output
        };
        await _context.Database.ExecuteSqlRawAsync("EXEC @result=sys.sp_getapplock @Resource=@resource,@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=@timeout;",
            [result, name, timeout], ct);
        return (int)result.Value >= 0;
    }

    public async Task<PagedResult<Payment>> GetPayOsPageAsync(Guid billId, Guid checkoutId, int page, int pageSize, CancellationToken ct)
    {
        var suffix = ":" + checkoutId.ToString("N");
        var query = Details().Where(value => value.BillId == billId && value.MethodCode == PayOsStates.Method
            && value.ProviderOrderCode != null && value.IdempotencyKey.StartsWith(PayOsStates.KeyPrefix)
            && value.IdempotencyKey.EndsWith(suffix));
        var total = await query.CountAsync(ct);
        var rows = await query.OrderByDescending(value => value.ExpiredAt).ThenBy(value => value.PaymentId)
            .Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        return new PagedResult<Payment>(rows, total, page, pageSize);
    }

    public async Task<IReadOnlyList<Guid>> GetBlockingIdsAsync(Guid billId, Expression<Func<Payment, bool>> predicate, CancellationToken ct)
    {
        return await _context.Payments.AsNoTracking().Where(value => value.BillId == billId)
            .Where(predicate).Where(value => value.Status != CashHandoverStatuses.PendingPayment
                || value.CashHandover == null || value.CashHandover.Status != CashHandoverStatuses.Pending
                || value.PaidAt != null || value.CashMovements.Any())
            .OrderBy(value => value.PaymentId).Select(value => value.PaymentId).Take(2).ToListAsync(ct);
    }

    private IQueryable<Payment> Details()
    {
        return _context.Payments.AsNoTracking().Include(payment => payment.Bill)
            .Include(payment => payment.CashShift).ThenInclude(shift => shift.CashRegister)
            .Include(payment => payment.CashMovements).Include(payment => payment.Refunds).Include(payment => payment.CashHandover);
    }
}
