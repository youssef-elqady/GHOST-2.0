using GHOST.Domain.Entities;
using GHOST.Infrastructure.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace GHOST.Infrastructure.Persistence.Configurations;

public sealed class ManualDebtConfiguration : IEntityTypeConfiguration<ManualDebt>
{
    public void Configure(EntityTypeBuilder<ManualDebt> builder)
    {
        builder.ToTable("ManualDebts", table =>
        {
            table.HasCheckConstraint("CK_ManualDebts_Amount", "[Amount] > 0");
            table.HasCheckConstraint("CK_ManualDebts_Settled", "[SettledAmount] >= 0 AND [SettledAmount] <= [Amount]");
        });

        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.DebtorName).IsRequired().HasMaxLength(ManualDebt.MaxNameLength);
        builder.Property(x => x.Amount).IsRequired().HasColumnType("decimal(18,2)");
        builder.Property(x => x.SettledAmount).IsRequired().HasColumnType("decimal(18,2)");
        builder.Property(x => x.Reason).IsRequired().HasMaxLength(ManualDebt.MaxReasonLength);
        builder.Property(x => x.Status).IsRequired();
        builder.Property(x => x.IdempotencyKey).HasMaxLength(ManualDebt.MaxKeyLength);
        builder.Property(x => x.CreatedAt).IsRequired();
        builder.Property(x => x.UpdatedAt);
        builder.Ignore(x => x.Remaining);

        builder.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.RecordedById).OnDelete(DeleteBehavior.Restrict);
        builder.HasMany(x => x.Settlements).WithOne().HasForeignKey(s => s.DebtId).OnDelete(DeleteBehavior.Restrict);
        // One key, one debt: the same entry sent twice lands on the row it already made (owner's review, 4 Dec 2026).
        builder.HasIndex(x => x.IdempotencyKey).IsUnique().HasFilter("[IdempotencyKey] IS NOT NULL")
            .HasDatabaseName("UX_ManualDebts_IdempotencyKey");
        builder.Navigation(x => x.Settlements).UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}

public sealed class ManualDebtSettlementConfiguration : IEntityTypeConfiguration<ManualDebtSettlement>
{
    public void Configure(EntityTypeBuilder<ManualDebtSettlement> builder)
    {
        builder.ToTable("ManualDebtSettlements", table =>
        {
            table.HasCheckConstraint("CK_ManualDebtSettlements_Amount", "[Amount] > 0");
            // The money came in through a shift's drawer or through the treasury, never both and never neither.
            table.HasCheckConstraint(
                "CK_ManualDebtSettlements_Source",
                "([ShiftId] IS NOT NULL AND [CashInId] IS NULL) OR ([ShiftId] IS NULL AND [CashInId] IS NOT NULL)");
        });

        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.Amount).IsRequired().HasColumnType("decimal(18,2)");
        builder.Property(x => x.Note).HasMaxLength(ManualDebtSettlement.MaxNoteLength);
        builder.Property(x => x.IdempotencyKey).HasMaxLength(64);
        builder.Property(x => x.CreatedAt).IsRequired();

        builder.HasOne<Shift>().WithMany().HasForeignKey(x => x.ShiftId).IsRequired(false).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<TreasuryCashIn>().WithMany().HasForeignKey(x => x.CashInId).IsRequired(false).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(x => x.DebtId).HasDatabaseName("IX_ManualDebtSettlements_DebtId");
        builder.HasIndex(x => x.CashInId).HasDatabaseName("IX_ManualDebtSettlements_CashInId");
        builder.HasIndex(x => x.IdempotencyKey).IsUnique().HasFilter("[IdempotencyKey] IS NOT NULL")
            .HasDatabaseName("UX_ManualDebtSettlements_IdempotencyKey");
    }
}
