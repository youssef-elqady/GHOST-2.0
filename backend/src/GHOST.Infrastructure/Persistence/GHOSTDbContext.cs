using GHOST.Domain.Entities;
using GHOST.Infrastructure.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace GHOST.Infrastructure.Persistence;

public sealed class GHOSTDbContext
    : IdentityDbContext<ApplicationUser, IdentityRole<Guid>, Guid>
{
    public DbSet<Device> Devices => Set<Device>();
    public DbSet<Customer> Customers => Set<Customer>();
    public DbSet<ProductCategory> ProductCategories => Set<ProductCategory>();
    public DbSet<RecipeLine> RecipeLines => Set<RecipeLine>();
    public DbSet<Worker> Workers => Set<Worker>();
    public DbSet<WorkerWage> WorkerWages => Set<WorkerWage>();
    public DbSet<WorkerMonthDays> WorkerMonthDays => Set<WorkerMonthDays>();
    public DbSet<WorkerDayRate> WorkerDayRates => Set<WorkerDayRate>();
    public DbSet<WorkerAttendance> WorkerAttendance => Set<WorkerAttendance>();
    public DbSet<WorkerWithdrawal> WorkerWithdrawals => Set<WorkerWithdrawal>();
    public DbSet<DeviceRate> DeviceRates => Set<DeviceRate>();
    public DbSet<BusinessDay> BusinessDays => Set<BusinessDay>();
    public DbSet<Shift> Shifts => Set<Shift>();
    public DbSet<Session> Sessions => Set<Session>();
    public DbSet<SessionSegment> SessionSegments => Set<SessionSegment>();
    public DbSet<SessionPause> SessionPauses => Set<SessionPause>();
    public DbSet<SessionItem> SessionItems => Set<SessionItem>();
    public DbSet<ProductImage> ProductImages => Set<ProductImage>();
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();
    public DbSet<CashTransaction> CashTransactions => Set<CashTransaction>();
    public DbSet<WithdrawalCategoryDefinition> WithdrawalCategories => Set<WithdrawalCategoryDefinition>();
    public DbSet<ShiftHandover> ShiftHandovers => Set<ShiftHandover>();
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();
    public DbSet<Product> Products => Set<Product>();
    public DbSet<Stocktake> Stocktakes => Set<Stocktake>();
    public DbSet<Sale> Sales => Set<Sale>();
    public DbSet<StockReceipt> StockReceipts => Set<StockReceipt>();
    public DbSet<SupplierPayment> SupplierPayments => Set<SupplierPayment>();
    public DbSet<DebtPayment> DebtPayments => Set<DebtPayment>();
    public DbSet<ExpenseEntry> ExpenseEntries => Set<ExpenseEntry>();
    public DbSet<AdminPayable> AdminPayables => Set<AdminPayable>();
    public DbSet<AdminPayableSettlement> AdminPayableSettlements => Set<AdminPayableSettlement>();
    public DbSet<StaffSalaryTerm> StaffSalaryTerms => Set<StaffSalaryTerm>();
    public DbSet<StaffSalaryMonth> StaffSalaryMonths => Set<StaffSalaryMonth>();
    public DbSet<StaffConsumption> StaffConsumptions => Set<StaffConsumption>();
    public DbSet<StaffTask> StaffTasks => Set<StaffTask>();
    public DbSet<StockMovement> StockMovements => Set<StockMovement>();
    public DbSet<ProductPriceHistory> ProductPriceHistory => Set<ProductPriceHistory>();
    public DbSet<SystemSetting> SystemSettings => Set<SystemSetting>();
    public DbSet<BackupRecord> BackupRecords => Set<BackupRecord>();
    public DbSet<SystemHeartbeat> SystemHeartbeats => Set<SystemHeartbeat>();

    public GHOSTDbContext(DbContextOptions<GHOSTDbContext> options) : base(options)
    {
        ChangeTracker.Tracked += TreatNewDiscoveredEntityAsAdded;
    }

    /// <summary>
    /// The treasury pool lock the operation in flight on this context holds, if any. One context is one operation, so
    /// the lock lives here: the outermost money path takes it and commits it, and everything that path calls joins it
    /// instead of opening a second transaction. Null when no money path is running on this context.
    /// </summary>
    internal TreasuryPoolGuardState? TreasuryPoolGuard { get; set; }

    /// <summary>
    /// Our entities set their Guid key in the constructor. For an entity whose key is generated on add, EF reads a
    /// non-empty key on an entity it discovers through a tracked parent (a new pause, segment or shift added to a loaded
    /// session or business day) as an existing row, and sends UPDATE, which affects 0 rows. An entity that EF starts
    /// tracking because of that discovery (not loaded from a query, not explicitly attached) and that is marked Modified
    /// cannot be an existing row we loaded, so it is a new row. Entities loaded from a query (FromQuery) and entities
    /// the code marks explicitly are not touched. Nothing is hidden: a real conflict still throws at save.
    /// </summary>
    private void TreatNewDiscoveredEntityAsAdded(object? sender, Microsoft.EntityFrameworkCore.ChangeTracking.EntityTrackedEventArgs e)
    {
        if (!e.FromQuery
            && e.Entry.State == EntityState.Modified
            && e.Entry.Entity is GHOST.Domain.Common.BaseEntity)
        {
            e.Entry.State = EntityState.Added;
        }
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.HasSequence<long>("InvoiceNumbers").StartsAt(1).IncrementsBy(1);
        modelBuilder.HasSequence<long>("InternalBarcodes").StartsAt(1).IncrementsBy(1);

        // Keep Identity's standard schema and indexes, but use the business
        // table names documented in the GHOST SRS.
        modelBuilder.Entity<ApplicationUser>().ToTable("Users");
        modelBuilder.Entity<IdentityRole<Guid>>().ToTable("Roles");
        modelBuilder.Entity<IdentityUserRole<Guid>>().ToTable("UserRoles");
        modelBuilder.Entity<IdentityUserClaim<Guid>>().ToTable("UserClaims");
        modelBuilder.Entity<IdentityUserLogin<Guid>>().ToTable("UserLogins");
        modelBuilder.Entity<IdentityRoleClaim<Guid>>().ToTable("RoleClaims");
        modelBuilder.Entity<IdentityUserToken<Guid>>().ToTable("UserTokens");

        // Keep Identity's composite string keys below SQL Server's 900-byte index limit.
        // Configure these explicitly because EF design-time model creation may not have
        // the IdentityOptions service provider available.
        modelBuilder.Entity<IdentityUserLogin<Guid>>(entity =>
        {
            entity.Property(login => login.LoginProvider).HasMaxLength(128);
            entity.Property(login => login.ProviderKey).HasMaxLength(128);
        });

        modelBuilder.Entity<IdentityUserToken<Guid>>(entity =>
        {
            entity.Property(token => token.LoginProvider).HasMaxLength(128);
            entity.Property(token => token.Name).HasMaxLength(128);
        });

        modelBuilder.Entity<ApplicationUser>(entity =>
        {
            entity.Property(user => user.FullName)
                .HasMaxLength(150)
                .IsRequired();

            entity.Property(user => user.WelcomeName)
                .HasMaxLength(60);

            entity.Property(user => user.IsActive)
                .IsRequired();

            entity.Property(user => user.MustChangePassword)
                .IsRequired();

            entity.Property(user => user.CreatedAt)
                .IsRequired();

            entity.Property(user => user.CreatedByAdminId);
        });

        modelBuilder.ApplyConfigurationsFromAssembly(typeof(GHOSTDbContext).Assembly);
    }
}