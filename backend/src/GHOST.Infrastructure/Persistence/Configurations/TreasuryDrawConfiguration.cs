using GHOST.Domain.Entities;
using GHOST.Infrastructure.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace GHOST.Infrastructure.Persistence.Configurations;

public sealed class TreasuryDrawConfiguration : IEntityTypeConfiguration<TreasuryDraw>
{
    public void Configure(EntityTypeBuilder<TreasuryDraw> builder)
    {
        builder.ToTable("TreasuryDraws", table =>
            table.HasCheckConstraint("CK_TreasuryDraws_Amount", "[Amount] > 0"));

        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.Amount).IsRequired().HasColumnType("decimal(18,2)");
        builder.Property(x => x.Reason).IsRequired().HasMaxLength(TreasuryDraw.MaxReasonLength);
        builder.Property(x => x.IdempotencyKey).HasMaxLength(64);
        builder.Property(x => x.CreatedAt).IsRequired();
        builder.Property(x => x.UpdatedAt);

        builder.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.CollectedById).OnDelete(DeleteBehavior.Restrict);

        builder.HasMany(x => x.Parts).WithOne().HasForeignKey(p => p.DrawId).OnDelete(DeleteBehavior.Restrict);
        builder.Navigation(x => x.Parts).UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.HasIndex(x => x.IdempotencyKey).IsUnique().HasFilter("[IdempotencyKey] IS NOT NULL")
            .HasDatabaseName("UX_TreasuryDraws_IdempotencyKey");
    }
}

public sealed class TreasuryDrawPartConfiguration : IEntityTypeConfiguration<TreasuryDrawPart>
{
    public void Configure(EntityTypeBuilder<TreasuryDrawPart> builder)
    {
        builder.ToTable("TreasuryDrawParts", table =>
        {
            table.HasCheckConstraint("CK_TreasuryDrawParts_Amount", "[Amount] > 0");
            // One source only: a shift's cash, or money that came into the treasury outside any drawer (11 Dec 2026).
            table.HasCheckConstraint(
                "CK_TreasuryDrawParts_Source",
                "([ShiftId] IS NOT NULL AND [CashInId] IS NULL) OR ([ShiftId] IS NULL AND [CashInId] IS NOT NULL)");
        });

        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.Amount).IsRequired().HasColumnType("decimal(18,2)");
        builder.HasOne<Shift>().WithMany().HasForeignKey(x => x.ShiftId).IsRequired(false).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<TreasuryCashIn>().WithMany().HasForeignKey(x => x.CashInId).IsRequired(false).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(x => x.ShiftId).HasDatabaseName("IX_TreasuryDrawParts_ShiftId");
        builder.HasIndex(x => x.CashInId).HasDatabaseName("IX_TreasuryDrawParts_CashInId");
    }
}
