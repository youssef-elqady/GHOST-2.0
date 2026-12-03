using GHOST.Application.Abstractions.Persistence;
using GHOST.Application.Cash;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Infrastructure.Persistence;
using GHOST.Infrastructure.Persistence.Repositories;
using Microsoft.EntityFrameworkCore;

namespace GHOST.Tests.Cash;

/// <summary>
/// A purchase paid out of the drawer must exist twice, on purpose: as the cash movement that lowers the expected cash, and
/// as an expense entry so the owner sees it on the expenses page, can reverse it there, and gets it in the by-category
/// breakdown. These tests pin both rows, their link, and the retry rule.
/// </summary>
public sealed class DrawerPurchaseExpenseTests
{
    private static readonly Guid Staff = Guid.Parse("11111111-1111-1111-1111-111111111111");

    [Fact]
    public async Task DrawerPurchase_WritesTheCashRowAndItsExpenseEntry_LinkedTogether()
    {
        var options = NewDatabase();
        Guid shiftId;
        await using (var setup = new GHOSTDbContext(options))
        {
            var day = new BusinessDay(new DateOnly(2026, 12, 3));
            var shift = day.OpenShift(Staff, 500m);
            shiftId = shift.Id;
            await setup.BusinessDays.AddAsync(day);
            await setup.SaveChangesAsync();
        }

        await using (var work = new GHOSTDbContext(options))
        {
            var handler = new ShiftCashHandler(new ShiftRepository(work), new UnitOfWork(work), new MoneyLedgerRepository(work));
            var result = await handler.RecordExpenseAsync(new RecordExpenseCommand(
                shiftId, Staff, 75m, "مشتريات للمكان", "مياه ومشروبات", "buy-1"));
            Assert.True(result.IsSuccess, result.Error);
        }

        await using (var verify = new GHOSTDbContext(options))
        {
            var cash = await verify.CashTransactions.SingleAsync(c => c.ShiftId == shiftId && c.Type == CashTransactionType.Expense);
            var expense = await verify.ExpenseEntries.SingleAsync();
            Assert.Equal(75m, cash.Amount);
            Assert.Equal(MoneySource.Drawer, expense.Source);
            Assert.Equal("مشتريات للمكان", expense.Category);
            Assert.Equal(shiftId, expense.ShiftId);
            Assert.Equal(cash.Id, expense.CashTransactionId);
            Assert.Equal(425m, (await verify.Shifts.SingleAsync(s => s.Id == shiftId)).ExpectedCash);
        }
    }

    [Fact]
    public async Task DrawerPurchase_RetryWithTheSameKey_DoesNotWriteASecondExpense()
    {
        var options = NewDatabase();
        Guid shiftId;
        await using (var setup = new GHOSTDbContext(options))
        {
            var day = new BusinessDay(new DateOnly(2026, 12, 3));
            shiftId = day.OpenShift(Staff, 500m).Id;
            await setup.BusinessDays.AddAsync(day);
            await setup.SaveChangesAsync();
        }

        await using (var work = new GHOSTDbContext(options))
        {
            var handler = new ShiftCashHandler(new ShiftRepository(work), new UnitOfWork(work), new MoneyLedgerRepository(work));
            var command = new RecordExpenseCommand(shiftId, Staff, 75m, "مشتريات للمكان", "مياه", "buy-1");
            Assert.True((await handler.RecordExpenseAsync(command)).IsSuccess);
            Assert.True((await handler.RecordExpenseAsync(command)).IsSuccess, "a retry must succeed, not fail");
        }

        await using (var verify = new GHOSTDbContext(options))
        {
            Assert.Equal(1, await verify.CashTransactions.CountAsync(c => c.Type == CashTransactionType.Expense));
            Assert.Equal(1, await verify.ExpenseEntries.CountAsync());
        }
    }

    [Fact]
    public async Task DrawerPurchase_StillRefusedOnAClosedShift_AndWritesNothing()
    {
        var options = NewDatabase();
        Guid shiftId;
        await using (var setup = new GHOSTDbContext(options))
        {
            var day = new BusinessDay(new DateOnly(2026, 12, 3));
            var shift = day.OpenShift(Staff, 100m);
            shift.Close(100m, null);
            shiftId = shift.Id;
            await setup.BusinessDays.AddAsync(day);
            await setup.SaveChangesAsync();
        }

        await using (var work = new GHOSTDbContext(options))
        {
            var handler = new ShiftCashHandler(new ShiftRepository(work), new UnitOfWork(work), new MoneyLedgerRepository(work));
            var result = await handler.RecordExpenseAsync(new RecordExpenseCommand(shiftId, Staff, 10m, "مشتريات للمكان", "x", "buy-2"));
            Assert.False(result.IsSuccess);
        }

        await using (var verify = new GHOSTDbContext(options))
            Assert.Equal(0, await verify.ExpenseEntries.CountAsync());
    }

    private static DbContextOptions<GHOSTDbContext> NewDatabase()
        => new DbContextOptionsBuilder<GHOSTDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString("N")).Options;
}
