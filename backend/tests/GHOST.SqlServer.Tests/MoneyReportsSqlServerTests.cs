using Microsoft.EntityFrameworkCore;
using GHOST.Application.Consumption;
using GHOST.Application.Expenses;
using GHOST.Domain.Enums;
using GHOST.Infrastructure.Persistence;
using GHOST.Infrastructure.Persistence.Repositories;

namespace GHOST.SqlServer.Tests;

/// <summary>
/// Money reports on a real SQL Server (CI scratch database only). Figures are compared as a change from a baseline taken
/// first, because the scratch database is shared with other scenarios.
/// </summary>
public sealed class MoneyReportsSqlServerTests : IAsyncLifetime
{
    public Task InitializeAsync() => ScratchDb.EnterAsync();
    public Task DisposeAsync() => ScratchDb.LeaveAsync();

    private static readonly DateTimeOffset From = DateTimeOffset.UtcNow.AddDays(-1);
    private static readonly DateTimeOffset To = DateTimeOffset.UtcNow.AddDays(2);

    private static ExpensesHandler NewExpenses(GHOSTDbContext db)
        => new(new MoneyLedgerRepository(db), new ShiftRepository(db), new UnitOfWork(db));

    private static async Task<decimal> OperatingExpensesAsync()
    {
        await using var db = ScratchDb.NewContext();
        return (await new ReportQueries(db).GetProfitAsync(From, To)).Statement.OperatingExpenses;
    }

    [ScratchFact]
    public async Task Drawer_expense_then_its_reversal_leaves_profit_expenses_unchanged()
    {
        var (admin, _, _) = await ScratchDb.SeedOpenShiftAsync();
        var before = await OperatingExpensesAsync();

        Guid expenseId;
        await using (var db = ScratchDb.NewContext())
        {
            var result = await NewExpenses(db).RecordAsync(new RecordExpenseEntryCommand(
                admin, "مستلزمات", 40m, DateTimeOffset.UtcNow, MoneySource.Drawer, null, "ci", "ci-exp-" + Guid.NewGuid()));
            Assert.True(result.IsSuccess, result.Error);
            expenseId = result.Value!.ExpenseId;
        }
        Assert.Equal(before + 40m, await OperatingExpensesAsync());

        await using (var db = ScratchDb.NewContext())
        {
            var reversed = await NewExpenses(db).ReverseAsync(new ReverseExpenseEntryCommand(admin, expenseId, "ci"));
            Assert.True(reversed.IsSuccess, reversed.Error);
        }

        // P1: the cash comes back as an Adjustment row, so profit must go back to the baseline.
        Assert.Equal(before, await OperatingExpensesAsync());
    }

    [ScratchFact]
    public async Task Outside_expense_then_its_reversal_leaves_profit_expenses_unchanged()
    {
        var (admin, _, _) = await ScratchDb.SeedOpenShiftAsync();
        var before = await OperatingExpensesAsync();

        await using var db = ScratchDb.NewContext();
        var handler = NewExpenses(db);
        var recorded = await handler.RecordAsync(new RecordExpenseEntryCommand(
            admin, "إيجار", 500m, DateTimeOffset.UtcNow, MoneySource.Outside, null, "ci", "ci-out-" + Guid.NewGuid()));
        Assert.True(recorded.IsSuccess, recorded.Error);
        Assert.Equal(before + 500m, await OperatingExpensesAsync());

        var reversed = await handler.ReverseAsync(new ReverseExpenseEntryCommand(admin, recorded.Value!.ExpenseId, "ci"));
        Assert.True(reversed.IsSuccess, reversed.Error);
        Assert.Equal(before, await OperatingExpensesAsync());
    }

    private static async Task<(decimal Dashboard, decimal Statement)> ExpenseFiguresAsync()
    {
        await using var db = ScratchDb.NewContext();
        var queries = new ReportQueries(db);
        var dashboard = await queries.GetDashboardAsync(From, To);
        var statement = (await queries.GetProfitAsync(From, To)).Statement;
        return (dashboard.Expenses, statement.OperatingExpenses);
    }

    [ScratchFact]
    public async Task Outside_expense_reaches_the_dashboard_expense_figure_and_the_profit_statement_once()
    {
        // Owner, 5 Dec 2026: a 10,000 EGP rent paid from outside the treasury was reported as zero expenses. An expense is
        // a cost of the venue whoever paid it, so the dashboard card and the profit statement must both move by the full
        // amount - once, not twice, and not zero.
        var (admin, _, _) = await ScratchDb.SeedOpenShiftAsync();
        var before = await ExpenseFiguresAsync();

        await using var db = ScratchDb.NewContext();
        var handler = NewExpenses(db);
        var recorded = await handler.RecordAsync(new RecordExpenseEntryCommand(
            admin, "إيجار", 10_000m, DateTimeOffset.UtcNow, MoneySource.Outside, null, "ci", "ci-rent-" + Guid.NewGuid()));
        Assert.True(recorded.IsSuccess, recorded.Error);

        var afterRecord = await ExpenseFiguresAsync();
        Assert.Equal(before.Dashboard + 10_000m, afterRecord.Dashboard);
        Assert.Equal(before.Statement + 10_000m, afterRecord.Statement);

        var reversed = await handler.ReverseAsync(new ReverseExpenseEntryCommand(admin, recorded.Value!.ExpenseId, "ci"));
        Assert.True(reversed.IsSuccess, reversed.Error);

        var afterReverse = await ExpenseFiguresAsync();
        Assert.Equal(before.Dashboard, afterReverse.Dashboard);
        Assert.Equal(before.Statement, afterReverse.Statement);
    }

    [ScratchFact]
    public async Task Treasury_expense_without_an_open_shift_reaches_the_dashboard_expense_figure()
    {
        // A treasury settlement with no open shift moves no cash row, so the cash ledger alone cannot see it.
        var (admin, _, _) = await ScratchDb.SeedOpenShiftAsync();
        var before = await ExpenseFiguresAsync();

        await using var db = ScratchDb.NewContext();
        var recorded = await NewExpenses(db).RecordAsync(new RecordExpenseEntryCommand(
            admin, "صيانة وتصليح", 750m, DateTimeOffset.UtcNow, MoneySource.Treasury, null, "ci", "ci-fix-" + Guid.NewGuid()));
        Assert.True(recorded.IsSuccess, recorded.Error);

        var after = await ExpenseFiguresAsync();
        Assert.Equal(before.Dashboard + 750m, after.Dashboard);
        Assert.Equal(before.Statement + 750m, after.Statement);
    }

    [ScratchFact]
    public async Task Staff_consumption_adds_revenue_and_cost_to_profit_and_reversal_removes_it()
    {
        var (admin, staff, _) = await ScratchDb.SeedOpenShiftAsync();
        var productId = await ScratchDb.SeedProductAsync(admin, 20m, stock: 10);
        await using var before = ScratchDb.NewContext();
        var start = (await new ReportQueries(before).GetProfitAsync(From, To)).Statement;

        await using var db = ScratchDb.NewContext();
        var handler = new StaffConsumptionHandler(
            new ProductRepository(db), new MoneyLedgerRepository(db), new ShiftRepository(db), new UnitOfWork(db));
        var taken = await handler.RecordAsync(new RecordConsumptionCommand(admin, staff, productId, 2m, DateTimeOffset.UtcNow, null));
        // The scratch staff user may not hold the Staff role; the handler checks only that the user exists.
        Assert.True(taken.IsSuccess, taken.Error);

        await using var mid = ScratchDb.NewContext();
        var withTake = (await new ReportQueries(mid).GetProfitAsync(From, To)).Statement;
        Assert.Equal(start.StaffRevenue + 40m, withTake.StaffRevenue);
        Assert.Equal(start.StaffCost + 20m, withTake.StaffCost);

        var reversed = await handler.ReverseAsync(new ReverseConsumptionCommand(admin, taken.Value!.Id, "ci"));
        Assert.True(reversed.IsSuccess, reversed.Error);

        await using var after = ScratchDb.NewContext();
        var end = (await new ReportQueries(after).GetProfitAsync(From, To)).Statement;
        Assert.Equal(start.StaffRevenue, end.StaffRevenue);
        Assert.Equal(start.StaffCost, end.StaffCost);

        // S1: the stock must be back to 10, not 6.
        await using var check = ScratchDb.NewContext();
        var stock = await check.Products.Where(p => p.Id == productId).Select(p => p.StockQuantity).SingleAsync();
        Assert.Equal(10m, stock);
    }
}
