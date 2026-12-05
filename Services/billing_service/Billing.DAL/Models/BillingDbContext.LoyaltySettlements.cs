using Microsoft.EntityFrameworkCore;

namespace Billing.DAL.Models;

public partial class BillingDbContext
{
    public DbSet<LoyaltySettlementOutbox> LoyaltySettlements => Set<LoyaltySettlementOutbox>();

    private static void ConfigureLoyaltySettlements(ModelBuilder builder)
    {
        builder.Entity<LoyaltySettlementOutbox>(entity =>
        {
            entity.ToTable("LoyaltySettlementOutbox");
            entity.HasKey(value => value.BillId);
            entity.Property(value => value.EligibleAmount).HasPrecision(18, 2);
            entity.Property(value => value.LastErrorCode).HasMaxLength(64).IsUnicode();
            entity.HasIndex(value => new { value.CompletedAt, value.NextAttemptAt });
            entity.HasOne<Bill>().WithMany().HasForeignKey(value => value.BillId).OnDelete(DeleteBehavior.Restrict);
        });
    }

    private async Task CaptureLoyaltySettlements(CancellationToken ct)
    {
        var bills = ChangeTracker.Entries<Bill>().Where(entry => entry.State == EntityState.Modified
            && entry.OriginalValues.GetValue<string>(nameof(Bill.Status)) != "Paid"
            && entry.Entity.Status == "Paid" && entry.Entity.PaidAt.HasValue
            && entry.Entity.CustomerRef.HasValue && entry.Entity.CustomerRef != Guid.Empty
            && entry.Entity.TotalAmount > 0).Select(entry => entry.Entity).ToArray();
        foreach (var bill in bills)
        {
            var verifiedPayment = ChangeTracker.Entries<Payment>().Any(entry =>
                entry.State is EntityState.Added or EntityState.Modified
                && entry.Entity.BillId == bill.BillId && entry.Entity.Status == "Paid"
                && entry.Entity.PaidAt.HasValue && entry.Entity.Amount > 0
                && entry.Entity.VerificationSource is "Cashier" or "PayOSQuery" or "CollectionVerified");
            if (!verifiedPayment || LoyaltySettlements.Local.Any(value => value.BillId == bill.BillId)
                || await LoyaltySettlements.AnyAsync(value => value.BillId == bill.BillId, ct))
            {
                continue;
            }

            LoyaltySettlements.Add(new LoyaltySettlementOutbox
            {
                BillId = bill.BillId,
                RestaurantId = bill.RestaurantId,
                CustomerId = bill.CustomerRef!.Value,
                EligibleAmount = bill.TotalAmount,
                CreatedAt = bill.PaidAt!.Value,
                NextAttemptAt = bill.PaidAt.Value
            });
        }
    }
}
