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
/// The approved amount is a per-month figure the admin sets (owner, 12 Dec 2026). The month's own row wins over the
/// standing salary term and over the wage on the worker card, and setting one month leaves the other months alone.
///
/// Hand numbers: a standing salary of 3,000 and a November row of 4,000. November is approved at 4,000, December at 3,000.
/// </summary>
public sealed class StaffSalaryMonthTests
{
    private static readonly Guid Admin = Guid.NewGuid();
    private static readonly DateOnly November = new(2026, 11, 1);
    private static readonly DateOnly December = new(2026, 12, 1);

    private static async Task<(GHOSTDbContext Db, Guid Staff)> WorldAsync()
    {
        var db = new GHOSTDbContext(new DbContextOptionsBuilder<GHOSTDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString("N")).Options);
        var staff = Guid.NewGuid();
        db.Users.Add(new ApplicationUser { Id = staff, UserName = "s", FullName = "موظف" });
        var role = new IdentityRole<Guid>("Staff") { NormalizedName = "STAFF" };
        db.Roles.Add(role);
        db.UserRoles.Add(new IdentityUserRole<Guid> { UserId = staff, RoleId = role.Id });
        db.StaffSalaryTerms.Add(StaffSalaryTerm.Set(staff, 3000m, new DateOnly(2026, 10, 1), Admin));
        db.StaffSalaryMonths.Add(StaffSalaryMonth.Set(staff, November, 4000m, Admin));
        await db.SaveChangesAsync();
        return (db, staff);
    }

    [Fact]
    public async Task The_months_own_amount_wins_over_the_standing_salary()
    {
        var (db, staff) = await WorldAsync();
        await using var _ = db;

        var november = (await new ExpenseQueries(db).GetSalariesAsync(November)).Items.Single(r => r.StaffUserId == staff);
        var december = (await new ExpenseQueries(db).GetSalariesAsync(December)).Items.Single(r => r.StaffUserId == staff);

        Assert.Equal(4000m, november.MonthlyAmount);
        Assert.Equal(3000m, december.MonthlyAmount); // no row for December: the standing salary answers
    }

    [Fact]
    public async Task Setting_a_month_writes_that_month_only_and_leaves_the_standing_salary_alone()
    {
        var (db, staff) = await WorldAsync();
        await using var _ = db;

        var handler = new ExpensesHandler(new MoneyLedgerRepository(db), new ShiftRepository(db), new UnitOfWork(db),
            new NoAudit(), new GHOST.Infrastructure.Persistence.Repositories.AdminPayableStore(db));
        var result = await handler.SetSalaryAsync(new SetSalaryCommand(Admin, staff, 4500m, December, December));

        Assert.True(result.IsSuccess, result.Error);
        var decemberRow = await db.StaffSalaryMonths.SingleAsync(m => m.StaffUserId == staff && m.Month == December);
        Assert.Equal(4500m, decemberRow.ApprovedAmount);
        // The standing term was not rewritten, and the earlier month keeps its own figure.
        Assert.Single(db.StaffSalaryTerms.Where(t => t.StaffUserId == staff));
        var november = (await new ExpenseQueries(db).GetSalariesAsync(November)).Items.Single(r => r.StaffUserId == staff);
        Assert.Equal(4000m, november.MonthlyAmount);
    }

    [Fact]
    public async Task Setting_the_same_month_again_corrects_the_row_instead_of_adding_a_second_one()
    {
        var (db, staff) = await WorldAsync();
        await using var _ = db;

        var handler = new ExpensesHandler(new MoneyLedgerRepository(db), new ShiftRepository(db), new UnitOfWork(db),
            new NoAudit(), new GHOST.Infrastructure.Persistence.Repositories.AdminPayableStore(db));
        var result = await handler.SetSalaryAsync(new SetSalaryCommand(Admin, staff, 4200m, November, November));

        Assert.True(result.IsSuccess, result.Error);
        var row = Assert.Single(db.StaffSalaryMonths.Where(m => m.StaffUserId == staff && m.Month == November));
        Assert.Equal(4200m, row.ApprovedAmount);
    }

    [Fact]
    public void A_month_that_is_not_the_first_day_is_refused()
    {
        Assert.Throws<GHOST.Domain.Exceptions.BusinessRuleValidationException>(
            () => StaffSalaryMonth.Set(Guid.NewGuid(), new DateOnly(2026, 11, 15), 3000m, Admin));
    }

    private sealed class NoAudit : GHOST.Application.Abstractions.Auditing.IAuditTrail
    {
        public void Record(Guid actor, string action, string entityType, string entityId, string? json = null) { }
    }
}
