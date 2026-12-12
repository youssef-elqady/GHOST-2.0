using GHOST.Domain.Entities;
using GHOST.Infrastructure.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace GHOST.Infrastructure.Persistence.Configurations;

public sealed class TreasuryCashInConfiguration : IEntityTypeConfiguration<TreasuryCashIn>
{
    public void Configure(EntityTypeBuilder<TreasuryCashIn> builder)
    {
        builder.ToTable("TreasuryCashIns", table =>
        {
            table.HasCheckConstraint("CK_TreasuryCashIns_Amount", "[Amount] > 0");
            // The owner's list (11 Dec 2026): a debt collected, or a refund. Nothing else enters the treasury.
            table.HasCheckConstraint("CK_TreasuryCashIns_Purpose", "[Purpose] IN (1, 2, 3)");
            // What the money is attached to is both parts or neither, never half a link.
            table.HasCheckConstraint(
                "CK_TreasuryCashIns_Source",
                "([SourceType] IS NULL AND [SourceId] IS NULL) OR ([SourceType] IS NOT NULL AND [SourceId] IS NOT NULL)");
        });

        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.Amount).IsRequired().HasColumnType("decimal(18,2)");
        builder.Property(x => x.Purpose).IsRequired();
        builder.Property(x => x.SourceType).HasMaxLength(TreasuryCashIn.MaxSourceTypeLength);
        builder.Property(x => x.IdempotencyKey).HasMaxLength(TreasuryCashIn.MaxKeyLength);
        builder.Property(x => x.CreatedAt).IsRequired();
        builder.Property(x => x.UpdatedAt);
        builder.Ignore(x => x.SignedAmount);
        builder.Ignore(x => x.IsOutflow);

        builder.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.EnteredById).OnDelete(DeleteBehavior.Restrict);

        // One key, one movement: the same entry sent twice lands on the row it already made.
        builder.HasIndex(x => x.IdempotencyKey).IsUnique().HasFilter("[IdempotencyKey] IS NOT NULL")
            .HasDatabaseName("UX_TreasuryCashIns_IdempotencyKey");
        builder.HasIndex(x => x.CreatedAt).HasDatabaseName("IX_TreasuryCashIns_CreatedAt");
        builder.HasIndex(x => new { x.SourceType, x.SourceId }).HasDatabaseName("IX_TreasuryCashIns_Source");
    }
}
