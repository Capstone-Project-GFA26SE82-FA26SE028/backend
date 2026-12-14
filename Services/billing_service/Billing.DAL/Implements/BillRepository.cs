using System.Data;
using Billing.Common.DTOs;
using Billing.DAL.Interfaces;
using Billing.DAL.Models;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Shared.Common.Pagination;
using Shared.Persistence.Repositories;

namespace Billing.DAL.Implements;

public sealed class BillRepository(BillingDbContext db) : GenericRepository<Bill, BillingDbContext>(db), IBillRepository
{
    public async Task<bool> LockSessionAsync(Guid sessionId, CancellationToken ct)
    {
        if (_context.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("Cần có giao dịch đang hoạt động để khóa thao tác tạo hóa đơn.");
        }

        if (!_context.Database.IsSqlServer())
        {
            return true;
        }

        var resource = new SqlParameter("@resource", SqlDbType.NVarChar, 255)
        {
            Value = $"Billing.Bill.Session:{sessionId:N}"
        };
        var result = new SqlParameter("@result", SqlDbType.Int)
        {
            Direction = ParameterDirection.Output
        };
        await _context.Database.ExecuteSqlRawAsync(
            "EXEC @result = sys.sp_getapplock @Resource = @resource, @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = 10000;",
            [result, resource], ct);
        return (int)result.Value >= 0;
    }

    public Task<bool> SessionHasBillAsync(Guid sessionId, CancellationToken ct)
    {
        return _context.BillLines.AnyAsync(line => line.TableSessionRef == sessionId && line.Bill.Status != "Cancelled" && !line.Bill.BillNumber.StartsWith("SPL-"), ct);
    }

    public Task<BillCheckout?> GetActiveCheckoutAsync(Guid sessionId, CancellationToken ct)
    {
        return _context.BillCheckouts.AsNoTracking().SingleOrDefaultAsync(value => value.TableSessionRef == sessionId
            && value.ReleasedAt == null, ct);
    }

    public Task<Bill?> GetDetailsAsync(Guid id, CancellationToken ct)
    {
        return _context.Bills.AsNoTracking()
            .Include(bill => bill.BillLines)
            .Include(bill => bill.Payments).ThenInclude(value => value.CashHandover)
            .Include(bill => bill.Payments).ThenInclude(value => value.CashMovements)
            .Include(bill => bill.Payments).ThenInclude(value => value.Refunds)
            .Include(bill => bill.BillAdjustments)
            .Include(bill => bill.VoucherRedemptions)
            .SingleOrDefaultAsync(bill => bill.BillId == id, ct);
    }

    public Task<Bill?> GetForRefreshAsync(Guid id, CancellationToken ct)
    {
        if (_context.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("Cần có giao dịch đang hoạt động để khóa hóa đơn trước khi cập nhật.");
        }

        var query = _context.Database.IsSqlServer()
            ? _context.Bills.FromSqlInterpolated($"SELECT * FROM dbo.Bill WITH (UPDLOCK, HOLDLOCK) WHERE BillId = {id}")
            : _context.Bills.Where(bill => bill.BillId == id);
        return query.Include(bill => bill.ReceiptPrints).Include(bill => bill.BillLines)
            .Include(bill => bill.Payments).ThenInclude(value => value.CollectionAllocation)
                .ThenInclude(value => value!.Collection).ThenInclude(value => value.Bills)
            .Include(bill => bill.Payments).ThenInclude(value => value.CollectionAllocation)
                .ThenInclude(value => value!.Collection).ThenInclude(value => value.Attempts)
            .Include(bill => bill.Payments).ThenInclude(value => value.CashMovements)
            .Include(bill => bill.Payments).ThenInclude(value => value.Refunds)
            .Include(bill => bill.Payments).ThenInclude(value => value.CashHandover)
            .Include(bill => bill.Payments)
            .Include(bill => bill.BillAdjustments)
            .Include(bill => bill.VoucherRedemptions)
            .SingleOrDefaultAsync(ct);
    }

    public Task<Bill?> GetBySessionForReceiptAsync(Guid sessionId, CancellationToken ct)
    {
        return _context.Bills.AsNoTrackingWithIdentityResolution()
            .Where(bill => bill.Status != "Cancelled" && !bill.BillNumber.StartsWith("SPL-") && bill.BillLines.Any(line => line.TableSessionRef == sessionId))
            .Include(bill => bill.BillLines)
            .Include(bill => bill.Payments).ThenInclude(value => value.CashMovements)
            .Include(bill => bill.Payments).ThenInclude(value => value.Refunds)
            .Include(bill => bill.Payments).ThenInclude(value => value.CashHandover)
            .Include(bill => bill.Payments).ThenInclude(value => value.CashShift).ThenInclude(shift => shift.CashRegister)
            .Include(bill => bill.Payments).ThenInclude(value => value.CollectionAllocation)
                .ThenInclude(value => value!.Collection).ThenInclude(value => value.Bills)
            .Include(bill => bill.Payments).ThenInclude(value => value.CollectionAllocation)
                .ThenInclude(value => value!.Collection).ThenInclude(value => value.Attempts)
            .AsSplitQuery()
            .OrderByDescending(bill => bill.PaidAt)
            .ThenByDescending(bill => bill.CreatedAt)
            .FirstOrDefaultAsync(ct);
    }

    public async Task<PagedResult<Bill>> GetPageAsync(BillQueryDTO query, IReadOnlyList<Guid>? restaurantIds, CancellationToken ct)
    {
        var source = _context.Bills.AsNoTracking().Where(bill => bill.Status == "Paid" || !bill.BillNumber.StartsWith("SPL-"));
        if (restaurantIds is not null)
        {
            source = source.Where(bill => restaurantIds.Contains(bill.RestaurantId));
        }

        if (query.RestaurantId.HasValue)
        {
            source = source.Where(bill => bill.RestaurantId == query.RestaurantId.Value);
        }

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var search = query.Search.Trim();
            source = source.Where(bill => bill.BillNumber.Contains(search));
        }

        var count = await source.CountAsync(ct);
        var items = await source
            .Include(bill => bill.BillLines)
            .Include(bill => bill.Payments)
            .Include(bill => bill.BillAdjustments)
            .OrderByDescending(bill => bill.CreatedAt)
            .ThenByDescending(bill => bill.BillNumber)
            .ThenByDescending(bill => bill.BillId)
            .Skip((query.Page - 1) * query.PageSize)
            .Take(query.PageSize)
            .ToListAsync(ct);
        return new PagedResult<Bill>(items, count, query.Page, query.PageSize);
    }
}
