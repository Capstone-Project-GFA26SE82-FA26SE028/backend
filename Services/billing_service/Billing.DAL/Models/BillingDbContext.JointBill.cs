using Microsoft.EntityFrameworkCore;

namespace Billing.DAL.Models;

public partial class BillingDbContext
{
    private static void ConfigureJointBills(ModelBuilder builder)
    {
        builder.Entity<JointBill>(entity =>
        {
            entity.ToTable("JointBill");
            entity.HasKey(value => value.JointBillId);
            entity.Property(value => value.RequestHash).HasMaxLength(64).IsUnicode(false);
            entity.Property(value => value.PlanJson).IsRequired();
            entity.Property(value => value.Status).HasMaxLength(24).IsUnicode(false);
            entity.HasIndex(value => value.BillId).IsUnique().HasFilter("[BillId] IS NOT NULL");
            entity.HasOne<Bill>().WithMany().HasForeignKey(value => value.BillId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<CashShift>().WithMany().HasForeignKey(value => value.CashShiftId).OnDelete(DeleteBehavior.Restrict);
        });
        builder.Entity<BillCheckout>().HasOne<JointBill>().WithMany()
            .HasForeignKey(value => value.JointBillId).OnDelete(DeleteBehavior.Restrict);
    }
}
