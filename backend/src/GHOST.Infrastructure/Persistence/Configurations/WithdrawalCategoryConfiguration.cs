using GHOST.Domain.Entities;
using GHOST.Infrastructure.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace GHOST.Infrastructure.Persistence.Configurations;

public sealed class WithdrawalCategoryConfiguration : IEntityTypeConfiguration<WithdrawalCategoryDefinition>
{
    public void Configure(EntityTypeBuilder<WithdrawalCategoryDefinition> builder)
    {
        builder.ToTable("WithdrawalCategories");

        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.Name).IsRequired().HasMaxLength(WithdrawalCategoryDefinition.MaxNameLength);
        builder.Property(x => x.IsActive).IsRequired().HasDefaultValue(true);
        builder.Property(x => x.CreatedAt).IsRequired();

        builder.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.CreatedById).OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(x => x.Name).IsUnique().HasDatabaseName("UX_WithdrawalCategories_Name");
    }
}
