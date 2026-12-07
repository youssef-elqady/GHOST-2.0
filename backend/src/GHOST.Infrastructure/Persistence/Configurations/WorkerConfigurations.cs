using GHOST.Domain.Entities;
using GHOST.Infrastructure.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace GHOST.Infrastructure.Persistence.Configurations;

public sealed class WorkerConfiguration : IEntityTypeConfiguration<Worker>
{
    public void Configure(EntityTypeBuilder<Worker> builder)
    {
        builder.ToTable("Workers", table => table.HasCheckConstraint("CK_Workers_Name", "LEN(LTRIM(RTRIM([Name]))) > 0"));
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.Name).IsRequired().HasMaxLength(Worker.MaxNameLength);
        builder.Property(x => x.NormalizedName).IsRequired().HasMaxLength(Worker.MaxNameLength);
        builder.Property(x => x.IsActive).HasDefaultValue(true);
        builder.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.CreatedById).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.LinkedUserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(x => x.LinkedUserId).IsUnique().HasFilter("[LinkedUserId] IS NOT NULL").HasDatabaseName("UX_Workers_LinkedUserId");
        builder.HasIndex(x => x.NormalizedName).IsUnique().HasDatabaseName("UX_Workers_NormalizedName");
    }
}

public sealed class WorkerWageConfiguration : IEntityTypeConfiguration<WorkerWage>
{
    public void Configure(EntityTypeBuilder<WorkerWage> builder)
    {
        builder.ToTable("WorkerWages", table => table.HasCheckConstraint("CK_WorkerWages_Wage", "[MonthlySalary] >= 0"));
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.MonthlySalary).HasColumnType("decimal(18,2)");
        builder.Property(x => x.EffectiveFrom).HasColumnType("date");
        builder.HasOne<Worker>().WithMany().HasForeignKey(x => x.WorkerId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.CreatedById).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(x => new { x.WorkerId, x.EffectiveFrom }).IsUnique().HasDatabaseName("UX_WorkerWages_Worker_From");
    }
}

public sealed class WorkerDayRateConfiguration : IEntityTypeConfiguration<WorkerDayRate>
{
    public void Configure(EntityTypeBuilder<WorkerDayRate> builder)
    {
        builder.ToTable("WorkerDayRates", table =>
        {
            table.HasCheckConstraint("CK_WorkerDayRates_Rate", "[DailyRate] > 0");
            table.HasCheckConstraint("CK_WorkerDayRates_End", "[EndsOn] IS NULL OR [EndsOn] >= [EffectiveFrom]");
        });
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.DailyRate).HasColumnType("decimal(18,2)");
        builder.Property(x => x.EffectiveFrom).HasColumnType("date");
        // Nullable on purpose: every row written before this keeps null, which means "still in force", so the column adds
        // without touching a single existing rate, salary row or closed period.
        builder.Property(x => x.EndsOn).HasColumnType("date");
        builder.HasOne<Worker>().WithMany().HasForeignKey(x => x.WorkerId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.CreatedById).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(x => new { x.WorkerId, x.EffectiveFrom }).IsUnique().HasDatabaseName("UX_WorkerDayRates_Worker_From");
    }
}

public sealed class WorkerAttendanceConfiguration : IEntityTypeConfiguration<WorkerAttendance>
{
    public void Configure(EntityTypeBuilder<WorkerAttendance> builder)
    {
        builder.ToTable("WorkerAttendance", table => table.HasCheckConstraint("CK_WorkerAttendance_Status", "[Status] IN (1, 2)"));
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.Day).HasColumnType("date");
        builder.HasOne<Worker>().WithMany().HasForeignKey(x => x.WorkerId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.RecordedById).OnDelete(DeleteBehavior.Restrict);
        // One shift records one day per person (owner, 4 Dec 2026). The index is filtered because a correction made with no
        // shift open leaves the row unbound, and those rows must not collide with each other.
        builder.HasOne<Shift>().WithMany().HasForeignKey(x => x.ShiftId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(x => new { x.WorkerId, x.ShiftId }).IsUnique().HasFilter("[ShiftId] IS NOT NULL").HasDatabaseName("UX_WorkerAttendance_Worker_Shift");
        builder.HasIndex(x => new { x.WorkerId, x.Day }).IsUnique().HasDatabaseName("UX_WorkerAttendance_Worker_Day");
        builder.HasIndex(x => x.Day).HasDatabaseName("IX_WorkerAttendance_Day");
    }
}

public sealed class WorkerMonthDaysConfiguration : IEntityTypeConfiguration<WorkerMonthDays>
{
    public void Configure(EntityTypeBuilder<WorkerMonthDays> builder)
    {
        builder.ToTable("WorkerMonthDays", table => table.HasCheckConstraint("CK_WorkerMonthDays_Days", "[DaysWorked] >= 0 AND [DaysWorked] <= 31"));
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.Month).HasColumnType("date");
        builder.Property(x => x.DaysWorked).HasColumnType("decimal(4,1)");
        builder.HasOne<Worker>().WithMany().HasForeignKey(x => x.WorkerId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.UpdatedById).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(x => new { x.WorkerId, x.Month }).IsUnique().HasDatabaseName("UX_WorkerMonthDays_Worker_Month");
    }
}

public sealed class WorkerWithdrawalConfiguration : IEntityTypeConfiguration<WorkerWithdrawal>
{
    public void Configure(EntityTypeBuilder<WorkerWithdrawal> builder)
    {
        builder.ToTable("WorkerWithdrawals", table => table.HasCheckConstraint("CK_WorkerWithdrawals_Amount", "[Amount] > 0"));
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.Amount).HasColumnType("decimal(18,2)");
        builder.Property(x => x.Note).HasMaxLength(WorkerWithdrawal.MaxNoteLength);
        builder.Property(x => x.IdempotencyKey).HasMaxLength(WorkerWithdrawal.MaxIdempotencyKeyLength);
        builder.Property(x => x.Reason).HasMaxLength(WorkerWithdrawal.MaxNoteLength);
        builder.HasOne<Worker>().WithMany().HasForeignKey(x => x.WorkerId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Shift>().WithMany().HasForeignKey(x => x.ShiftId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<CashTransaction>().WithMany().HasForeignKey(x => x.CashTransactionId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<WorkerWithdrawal>().WithMany().HasForeignKey(x => x.ReversalOfId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.CreatedById).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(x => new { x.WorkerId, x.CreatedAt }).HasDatabaseName("IX_WorkerWithdrawals_Worker_CreatedAt");
        builder.HasIndex(x => x.CashTransactionId).IsUnique().HasDatabaseName("UX_WorkerWithdrawals_Cash");
        builder.HasIndex(x => new { x.CreatedById, x.IdempotencyKey }).IsUnique().HasFilter("[IdempotencyKey] IS NOT NULL").HasDatabaseName("UX_WorkerWithdrawals_Key");
        builder.HasIndex(x => x.ReversalOfId).IsUnique().HasFilter("[ReversalOfId] IS NOT NULL").HasDatabaseName("UX_WorkerWithdrawals_Reversal");
    }
}
