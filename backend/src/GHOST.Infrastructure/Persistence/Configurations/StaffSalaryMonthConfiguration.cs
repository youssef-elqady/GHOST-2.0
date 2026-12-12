using GHOST.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace GHOST.Infrastructure.Persistence.Configurations;

/// <summary>One approved amount per staff member per month. Additive table: nothing else points at it.</summary>
public sealed class StaffSalaryMonthConfiguration : IEntityTypeConfiguration<StaffSalaryMonth>
{
    public void Configure(EntityTypeBuilder<StaffSalaryMonth> builder)
    {
        builder.ToTable("StaffSalaryMonths", table =>
        {
            table.HasCheckConstraint("CK_StaffSalaryMonths_Amount", "[ApprovedAmount] >= 0");
            table.HasCheckConstraint("CK_StaffSalaryMonths_Month", "DAY([Month]) = 1");
        });

        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.ApprovedAmount).HasColumnType("decimal(18,2)");

        builder.HasOne<GHOST.Infrastructure.Identity.ApplicationUser>().WithMany()
            .HasForeignKey(x => x.StaffUserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<GHOST.Infrastructure.Identity.ApplicationUser>().WithMany()
            .HasForeignKey(x => x.CreatedById).OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(x => new { x.StaffUserId, x.Month })
            .IsUnique()
            .HasDatabaseName("UX_StaffSalaryMonths_StaffUserId_Month");
    }
}
