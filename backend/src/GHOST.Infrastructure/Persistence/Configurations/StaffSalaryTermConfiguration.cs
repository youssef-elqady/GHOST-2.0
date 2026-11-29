using GHOST.Domain.Entities;
using GHOST.Infrastructure.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace GHOST.Infrastructure.Persistence.Configurations;

public sealed class StaffSalaryTermConfiguration : IEntityTypeConfiguration<StaffSalaryTerm>
{
    public void Configure(EntityTypeBuilder<StaffSalaryTerm> builder)
    {
        builder.ToTable("StaffSalaryTerms", table =>
        {
            table.HasCheckConstraint("CK_StaffSalaryTerms_Amount", "[MonthlyAmount] >= 0");
        });

        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.MonthlyAmount).HasColumnType("decimal(18,2)");

        builder.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.StaffUserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.CreatedById).OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(x => new { x.StaffUserId, x.EffectiveFrom });
    }
}
