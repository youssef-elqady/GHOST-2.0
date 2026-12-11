using GHOST.Domain.Entities;
using GHOST.Infrastructure.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace GHOST.Infrastructure.Persistence.Configurations;

public sealed class StaffConsumptionConfiguration : IEntityTypeConfiguration<StaffConsumption>
{
    public void Configure(EntityTypeBuilder<StaffConsumption> builder)
    {
        builder.ToTable("StaffConsumptions", table =>
        {
            table.HasCheckConstraint("CK_StaffConsumptions_Quantity", "[Quantity] > 0");
            table.HasCheckConstraint("CK_StaffConsumptions_Amount", "[Amount] >= 0");
            // A take belongs to a staff account or to a named person's debt, never both and never neither (11 Dec 2026).
            table.HasCheckConstraint(
                "CK_StaffConsumptions_Person",
                "([StaffUserId] IS NOT NULL AND [ManualDebtId] IS NULL) OR ([StaffUserId] IS NULL AND [ManualDebtId] IS NOT NULL)");
        });

        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.Quantity).HasColumnType("decimal(18,3)");
        builder.Property(x => x.UnitPrice).HasColumnType("decimal(18,2)");
        builder.Property(x => x.UnitCost).HasColumnType("decimal(18,4)");
        builder.Property(x => x.Amount).HasColumnType("decimal(18,2)");
        builder.Property(x => x.Cost).HasColumnType("decimal(18,2)");
        builder.Property(x => x.Note).HasMaxLength(StaffConsumption.MaxNoteLength);
        builder.Property(x => x.IdempotencyKey).HasMaxLength(StaffConsumption.MaxIdempotencyKeyLength);

        builder.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.StaffUserId).IsRequired(false).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<ManualDebt>().WithMany().HasForeignKey(x => x.ManualDebtId).IsRequired(false).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Product>().WithMany().HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Shift>().WithMany().HasForeignKey(x => x.ShiftId).IsRequired(false).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.CreatedById).OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(x => new { x.StaffUserId, x.TakenAt });
        builder.HasIndex(x => x.ManualDebtId).HasDatabaseName("IX_StaffConsumptions_ManualDebtId");
        builder.HasIndex(x => x.ReversalOfId).IsUnique().HasFilter("[ReversalOfId] IS NOT NULL");
        builder.HasIndex(x => x.IdempotencyKey).IsUnique().HasFilter("[IdempotencyKey] IS NOT NULL").HasDatabaseName("UX_StaffConsumptions_IdempotencyKey");
    }
}
