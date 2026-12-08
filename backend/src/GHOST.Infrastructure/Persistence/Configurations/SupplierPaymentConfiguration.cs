using GHOST.Domain.Entities;
using GHOST.Infrastructure.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace GHOST.Infrastructure.Persistence.Configurations;

public sealed class SupplierPaymentConfiguration : IEntityTypeConfiguration<SupplierPayment>
{
    public void Configure(EntityTypeBuilder<SupplierPayment> builder)
    {
        builder.ToTable("SupplierPayments", table =>
        {
            table.HasCheckConstraint("CK_SupplierPayments_Amount", "[Amount] > 0");
            // Treasury (3) is a real source for a supplier payment: the screen offers it and the handler settles it. The check
            // was left at 1,2 when the expense table was widened in V2I, so a treasury payment was refused by the database.
            table.HasCheckConstraint("CK_SupplierPayments_Source", "[Source] IN (1, 2, 3)");
        });

        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.SupplierName).HasMaxLength(SupplierPayment.MaxSupplierNameLength).IsRequired();
        builder.Property(x => x.Amount).HasColumnType("decimal(18,2)");
        builder.Property(x => x.Note).HasMaxLength(SupplierPayment.MaxNoteLength);
        builder.Property(x => x.IdempotencyKey).HasMaxLength(SupplierPayment.MaxIdempotencyKeyLength);

        builder.HasOne<Shift>().WithMany().HasForeignKey(x => x.ShiftId).IsRequired(false).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<StockReceipt>().WithMany().HasForeignKey(x => x.ReceiptId).IsRequired(false).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.CreatedById).OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(x => new { x.SupplierName, x.PaidAt });
        builder.HasIndex(x => new { x.CreatedById, x.IdempotencyKey }).IsUnique().HasFilter("[IdempotencyKey] IS NOT NULL");
        builder.HasIndex(x => x.ReversalOfId).IsUnique().HasFilter("[ReversalOfId] IS NOT NULL");
    }
}
