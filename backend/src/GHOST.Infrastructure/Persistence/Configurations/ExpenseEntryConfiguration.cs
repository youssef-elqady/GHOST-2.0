using GHOST.Domain.Entities;
using GHOST.Infrastructure.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace GHOST.Infrastructure.Persistence.Configurations;

public sealed class ExpenseEntryConfiguration : IEntityTypeConfiguration<ExpenseEntry>
{
    public void Configure(EntityTypeBuilder<ExpenseEntry> builder)
    {
        builder.ToTable("ExpenseEntries", table =>
        {
            table.HasCheckConstraint("CK_ExpenseEntries_Amount", "[Amount] > 0");
            table.HasCheckConstraint("CK_ExpenseEntries_Source", "[Source] IN (1, 2, 3)");
            table.HasCheckConstraint("CK_ExpenseEntries_CoveredMonths", "[CoveredMonths] BETWEEN 1 AND 36");
        });

        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.Category).HasMaxLength(ExpenseEntry.MaxCategoryLength).IsRequired();
        builder.Property(x => x.Amount).HasColumnType("decimal(18,2)");
        builder.Property(x => x.Note).HasMaxLength(ExpenseEntry.MaxNoteLength);
        builder.Property(x => x.CoveredMonths).HasDefaultValue(1);
        builder.Property(x => x.IdempotencyKey).HasMaxLength(ExpenseEntry.MaxIdempotencyKeyLength);

        builder.HasOne<Shift>().WithMany().HasForeignKey(x => x.ShiftId).IsRequired(false).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<CashTransaction>().WithMany().HasForeignKey(x => x.CashTransactionId).IsRequired(false).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.StaffUserId).IsRequired(false).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.CreatedById).OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(x => x.PaidAt);
        builder.HasIndex(x => new { x.StaffUserId, x.PaidAt });
        // The salary month a payment settles, so the month's row is found without walking the year (owner, 12 Dec 2026).
        builder.HasIndex(x => new { x.StaffUserId, x.SalaryMonth })
            .HasFilter("[SalaryMonth] IS NOT NULL")
            .HasDatabaseName("IX_ExpenseEntries_StaffUserId_SalaryMonth");
        builder.HasIndex(x => new { x.CreatedById, x.IdempotencyKey }).IsUnique().HasFilter("[IdempotencyKey] IS NOT NULL");
        builder.HasIndex(x => x.ReversalOfId).IsUnique().HasFilter("[ReversalOfId] IS NOT NULL");
    }
}
