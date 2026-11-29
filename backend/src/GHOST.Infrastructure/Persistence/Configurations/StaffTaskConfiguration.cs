using GHOST.Domain.Entities;
using GHOST.Infrastructure.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace GHOST.Infrastructure.Persistence.Configurations;

public sealed class StaffTaskConfiguration : IEntityTypeConfiguration<StaffTask>
{
    public void Configure(EntityTypeBuilder<StaffTask> builder)
    {
        builder.ToTable("StaffTasks");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.Title).HasMaxLength(StaffTask.MaxTitleLength).IsRequired();
        builder.Property(x => x.Details).HasMaxLength(StaffTask.MaxDetailsLength);
        builder.Property(x => x.DoneNote).HasMaxLength(StaffTask.MaxNoteLength);
        builder.Property(x => x.Status).HasConversion<int>();

        builder.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.AssignedToId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.CreatedById).OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(x => new { x.AssignedToId, x.Status });
    }
}
