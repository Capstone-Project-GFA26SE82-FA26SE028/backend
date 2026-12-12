using Microsoft.EntityFrameworkCore;

namespace Billing.DAL.Models;

public partial class BillingDbContext
{
    private static void ConfigureCollections(ModelBuilder builder)
    {
        builder.Entity<SessionItemCollectionDraft>(entity =>
        {
            entity.ToTable("SessionItemCollectionDraft");
            entity.HasKey(value => value.Id);
            entity.Property(value => value.Id).ValueGeneratedNever();
            entity.Property(value => value.RequestHash).HasMaxLength(64).IsRequired();
            entity.Property(value => value.Snapshot).IsRequired();
            entity.HasIndex(value => new { value.RestaurantId, value.TableSessionId })
                .IsUnique().HasFilter("[CancelledAt] IS NULL AND [PaidAt] IS NULL");
        });
        builder.Entity<PaymentCollection>(entity =>
        {
            entity.ToTable("PaymentCollection");
            entity.HasKey(value => value.PaymentCollectionId);
            entity.Property(value => value.PaymentCollectionId).ValueGeneratedNever();
            entity.Property(value => value.Code).HasMaxLength(40).IsRequired();
            entity.Property(value => value.Status).HasMaxLength(30).IsRequired();
            entity.Property(value => value.IdempotencyKey).HasMaxLength(32).IsRequired();
            entity.Property(value => value.RequestHash).HasMaxLength(64).IsRequired();
            entity.HasIndex(value => new { value.RestaurantId, value.IdempotencyKey }).IsUnique();
            entity.HasOne<CashShift>().WithMany().HasForeignKey(value => value.CashShiftId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<Bill>().WithMany().HasForeignKey(value => value.PayerBillId).OnDelete(DeleteBehavior.Restrict);
        });
        builder.Entity<PaymentCollectionBill>(entity =>
        {
            entity.ToTable("PaymentCollectionBill");
            entity.HasKey(value => value.PaymentCollectionBillId);
            entity.Property(value => value.PaymentCollectionBillId).ValueGeneratedNever();
            entity.Property(value => value.BillHash).HasMaxLength(64).IsRequired();
            entity.Property(value => value.BillNumber).HasMaxLength(50).IsRequired();
            entity.HasOne(value => value.Payment).WithOne(value => value.CollectionAllocation)
                .HasForeignKey<PaymentCollectionBill>(value => value.PaymentId).OnDelete(DeleteBehavior.Restrict);
            entity.HasIndex(value => value.PaymentId).IsUnique().HasFilter("[PaymentId] IS NOT NULL");
            entity.HasIndex(value => new { value.PaymentCollectionId, value.BillId }).IsUnique();
            entity.HasOne(value => value.Collection).WithMany(value => value.Bills)
                .HasForeignKey(value => value.PaymentCollectionId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<Bill>().WithMany().HasForeignKey(value => value.BillId).OnDelete(DeleteBehavior.Restrict);
        });
        builder.Entity<SponsoredItem>(entity =>
        {
            entity.ToTable("SponsoredItem");
            entity.HasKey(value => value.SponsoredItemId);
            entity.Property(value => value.SponsoredItemId).ValueGeneratedNever();
            entity.Property(value => value.Quantity).HasPrecision(18, 6);
            entity.HasIndex(value => new { value.PaymentCollectionId, value.BillLineId }).IsUnique();
            entity.HasOne(value => value.Collection).WithMany(value => value.SponsoredItems)
                .HasForeignKey(value => value.PaymentCollectionId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<BillLine>().WithMany().HasForeignKey(value => value.BillLineId).OnDelete(DeleteBehavior.Restrict);
        });
        builder.Entity<PaymentCollectionAttempt>(entity =>
        {
            entity.ToTable("PaymentCollectionAttempt");
            entity.HasKey(value => value.PaymentCollectionAttemptId);
            entity.Property(value => value.PaymentCollectionAttemptId).ValueGeneratedNever();
            entity.Property(value => value.IdempotencyKey).HasMaxLength(32).IsRequired();
            entity.Property(value => value.MethodCode).HasMaxLength(20).IsRequired();
            entity.Property(value => value.Status).HasMaxLength(30).IsRequired();
            entity.Property(value => value.ProviderLinkId).HasMaxLength(100);
            entity.Property(value => value.VerificationSource).HasMaxLength(30);
            entity.Property(value => value.ReconciliationReason).HasMaxLength(300);
            entity.Property(value => value.ProviderTransactionId).HasMaxLength(255);
            entity.Property(value => value.CheckoutUrl).HasMaxLength(2048);
            entity.HasOne<CashShift>().WithMany().HasForeignKey(value => value.CashShiftId).OnDelete(DeleteBehavior.Restrict);
            entity.HasIndex(value => value.PaymentCollectionId).IsUnique().HasFilter("[Status] = 'Paid'");
            entity.HasIndex(value => new { value.RestaurantId, value.IdempotencyKey }).IsUnique();
            entity.HasIndex(value => value.ProviderOrderCode).IsUnique().HasFilter("[ProviderOrderCode] IS NOT NULL");
            entity.HasOne(value => value.Collection).WithMany(value => value.Attempts)
                .HasForeignKey(value => value.PaymentCollectionId).OnDelete(DeleteBehavior.Restrict);
        });

        foreach (var type in new[] { typeof(PaymentCollectionBill), typeof(SponsoredItem), typeof(PaymentCollectionAttempt) })
        {
            foreach (var property in builder.Entity(type).Metadata.GetProperties()
                .Where(value => value.ClrType == typeof(decimal) || value.ClrType == typeof(decimal?)))
            {
                if (property.Name != nameof(SponsoredItem.Quantity))
                {
                    property.SetPrecision(18);
                    property.SetScale(2);
                }
            }
        }
    }
}
