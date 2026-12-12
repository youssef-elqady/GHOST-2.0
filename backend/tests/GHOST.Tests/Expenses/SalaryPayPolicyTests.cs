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

    [Fact]
    public async Task A_month_paid_in_full_on_the_15th_stays_at_zero_after_more_attendance_later_in_the_month()
    {
        // The case the owner asked about: a full approved payment made mid-month, then more attendance in the same month.
        // The attendance still shows (the due is the control figure) and produces no second payable amount.
        var (db, staff) = await WorldAsync();
        await using var _ = db;
        AddShift(db, staff, new DateOnly(2026, 11, 5));
        await db.SaveChangesAsync();

        var paid = await Handler(db, new RecordingAudit()).RecordAsync(new RecordExpenseEntryCommand(
            Admin, "مرتبات", 3000m, new DateTimeOffset(2026, 11, 15, 12, 0, 0, TimeSpan.FromHours(2)),
            MoneySource.Outside, staff, null, "full-1", OverApprovedAcknowledged: true, SalaryMonth: November));
        Assert.True(paid.IsSuccess, paid.Error);

        AddShift(db, staff, new DateOnly(2026, 11, 20));
        await db.SaveChangesAsync();

        var row = Assert.Single((await new ExpenseQueries(db).GetSalariesAsync(November)).Items.Where(r => r.StaffUserId == staff));
        Assert.Equal(3000m, row.Paid);
        Assert.Equal(0m, row.Remaining);      // still zero: the extra attendance added no money
        Assert.Equal(0m, row.OverPaid);
        Assert.Equal(200m, row.Due);          // two 12-hour shifts at 3,000 / 30: the control figure moved, the money did not
    }

    [Fact]
    public async Task A_second_payment_after_a_full_month_still_needs_the_confirmation_and_is_recorded()
    {
        var (db, staff) = await WorldAsync();
        await using var _ = db;

        var first = await Handler(db, new RecordingAudit()).RecordAsync(new RecordExpenseEntryCommand(
            Admin, "مرتبات", 3000m, PaidOn, MoneySource.Outside, staff, null, "s1", OverApprovedAcknowledged: true, SalaryMonth: November));
        Assert.True(first.IsSuccess, first.Error);

        var refused = await Handler(db, new RecordingAudit()).RecordAsync(new RecordExpenseEntryCommand(
            Admin, "مرتبات", 500m, PaidOn, MoneySource.Outside, staff, null, "s2", SalaryMonth: November));
        Assert.False(refused.IsSuccess);
        Assert.Equal(SalaryPayPolicy.OverApprovedMessage, refused.Error);

        var accepted = await Handler(db, new RecordingAudit()).RecordAsync(new RecordExpenseEntryCommand(
            Admin, "مرتبات", 500m, PaidOn, MoneySource.Outside, staff, null, "s3", OverApprovedAcknowledged: true, SalaryMonth: November));
        Assert.True(accepted.IsSuccess, accepted.Error);

        var row = Assert.Single((await new ExpenseQueries(db).GetSalariesAsync(November)).Items.Where(r => r.StaffUserId == staff));
        Assert.Equal(3500m, row.Paid);
        Assert.Equal(-500m, row.Remaining);   // a computed zero is not a lock: the excess shows instead of being hidden
        Assert.Equal(500m, row.OverPaid);
        Assert.Empty(db.WorkerWithdrawals);
        Assert.Empty(db.Set<ManualDebt>());
    }

    [Fact]
    public async Task A_payment_for_another_salary_month_leaves_the_paid_month_alone()
    {
        var (db, staff) = await WorldAsync();
        await using var _ = db;
        db.StaffSalaryMonths.Add(StaffSalaryMonth.Set(staff, new DateOnly(2026, 12, 1), 3100m, Admin));
        await db.SaveChangesAsync();

        await Handler(db, new RecordingAudit()).RecordAsync(new RecordExpenseEntryCommand(
            Admin, "مرتبات", 3000m, PaidOn, MoneySource.Outside, staff, null, "m1", OverApprovedAcknowledged: true, SalaryMonth: November));
        await Handler(db, new RecordingAudit()).RecordAsync(new RecordExpenseEntryCommand(
            Admin, "مرتبات", 500m, new DateTimeOffset(2026, 12, 3, 12, 0, 0, TimeSpan.FromHours(2)),
            MoneySource.Outside, staff, null, "m2", SalaryMonth: new DateOnly(2026, 12, 1)));

        var november = Assert.Single((await new ExpenseQueries(db).GetSalariesAsync(November)).Items.Where(r => r.StaffUserId == staff));
        var december = Assert.Single((await new ExpenseQueries(db).GetSalariesAsync(new DateOnly(2026, 12, 1))).Items.Where(r => r.StaffUserId == staff));

        Assert.Equal(3000m, november.Paid);
        Assert.Equal(0m, november.Remaining);
        Assert.Equal(500m, december.Paid);
        Assert.Equal(2600m, december.Remaining);   // December starts clean, nothing carried in
    }

    [Fact]
    public async Task The_record_has_one_line_per_month_and_the_month_paid_in_full_reads_zero()
    {
        var (db, staff) = await WorldAsync();
        await using var _ = db;
        AddShift(db, staff, new DateOnly(2026, 11, 5));
        await db.SaveChangesAsync();
        await Handler(db, new RecordingAudit()).RecordAsync(new RecordExpenseEntryCommand(
            Admin, "مرتبات", 3000m, PaidOn, MoneySource.Outside, staff, null, "r1", OverApprovedAcknowledged: true, SalaryMonth: November));

        var record = await new ExpenseQueries(db).GetSalaryRecordAsync(staff, new DateOnly(2026, 12, 1), 3);

        Assert.Equal(3, record.Count);
        Assert.Equal(new DateOnly(2026, 12, 1), record[0].Month);   // newest first
        var november = record.Single(r => r.Month == November);
        Assert.Equal(1m, november.Days);          // one 12-hour shift
        Assert.Equal(3000m, november.Approved);
        Assert.Equal(3000m, november.Paid);
        Assert.Equal(0m, november.Remaining);
    }

    private static void AddShift(GHOSTDbContext db, Guid staff, DateOnly day)
    {
        var businessDay = new BusinessDay(day);
        var shift = businessDay.OpenShift(staff, 0m);
        db.BusinessDays.Add(businessDay);
        db.Shifts.Add(shift);
        var openedAt = new DateTimeOffset(day.ToDateTime(new TimeOnly(10, 0)), TimeSpan.FromHours(2));
        db.Entry(shift).Property(nameof(Shift.OpenedAt)).CurrentValue = openedAt;
        db.Entry(shift).Property(nameof(Shift.ClosedAt)).CurrentValue = openedAt.AddHours(12);
    }

    private sealed class RecordingAudit : GHOST.Application.Abstractions.Auditing.IAuditTrail
    {
        public List<(Guid Actor, string Action, string EntityType, string EntityId, string? Json)> Rows { get; } = new();

        public void Record(Guid actor, string action, string entityType, string entityId, string? json = null)
            => Rows.Add((actor, action, entityType, entityId, json));
    }
}
