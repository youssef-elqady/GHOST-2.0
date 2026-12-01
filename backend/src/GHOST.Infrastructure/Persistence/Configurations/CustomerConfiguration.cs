using GHOST.Domain.Entities;
using GHOST.Infrastructure.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace GHOST.Infrastructure.Persistence.Configurations;

public sealed class CustomerConfiguration : IEntityTypeConfiguration<Customer>
{
    public void Configure(EntityTypeBuilder<Customer> builder)
    {
        builder.ToTable("Customers", table => table.HasCheckConstraint("CK_Customers_Name", "LEN(LTRIM(RTRIM([Name]))) > 0"));
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.Name).IsRequired().HasMaxLength(Customer.MaxNameLength);
        builder.Property(x => x.NormalizedName).IsRequired().HasMaxLength(Customer.MaxNameLength);
        builder.Property(x => x.Phone).HasMaxLength(Customer.MaxPhoneLength);
        builder.Property(x => x.IsActive).HasDefaultValue(true);
        builder.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.CreatedById).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(x => x.NormalizedName).IsUnique().HasDatabaseName("UX_Customers_NormalizedName");
    }
}
