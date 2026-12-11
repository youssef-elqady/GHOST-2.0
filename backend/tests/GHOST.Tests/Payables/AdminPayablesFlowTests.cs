using GHOST.Application.Cash;
using GHOST.Application.Expenses;
using GHOST.Application.Payables;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Infrastructure.Identity;
using GHOST.Infrastructure.Persistence;
using GHOST.Infrastructure.Persistence.Repositories;
using Microsoft.EntityFrameworkCore;

namespace GHOST.Tests.Payables;

/// <summary>
/// The whole path on one database: an expense the admin paid from his own pocket records what the venue owes him, a
/// repayment from the treasury takes the drawer down and the payable down with it, and reversing the expense cancels the
/// payable - which is how "reversing an outside expense reduces the payable" reads on the screen.
/// </summary>
public sealed class AdminPayablesFlowTests
{
    private sealed record World(
        GHOSTDbContext Db,
        Guid Admin,
        Shift Shift,
        ExpensesHandler Expenses,
        AdminPayablesHandler Payables);

    private static async Task<World> NewWorldAsync(decimal opening = 1000m)
    {
        var db = new GHOSTDbContext(new DbContextOptionsBuilder<GHOSTDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString("N")).Options);
        var admin = Guid.NewGuid();
        var staff = Guid.NewGuid();
        db.Users.Add(new ApplicationUser { Id = admin, UserName = "amir", FullName = "أمير" });
        db.Users.Add(new ApplicationUser { Id = staff, UserName = "cashier", FullName = "محمد" });
        var day = new BusinessDay(DateOnly.FromDateTime(DateTime.UtcNow));
        var shift = day.OpenShift(staff, opening);
        db.BusinessDays.Add(day);
        await db.SaveChangesAsync();

        var treasury = new TreasuryHandler(
            new ShiftRepository(db), new TreasuryRepository(db), new UnitOfWork(db), new AuditTrail(db));
        var expenses = new ExpensesHandler(
            new MoneyLedgerRepository(db), new ShiftRepository(db), new UnitOfWork(db), new AuditTrail(db),
            new AdminPayableStore(db), treasury);
        var payables = new AdminPayablesHandler(
            new AdminPayableStore(db), treasury, new UnitOfWork(db), new AuditTrail(db));
        return new World(db, admin, shift, expenses, payables);
    }

    private static Task<AdminPayablePage> PageAsync(World world)
        => new AdminPayableQueries(world.Db).GetAsync(null, null);

    [Fact]
    public async Task An_expense_paid_from_his_pocket_becomes_what_the_venue_owes_him()
    {
        var world = await NewWorldAsync();

        var recorded = await world.Expenses.RecordAsync(new RecordExpenseEntryCommand(
            world.Admin, "إيجار", 500m, DateTimeOffset.UtcNow, MoneySource.Outside, null, "إيجار المحل", "exp-1"));

        Assert.True(recorded.IsSuccess, recorded.Error);
        var page = await PageAsync(world);
        Assert.Single(page.Items);
        Assert.Equal(500m, page.TotalPaid);
        Assert.Equal(0m, page.TotalSettled);
        Assert.Equal(500m, page.TotalRemaining);
        Assert.Equal(500m, page.Items[0].Amount);
        Assert.Equal(500m, page.Items[0].Remaining);
        Assert.Equal("إيجار المحل", page.Items[0].Reason);
        Assert.Equal("أمير", page.Items[0].PayerName);
        Assert.False(page.Items[0].IsCancelled);
        // Nothing left the drawer: he paid it himself.
        Assert.Equal(1000m, world.Shift.ExpectedCash);
    }

    [Fact]
    public async Task A_repayment_from_the_treasury_lowers_the_drawer_and_what_is_owed()
    {
        var world = await NewWorldAsync();
        await world.Expenses.RecordAsync(new RecordExpenseEntryCommand(
            world.Admin, "كهربا", 500m, DateTimeOffset.UtcNow, MoneySource.Outside, null, null, "exp-2"));
        var payableId = (await PageAsync(world)).Items.Single().Id;

        var settled = await world.Payables.SettleAsync(new SettleAdminPayableCommand(world.Admin, payableId, 200m, "دفعة", "pay-1"));

        Assert.True(settled.IsSuccess, settled.Error);
        var page = await PageAsync(world);
        Assert.Equal(500m, page.TotalPaid);
        Assert.Equal(200m, page.TotalSettled);
        Assert.Equal(300m, page.TotalRemaining);
        Assert.Single(page.Settlements);
        Assert.Equal(200m, page.Settlements[0].Amount);
        Assert.NotNull(page.Settlements[0].CashTransactionId);
        Assert.Null(page.Settlements[0].DrawId);
        Assert.Equal(800m, world.Shift.ExpectedCash);
        Assert.Equal(300m, page.People.Single().Remaining);
    }

    [Fact]
    public async Task Reversing_the_expense_after_a_repayment_is_refused()
    {
        var world = await NewWorldAsync();
        var recorded = await world.Expenses.RecordAsync(new RecordExpenseEntryCommand(
            world.Admin, "كهربا", 500m, DateTimeOffset.UtcNow, MoneySource.Outside, null, null, "exp-3"));
        var payableId = (await PageAsync(world)).Items.Single().Id;
        await world.Payables.SettleAsync(new SettleAdminPayableCommand(world.Admin, payableId, 100m, null, "pay-2"));

        var reversed = await world.Expenses.ReverseAsync(
            new ReverseExpenseEntryCommand(world.Admin, recorded.Value!.ExpenseId, "خطأ"));

        Assert.False(reversed.IsSuccess);
        Assert.Contains("already repaid", reversed.Error);
        var page = await PageAsync(world);
        Assert.Equal(500m, page.TotalPaid);
        Assert.Equal(400m, page.TotalRemaining);
    }

    [Fact]
    public async Task Reversing_the_expense_before_any_repayment_cancels_what_is_owed()
    {
        var world = await NewWorldAsync();
        var recorded = await world.Expenses.RecordAsync(new RecordExpenseEntryCommand(
            world.Admin, "صيانة", 300m, DateTimeOffset.UtcNow, MoneySource.Outside, null, null, "exp-4"));

        var reversed = await world.Expenses.ReverseAsync(
            new ReverseExpenseEntryCommand(world.Admin, recorded.Value!.ExpenseId, "اتسجل بالغلط"));

        Assert.True(reversed.IsSuccess, reversed.Error);
        var page = await PageAsync(world);
        Assert.Single(page.Items);
        Assert.True(page.Items[0].IsCancelled);
        Assert.Equal(0m, page.TotalPaid);
        Assert.Equal(0m, page.TotalRemaining);
        Assert.Empty(page.People);
    }

    [Fact]
    public async Task An_expense_paid_from_the_drawer_owes_him_nothing()
    {
        var world = await NewWorldAsync();

        var recorded = await world.Expenses.RecordAsync(new RecordExpenseEntryCommand(
            world.Admin, "مستلزمات", 120m, DateTimeOffset.UtcNow, MoneySource.Drawer, null, null, "exp-5"));

        Assert.True(recorded.IsSuccess, recorded.Error);
        var page = await PageAsync(world);
        Assert.Empty(page.Items);
        Assert.Equal(0m, page.TotalRemaining);
        Assert.Equal(880m, world.Shift.ExpectedCash);
    }
}
