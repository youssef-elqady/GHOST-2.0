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
/// Every salary write path, not just the one that already sent a month (owner, 16 Dec 2026).
///
/// The defect: the workers page's "pay the full salary" button and the expenses screen sent no salary month at all. The
/// handler kept that null on the row and only *derived* a month for its own over-approved guard, in the offset the caller
/// happened to use - which is UTC when the browser sends an ISO string. A salary paid for a past month was therefore
/// counted against the month it was paid, the month it belonged to kept its full remaining, and it could be paid again.
///
/// The instants below are the browser's own shape: a Z string, so 2026-11-30T22:30Z is 00:30 on 1 December in Cairo.
/// </summary>
public sealed class PayrollSalaryMonthWriteTests
{
    private static readonly Guid Admin = Guid.NewGuid();
    private static readonly DateOnly November = new(2026, 11, 1);
    private static readonly DateOnly December = new(2026, 12, 1);

    /// <summary>00:30 on 1 December on the venue clock, written the way the browser writes it: 22:30Z on 30 November.</summary>
    private static readonly DateTimeOffset JustAfterMidnightOnTheFirst =
        new(2026, 11, 30, 22, 30, 0, TimeSpan.Zero);

    private static async Task<(GHOSTDbContext Db, Guid Staff)> WorldAsync(
        decimal novemberApproved = 3000m, decimal decemberApproved = 3000m)
    {
        var db = new GHOSTDbContext(new DbContextOptionsBuilder<GHOSTDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString("N")).Options);
        var staff = Guid.NewGuid();
        db.Users.Add(new ApplicationUser { Id = staff, UserName = "s", FullName = "موظف" });
        var role = new IdentityRole<Guid>("Staff") { NormalizedName = "STAFF" };
        db.Roles.Add(role);
        db.UserRoles.Add(new IdentityUserRole<Guid> { UserId = staff, RoleId = role.Id });
        db.StaffSalaryMonths.Add(StaffSalaryMonth.Set(staff, November, novemberApproved, Admin));
        db.StaffSalaryMonths.Add(StaffSalaryMonth.Set(staff, December, decemberApproved, Admin));
        await db.SaveChangesAsync();
        return (db, staff);
    }

    private static ExpensesHandler Handler(GHOSTDbContext db)
        => new(new MoneyLedgerRepository(db), new ShiftRepository(db), new UnitOfWork(db), new RecordingAudit(),
            new AdminPayableStore(db), treasury: null, queries: new ExpenseQueries(db));

    // ---------------------------------------------------------------------------------------------------------------
    // Step 1 of the plan: the two reproductions. Both fail before the fix and stay in the suite afterwards.
    // ---------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_salary_payment_always_carries_the_venue_month_it_belongs_to()
    {
        // 00:30 on 1 December in Cairo is 22:30Z on 30 November. A month read off the caller's offset says November;
        // the venue's month is December. The row must carry a month at all, and it must be the venue's.
        var (db, staff) = await WorldAsync();
        await using var _ = db;

        var paid = await Handler(db).RecordAsync(new RecordExpenseEntryCommand(
            Admin, "مرتبات", 1000m, JustAfterMidnightOnTheFirst, MoneySource.Outside, staff, null, "venue-1"));

        Assert.True(paid.IsSuccess, paid.Error);
        var entry = Assert.Single(db.ExpenseEntries);
        Assert.Equal(December, entry.SalaryMonth);   // never absent, and never the UTC month
    }

    [Fact]
    public async Task The_over_approved_guard_judges_the_venue_month_not_the_utc_month()
    {
        // November has room (5,000 approved) and December does not (3,000). 3,500 paid at 00:30 on 1 December belongs to
        // December, so it is past what is left and must be refused until the admin confirms. A guard that read the UTC
        // month looked at November's 5,000 and let it through.
        var (db, staff) = await WorldAsync(novemberApproved: 5000m, decemberApproved: 3000m);
        await using var _ = db;

        var paid = await Handler(db).RecordAsync(new RecordExpenseEntryCommand(
            Admin, "مرتبات", 3500m, JustAfterMidnightOnTheFirst, MoneySource.Outside, staff, null, "venue-2"));

        Assert.False(paid.IsSuccess);
        Assert.Equal(SalaryPayPolicy.OverApprovedMessage, paid.Error);
        Assert.Empty(db.ExpenseEntries);   // nothing was written
    }

    // ---------------------------------------------------------------------------------------------------------------
    // Step 3 of the plan: the normal case, the failure case, the retry, and the advance path.
    // ---------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_salary_paid_for_a_past_month_lands_on_that_month_and_leaves_the_current_month_alone()
    {
        // The workers page is showing November; the money leaves the treasury on 10 December. The month named on the
        // request settles November, the real paid instant stays real, and December is untouched.
        var (db, staff) = await WorldAsync();
        await using var _ = db;
        var paidOn = new DateTimeOffset(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);

        var paid = await Handler(db).RecordAsync(new RecordExpenseEntryCommand(
            Admin, "مرتبات", 3000m, paidOn, MoneySource.Outside, staff, null, "past-1", SalaryMonth: November));
        Assert.True(paid.IsSuccess, paid.Error);

        var entry = Assert.Single(db.ExpenseEntries);
        Assert.Equal(November, entry.SalaryMonth);
        Assert.Equal(paidOn, entry.PaidAt);

        var november = (await new ExpenseQueries(db).GetSalariesAsync(November)).Items.Single(r => r.StaffUserId == staff);
        var december = (await new ExpenseQueries(db).GetSalariesAsync(December)).Items.Single(r => r.StaffUserId == staff);

        Assert.Equal(3000m, november.Paid);
        Assert.Equal(0m, november.Remaining);      // the month it belonged to is settled
        Assert.Equal(0m, december.Paid);           // and the month it was paid in is not charged for it
        Assert.Equal(3000m, december.Remaining);
    }

    [Fact]
    public async Task A_second_payment_of_a_month_already_paid_in_full_is_refused_with_a_message()
    {
        // The whole point of the fix: once November is settled, the button cannot settle it again. Paying past what is
        // left is still allowed, but only through the confirmation the owner set on 12 Dec - never silently.
        var (db, staff) = await WorldAsync();
        await using var _ = db;
        var paidOn = new DateTimeOffset(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);

        var first = await Handler(db).RecordAsync(new RecordExpenseEntryCommand(
            Admin, "مرتبات", 3000m, paidOn, MoneySource.Outside, staff, null, "twice-1", SalaryMonth: November));
        Assert.True(first.IsSuccess, first.Error);

        var second = await Handler(db).RecordAsync(new RecordExpenseEntryCommand(
            Admin, "مرتبات", 3000m, paidOn, MoneySource.Outside, staff, null, "twice-2", SalaryMonth: November));

        Assert.False(second.IsSuccess);
        Assert.Equal(SalaryPayPolicy.OverApprovedMessage, second.Error);
        Assert.False(string.IsNullOrWhiteSpace(second.Error));   // a sentence the screen can show, not a silent refusal
        Assert.Single(db.ExpenseEntries);                        // nothing was written the second time
        var november = (await new ExpenseQueries(db).GetSalariesAsync(November)).Items.Single(r => r.StaffUserId == staff);
        Assert.Equal(3000m, november.Paid);
    }

    [Fact]
    public async Task A_replayed_request_with_the_same_idempotency_key_records_one_payment_and_returns_it()
    {
        // A lost response, then the screen sends the same request again with the same key. The second call must answer
        // with the row already written, not refuse it as a double payment and not write a second one.
        var (db, staff) = await WorldAsync();
        await using var _ = db;
        var paidOn = new DateTimeOffset(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);
        var command = new RecordExpenseEntryCommand(
            Admin, "مرتبات", 1000m, paidOn, MoneySource.Outside, staff, null, "replay-1", SalaryMonth: November);

        var first = await Handler(db).RecordAsync(command);
        var replay = await Handler(db).RecordAsync(command);

        Assert.True(first.IsSuccess, first.Error);
        Assert.True(replay.IsSuccess, replay.Error);
        Assert.Equal(first.Value!.ExpenseId, replay.Value!.ExpenseId);   // the same row, not a new one
        Assert.Single(db.ExpenseEntries);
        var november = (await new ExpenseQueries(db).GetSalariesAsync(November)).Items.Single(r => r.StaffUserId == staff);
        Assert.Equal(1000m, november.Paid);
    }

    [Fact]
    public async Task An_advance_carries_no_salary_month_and_stays_in_the_month_it_was_paid()
    {
        // The fourth write path: an advance is a deduction of the month it was handed over in, so the fix must not give
        // it a salary month. Paid at 00:30 on 1 December in Cairo, it belongs to December on the venue clock.
        var (db, staff) = await WorldAsync();
        await using var _ = db;

        var paid = await Handler(db).RecordAsync(new RecordExpenseEntryCommand(
            Admin, "سلف", 200m, JustAfterMidnightOnTheFirst, MoneySource.Outside, staff, null, "adv-1"));
        Assert.True(paid.IsSuccess, paid.Error);

        var entry = Assert.Single(db.ExpenseEntries);
        Assert.Null(entry.SalaryMonth);

        var november = (await new ExpenseQueries(db).GetSalariesAsync(November)).Items.Single(r => r.StaffUserId == staff);
        var december = (await new ExpenseQueries(db).GetSalariesAsync(December)).Items.Single(r => r.StaffUserId == staff);

        Assert.Equal(0m, november.Advances);
        Assert.Equal(200m, december.Advances);
    }

    private sealed class RecordingAudit : GHOST.Application.Abstractions.Auditing.IAuditTrail
    {
        public List<(Guid Actor, string Action, string EntityType, string EntityId, string? Json)> Rows { get; } = new();

        public void Record(Guid actor, string action, string entityType, string entityId, string? json = null)
            => Rows.Add((actor, action, entityType, entityId, json));
    }
}
