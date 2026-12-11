using GHOST.Domain.Entities;
using GHOST.Infrastructure.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace GHOST.Infrastructure.Persistence.Configurations;

public sealed class AdminPayableConfiguration : IEntityTypeConfiguration<AdminPayable>
{
    public void Configure(EntityTypeBuilder<AdminPayable> builder)
    {
        builder.ToTable("AdminPayables", table =>
        {
            table.HasCheckConstraint("CK_AdminPayables_Amount", "[Amount] > 0");
            // The guard the owner asked for: a repayment can never take the settled figure past the amount, not even
            // when two screens save at the same instant.
            table.HasCheckConstraint("CK_AdminPayables_Settled", "[SettledAmount] >= 0 AND [SettledAmount] <= [Amount]");
        });

        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.Amount).IsRequired().HasColumnType("decimal(18,2)");
        builder.Property(x => x.SettledAmount).IsRequired().HasColumnType("decimal(18,2)");
        builder.Property(x => x.Reason).IsRequired().HasMaxLength(AdminPayable.MaxReasonLength);
        builder.Property(x => x.IncurredAt).IsRequired();
        builder.Property(x => x.IdempotencyKey).HasMaxLength(AdminPayable.MaxKeyLength);
        builder.Property(x => x.CreatedAt).IsRequired();
        builder.Property(x => x.UpdatedAt);
        builder.Property<byte[]>("RowVersion").IsRowVersion();
        builder.Ignore(x => x.Remaining);
        builder.Ignore(x => x.IsSettled);

        builder.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.CreatedById).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<ExpenseEntry>().WithMany().HasForeignKey(x => x.ExpenseEntryId).IsRequired(false).OnDelete(DeleteBehavior.Restrict);

        builder.HasMany(x => x.Settlements).WithOne().HasForeignKey(s => s.PayableId).OnDelete(DeleteBehavior.Restrict);
        builder.Navigation(x => x.Settlements).UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.HasIndex(x => x.IncurredAt);
        builder.HasIndex(x => x.CreatedById);
        // One expense makes one payable: a retry cannot owe him the same money twice.
        builder.HasIndex(x => x.ExpenseEntryId).IsUnique().HasFilter("[ExpenseEntryId] IS NOT NULL")
            .HasDatabaseName("UX_AdminPayables_ExpenseEntryId");
        builder.HasIndex(x => x.IdempotencyKey).IsUnique().HasFilter("[IdempotencyKey] IS NOT NULL")
            .HasDatabaseName("UX_AdminPayables_IdempotencyKey");
    }
}

public sealed class AdminPayableSettlementConfiguration : IEntityTypeConfiguration<AdminPayableSettlement>
{
    public void Configure(EntityTypeBuilder<AdminPayableSettlement> builder)
    {
        builder.ToTable("AdminPayableSettlements", table =>
        {
            table.HasCheckConstraint("CK_AdminPayableSettlements_Amount", "[Amount] > 0");
            // A repayment always names its cash: the drawer movement while a shift was open, or the treasury draw after
            // hours. One of the two, never both and never neither.
            table.HasCheckConstraint(
                "CK_AdminPayableSettlements_Cash",
                "([CashTransactionId] IS NOT NULL AND [DrawId] IS NULL) OR ([CashTransactionId] IS NULL AND [DrawId] IS NOT NULL)");
        });

        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.Amount).IsRequired().HasColumnType("decimal(18,2)");
        builder.Property(x => x.PaidAt).IsRequired();
        builder.Property(x => x.IdempotencyKey).HasMaxLength(AdminPayableSettlement.MaxKeyLength);

        builder.HasOne<CashTransaction>().WithMany().HasForeignKey(x => x.CashTransactionId).IsRequired(false).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<TreasuryDraw>().WithMany().HasForeignKey(x => x.DrawId).IsRequired(false).OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(x => x.PayableId).HasDatabaseName("IX_AdminPayableSettlements_PayableId");
        builder.HasIndex(x => x.IdempotencyKey).IsUnique().HasFilter("[IdempotencyKey] IS NOT NULL")
            .HasDatabaseName("UX_AdminPayableSettlements_IdempotencyKey");
    }
}
