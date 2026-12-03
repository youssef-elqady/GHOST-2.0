using GHOST.Domain.Common;
using GHOST.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace GHOST.Infrastructure.Persistence.Configurations;

public sealed class ProductCategoryConfiguration : IEntityTypeConfiguration<ProductCategory>
{
    private static readonly DateTimeOffset SeedTime = new(2026, 12, 2, 0, 0, 0, TimeSpan.Zero);

    public void Configure(EntityTypeBuilder<ProductCategory> builder)
    {
        builder.ToTable("ProductCategories", table => table.HasCheckConstraint("CK_ProductCategories_Name", "LEN(LTRIM(RTRIM([Name]))) > 0"));
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.Name).IsRequired().HasMaxLength(ProductCategory.MaxNameLength);
        builder.Property(x => x.NormalizedName).IsRequired().HasMaxLength(ProductCategory.MaxNameLength);
        builder.Property(x => x.IconKey).IsRequired().HasMaxLength(30);
        builder.Property(x => x.BuiltInKey).HasMaxLength(20);
        builder.Property(x => x.PrepSteps).HasMaxLength(ProductCategory.MaxPrepStepsLength);
        builder.Property(x => x.CreatedAt).HasColumnType("datetimeoffset(7)");
        builder.Property(x => x.UpdatedAt).HasColumnType("datetimeoffset(7)");
        builder.HasIndex(x => x.NormalizedName).IsUnique().HasDatabaseName("UX_ProductCategories_NormalizedName");
        builder.HasIndex(x => x.BuiltInKey).IsUnique().HasFilter("[BuiltInKey] IS NOT NULL").HasDatabaseName("UX_ProductCategories_BuiltInKey");

        // The ten POS tiles the owner chose on 2 Dec 2026. They are tool defaults, not business data: no existing row is changed.
        builder.HasData(
            new { Id = Guid.Parse("c4d298bf-a1ca-5188-83db-2f1466ffac39"), Name = "فريش", NormalizedName = NameNormalizer.Fold("فريش"), IconKey = "citrus", SortOrder = 1, IsHidden = false, BuiltInKey = "fresh", CreatedAt = SeedTime },
            new { Id = Guid.Parse("779d9397-945a-5e0b-9650-8a2128bb3d57"), Name = "سموزي", NormalizedName = NameNormalizer.Fold("سموزي"), IconKey = "blend", SortOrder = 2, IsHidden = false, BuiltInKey = "smoothie", CreatedAt = SeedTime },
            new { Id = Guid.Parse("9d154c2a-9f78-5a9f-b1a6-4355ee832857"), Name = "موهيتو", NormalizedName = NameNormalizer.Fold("موهيتو"), IconKey = "martini", SortOrder = 3, IsHidden = false, BuiltInKey = "mojito", CreatedAt = SeedTime },
            new { Id = Guid.Parse("2352130f-62a5-57a2-bd47-bc20c3d992a2"), Name = "ميلك شيك", NormalizedName = NameNormalizer.Fold("ميلك شيك"), IconKey = "ice-cream", SortOrder = 4, IsHidden = false, BuiltInKey = "shake", CreatedAt = SeedTime },
            new { Id = Guid.Parse("6e7cb8ec-7a95-5810-8806-cc9d8e278a1e"), Name = "مشروبات باردة", NormalizedName = NameNormalizer.Fold("مشروبات باردة"), IconKey = "snowflake", SortOrder = 5, IsHidden = false, BuiltInKey = "cold", CreatedAt = SeedTime },
            new { Id = Guid.Parse("97a6c651-2c91-5a0f-90ef-5d81f45f2ecd"), Name = "مشروبات ساخنة", NormalizedName = NameNormalizer.Fold("مشروبات ساخنة"), IconKey = "coffee", SortOrder = 6, IsHidden = false, BuiltInKey = "hot", CreatedAt = SeedTime },
            new { Id = Guid.Parse("69e7dea3-fc5f-55a4-bbe0-0cfdfa279276"), Name = "مشروبات جاهزة", NormalizedName = NameNormalizer.Fold("مشروبات جاهزة"), IconKey = "cup-soda", SortOrder = 7, IsHidden = false, BuiltInKey = "ready", CreatedAt = SeedTime },
            new { Id = Guid.Parse("60c7c767-1999-5db7-b9d9-67116d369387"), Name = "حلويات", NormalizedName = NameNormalizer.Fold("حلويات"), IconKey = "cake", SortOrder = 8, IsHidden = false, BuiltInKey = "sweets", CreatedAt = SeedTime },
            new { Id = Guid.Parse("9af60638-3be9-55ca-9522-1b19f93c70b7"), Name = "سناكس", NormalizedName = NameNormalizer.Fold("سناكس"), IconKey = "cookie", SortOrder = 9, IsHidden = false, BuiltInKey = "snacks", CreatedAt = SeedTime },
            new { Id = Guid.Parse("1230db8d-3435-516d-84dc-1a29c43ebf36"), Name = "إضافات", NormalizedName = NameNormalizer.Fold("إضافات"), IconKey = "plus", SortOrder = 10, IsHidden = false, BuiltInKey = "extras", CreatedAt = SeedTime });
    }
}
