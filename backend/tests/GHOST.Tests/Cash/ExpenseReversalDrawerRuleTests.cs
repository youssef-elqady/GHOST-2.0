using GHOST.Application.Expenses;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Infrastructure.Persistence;
using GHOST.Infrastructure.Persistence.Repositories;
using Microsoft.EntityFrameworkCore;

namespace GHOST.Tests.Cash;

/// <summary>
/// The drawer rule the owner set on 8 Dec 2026, in the two states SQL Server cannot hold: the schema has a unique
/// filtered index on Shifts.Status ("Single physical cash register: at most one open shift globally"), so a second open
/// shift cannot be stored there. The branches still exist in the handler as a guard, and these tests exercise them on an
/// in-memory database where the relational constraint does not apply.
///
/// The rule: the shift the cash actually left from gets it back whenever it is still open, even if other shifts are open
/// too; only when that shift is closed does the single-open-shift rule apply, and then a second open drawer means refusal
/// rather than a guess.
/// </summary>
public sealed class ExpenseReversalDrawerRuleTests
{
    private static readonly Guid Admin = Guid.NewGuid();
    private static readonly Guid Staff = Guid.NewGuid();

    private static GHOSTDbContext NewDb(string? name = null)
        => new(new DbContextOptionsBuilder<GHOSTDbContext>().UseInMemoryDatabase(name ?? Guid.NewGuid().ToString("N")).Options);

    private static ExpensesHandler HandlerFor(GHOSTDbContext db, GHOST.Application.Abstractions.Persistence.IUnitOfWork? unitOfWork = null)
        => new(new MoneyLedgerRepository(db), new ShiftRepository(db), unitOfWork ?? new UnitOfWork(db), new AuditTrail(db), new AdminPayableStore(db), treasury: null);

    /// <summary>A unit of work that loses a race: it runs a hook first, then reports the persistence conflict.</summary>
    private sealed class LosingUnitOfWork(Action beforeConflict) : GHOST.Application.Abstractions.Persistence.IUnitOfWork
    {
        public Task<int> SaveChangesAsync(CancellationToken ct = default)
        {
            beforeConflict();
            throw new GHOST.Application.Common.Exceptions.PersistenceConflictException("rowversion clash on the drawer");
        }
    }

    /// <summary>An expense of 40 out of a drawer, with the cash movement the reversal will point at.</summary>
    private static ExpenseEntry DrawerExpense(BusinessDay day, Shift paying)
    {
        var entry = ExpenseEntry.Record("كهرباء", 40m, DateTimeOffset.UtcNow, MoneySource.Drawer, Admin, paying.Id);
        var movement = paying.RecordCash(
            CashTransactionType.Expense, CashDirection.Out, 40m, Admin, "كهرباء", "كهرباء",
            beneficiaryUserId: null, sourceType: nameof(ExpenseEntry), sourceId: entry.Id, idempotencyKey: "ci-expense");
        entry.AttachCashTransaction(movement.Id);
        return entry;
    }

    [Fact]
    public async Task The_paying_shift_that_is_still_open_gets_the_money_back_even_with_another_shift_open()
    {
        await using var db = NewDb();
        var day = new BusinessDay(new DateOnly(2026, 12, 8));
        var paying = day.OpenShift(Staff, 100m);
        var entry = DrawerExpense(day, paying);
        var other = day.OpenShift(Guid.NewGuid(), 50m);

        db.Shifts.Add(paying);
        db.Shifts.Add(other);
        db.ExpenseEntries.Add(entry);
        await db.SaveChangesAsync();

        var reversed = await HandlerFor(db).ReverseAsync(new ReverseExpenseEntryCommand(Admin, entry.Id, "CI: reverse it"));

        Assert.True(reversed.IsSuccess, reversed.Error);
        var shifts = new ShiftRepository(db);
        Assert.Equal(100m, (await shifts.GetWithCashAsync(paying.Id))!.ExpectedCash);
        Assert.Equal(50m, (await shifts.GetWithCashAsync(other.Id))!.ExpectedCash);
        Assert.Equal(1, await db.ExpenseEntries.CountAsync(e => e.ReversalOfId == entry.Id));
    }

    [Fact]
    public async Task A_closed_paying_shift_with_two_open_shifts_is_refused_and_writes_nothing()
    {
        await using var db = NewDb();
        var day = new BusinessDay(new DateOnly(2026, 12, 8));
        var paying = day.OpenShift(Staff, 100m);
        var entry = DrawerExpense(day, paying);
        paying.Close(60m, "CI: counted at close");
        var first = day.OpenShift(Guid.NewGuid(), 50m);
        var second = day.OpenShift(Guid.NewGuid(), 30m);

        db.Shifts.Add(paying);
        db.Shifts.Add(first);
        db.Shifts.Add(second);
        db.ExpenseEntries.Add(entry);
        await db.SaveChangesAsync();

        var reversed = await HandlerFor(db).ReverseAsync(new ReverseExpenseEntryCommand(Admin, entry.Id, "CI: reverse it"));

        Assert.False(reversed.IsSuccess);
        Assert.Contains("The shift that paid this expense is closed and more than one shift is open", reversed.Error);
        Assert.Equal(0, await db.ExpenseEntries.CountAsync(e => e.ReversalOfId == entry.Id));
        var shifts = new ShiftRepository(db);
        Assert.Equal(50m, (await shifts.GetWithCashAsync(first.Id))!.ExpectedCash);
        Assert.Equal(30m, (await shifts.GetWithCashAsync(second.Id))!.ExpectedCash);
    }

    [Fact]
    public async Task An_expense_with_no_shift_of_its_own_and_two_open_shifts_is_refused()
    {
        await using var db = NewDb();
        var day = new BusinessDay(new DateOnly(2026, 12, 8));
        var first = day.OpenShift(Staff, 100m);
        var second = day.OpenShift(Guid.NewGuid(), 50m);

        // A treasury expense paid after hours: real cash out of the venue, no shift of its own, no cash row.
        var entry = ExpenseEntry.Record("كهرباء", 40m, DateTimeOffset.UtcNow, MoneySource.Treasury, Admin);

        db.Shifts.Add(first);
        db.Shifts.Add(second);
        db.ExpenseEntries.Add(entry);
        await db.SaveChangesAsync();

        var reversed = await HandlerFor(db).ReverseAsync(new ReverseExpenseEntryCommand(Admin, entry.Id, "CI: reverse it"));

        Assert.False(reversed.IsSuccess);
        Assert.Contains("This expense has no shift of its own and more than one shift is open", reversed.Error);
        Assert.Equal(0, await db.ExpenseEntries.CountAsync(e => e.ReversalOfId == entry.Id));
    }

    /// <summary>
    /// The rowversion clash on the drawer is not the same thing as a duplicate reversal. When the row landed first, the
    /// person is told the expense is already reversed; when it did not, they are told the drawer moved and to try again,
    /// because nothing was written and the expense is still open.
    /// </summary>
    [Fact]
    public async Task The_loser_of_a_drawer_race_is_told_the_drawer_changed_and_to_try_again()
    {
        await using var db = NewDb();
        var day = new BusinessDay(new DateOnly(2026, 12, 8));
        var paying = day.OpenShift(Staff, 100m);
        var entry = DrawerExpense(day, paying);
        db.Shifts.Add(paying);
        db.ExpenseEntries.Add(entry);
        await db.SaveChangesAsync();

        var reversed = await HandlerFor(db, new LosingUnitOfWork(() => { }))
            .ReverseAsync(new ReverseExpenseEntryCommand(Admin, entry.Id, "CI: reverse it"));

        Assert.False(reversed.IsSuccess);
        Assert.Contains("The drawer changed at the same moment this reversal was being saved", reversed.Error);
        Assert.DoesNotContain("already reversed", reversed.Error);
    }

    [Fact]
    public async Task The_loser_is_told_the_expense_is_already_reversed_when_the_row_landed_first()
    {
        var name = Guid.NewGuid().ToString("N");
        await using var db = NewDb(name);
        var day = new BusinessDay(new DateOnly(2026, 12, 8));
        var paying = day.OpenShift(Staff, 100m);
        var entry = DrawerExpense(day, paying);
        db.Shifts.Add(paying);
        db.ExpenseEntries.Add(entry);
        await db.SaveChangesAsync();

        // The winning request writes its reversal row between this request's pre-check and its save, so the re-read in
        // the catch is what decides the message.
        var loser = new LosingUnitOfWork(() =>
        {
            using var winner = NewDb(name);
            var original = winner.ExpenseEntries.Single(e => e.Id == entry.Id);
            winner.ExpenseEntries.Add(ExpenseEntry.Reverse(original, Admin, "CI: the winner", cashTransactionId: null));
            winner.SaveChanges();
        });

        var reversed = await HandlerFor(db, loser).ReverseAsync(new ReverseExpenseEntryCommand(Admin, entry.Id, "CI: reverse it"));

        Assert.False(reversed.IsSuccess);
        Assert.Contains("This expense is already reversed", reversed.Error);
    }
}
