using GHOST.Application.Expenses;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Infrastructure.Identity;
using GHOST.Infrastructure.Persistence;
using GHOST.Infrastructure.Persistence.Repositories;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace GHOST.Tests.Expenses;

/// <summary>
/// The payroll policy the owner wrote on 12 Dec 2026: the admin sets the paid amount freely, the system warns when it is
/// more than what is left of the approved amount, and only his confirmation records it. A payment past the approved
/// amount is an ordinary salary expense - it never becomes an advance and never becomes a debt.
///
/// Hand numbers: approved 3,000 for November, nothing paid and nothing taken, so 3,000 is left. Paying 3,500 is past it.
/// </summary>
public sealed class SalaryPayPolicyTests
{
    private static readonly Guid Admin = Guid.NewGuid();
    private static readonly DateOnly November = new(2026, 11, 1);
    private static readonly DateTimeOffset PaidOn = new(2026, 12, 5, 12, 0, 0, TimeSpan.FromHours(2));

    private static async Task<(GHOSTDbContext Db, Guid Staff)> WorldAsync()
    {
        var db = new GHOSTDbContext(new DbContextOptionsBuilder<GHOSTDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString("N")).Options);
        var staff = Guid.NewGuid();
        db.Users.Add(new ApplicationUser { Id = staff, UserName = "s", FullName = "موظف" });
        var role = new IdentityRole<Guid>("Staff") { NormalizedName = "STAFF" };
        db.Roles.Add(role);
        db.UserRoles.Add(new IdentityUserRole<Guid> { UserId = staff, RoleId = role.Id });
        db.StaffSalaryMonths.Add(StaffSalaryMonth.Set(staff, November, 3000m, Admin));
        await db.SaveChangesAsync();
        return (db, staff);
    }

    private static ExpensesHandler Handler(GHOSTDbContext db, RecordingAudit audit)
        => new(new MoneyLedgerRepository(db), new ShiftRepository(db), new UnitOfWork(db), audit,
            new AdminPayableStore(db), treasury: null, queries: new ExpenseQueries(db));

    [Fact]
    public async Task Paying_past_the_approved_amount_is_refused_until_the_admin_confirms()
    {
        var (db, staff) = await WorldAsync();
        await using var _ = db;
        var audit = new RecordingAudit();

        var refused = await Handler(db, audit).RecordAsync(new RecordExpenseEntryCommand(
            Admin, "مرتبات", 3500m, PaidOn, MoneySource.Outside, staff, null, "k1", SalaryMonth: November));

        Assert.False(refused.IsSuccess);
        Assert.Equal(SalaryPayPolicy.OverApprovedMessage, refused.Error);
        Assert.Empty(db.ExpenseEntries);   // nothing was written
        Assert.Empty(db.CashTransactions);
    }

    [Fact]
    public async Task With_the_confirmation_it_is_recorded_as_an_ordinary_salary_payment()
    {
        var (db, staff) = await WorldAsync();
        await using var _ = db;
        var audit = new RecordingAudit();

        var accepted = await Handler(db, audit).RecordAsync(new RecordExpenseEntryCommand(
            Admin, "مرتبات", 3500m, PaidOn, MoneySource.Outside, staff, null, "k2",
            OverApprovedAcknowledged: true, SalaryMonth: November));

        Assert.True(accepted.IsSuccess, accepted.Error);
        var entry = Assert.Single(db.ExpenseEntries);
        Assert.Equal("مرتبات", entry.Category);
        Assert.Equal(3500m, entry.Amount);
        Assert.Equal(November, entry.SalaryMonth);
        Assert.Equal(PaidOn, entry.PaidAt);            // the real date and time it was paid, never faked to the month
        Assert.Empty(db.WorkerWithdrawals);            // no advance was created from the excess
        Assert.Empty(db.Set<ManualDebt>());            // and no debt either
        Assert.Contains(audit.Rows, r => r.Action == "Salary.OverApprovedPaid");
    }

    [Fact]
    public async Task Paying_within_the_approved_amount_needs_no_confirmation()
    {
        var (db, staff) = await WorldAsync();
        await using var _ = db;

        var accepted = await Handler(db, new RecordingAudit()).RecordAsync(new RecordExpenseEntryCommand(
            Admin, "مرتبات", 2000m, PaidOn, MoneySource.Outside, staff, null, "k3", SalaryMonth: November));

        Assert.True(accepted.IsSuccess, accepted.Error);
        Assert.Single(db.ExpenseEntries);
    }

    [Fact]
    public async Task A_payment_counts_against_the_month_it_settles_not_the_month_it_was_paid_in()
    {
        var (db, staff) = await WorldAsync();
        await using var _ = db;

        var accepted = await Handler(db, new RecordingAudit()).RecordAsync(new RecordExpenseEntryCommand(
            Admin, "مرتبات", 1000m, PaidOn, MoneySource.Outside, staff, null, "k4", SalaryMonth: November));
        Assert.True(accepted.IsSuccess, accepted.Error);

        var november = (await new ExpenseQueries(db).GetSalariesAsync(November)).Items.Single(r => r.StaffUserId == staff);
        var december = (await new ExpenseQueries(db).GetSalariesAsync(new DateOnly(2026, 12, 1))).Items
            .SingleOrDefault(r => r.StaffUserId == staff);

        Assert.Equal(1000m, november.Paid);            // settled against November
        Assert.Equal(2000m, november.Remaining);
        Assert.True(december is null || december.Paid == 0m);  // and not counted again in December
    }

    private sealed class RecordingAudit : GHOST.Application.Abstractions.Auditing.IAuditTrail
    {
        public List<(Guid Actor, string Action, string EntityType, string EntityId, string? Json)> Rows { get; } = new();

        public void Record(Guid actor, string action, string entityType, string entityId, string? json = null)
            => Rows.Add((actor, action, entityType, entityId, json));
    }
}
