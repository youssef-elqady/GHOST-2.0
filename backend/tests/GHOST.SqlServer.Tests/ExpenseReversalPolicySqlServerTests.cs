using GHOST.Application.BusinessDays.OpenShift;
using GHOST.Application.Cash;
using GHOST.Application.Expenses;
using GHOST.Application.Reports;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Infrastructure.Persistence;
using GHOST.Infrastructure.Persistence.Repositories;
using Microsoft.EntityFrameworkCore;

namespace GHOST.SqlServer.Tests;

/// <summary>
/// The owner's decision of 8 Dec 2026, in his words: the supplier-payment reversal policy applies to expense reversals.
/// Money that left the drawer comes back into the drawer as its own movement; exactly one open drawer is required or the
/// reversal is refused whole; no duplicate and no concurrent double reversal; the original collection row and the audit
/// trail are never touched; and the reports must not read a reversed amount as money still out of the drawer.
/// </summary>
public sealed class ExpenseReversalPolicySqlServerTests : IAsyncLifetime
{
    private readonly Xunit.Abstractions.ITestOutputHelper _output;
    public ExpenseReversalPolicySqlServerTests(Xunit.Abstractions.ITestOutputHelper output) => _output = output;
    public Task InitializeAsync() => ScratchDb.EnterAsync();
    public Task DisposeAsync() => ScratchDb.LeaveAsync();

    private static TreasuryHandler TreasuryFor(GHOSTDbContext db)
        => new(new ShiftRepository(db), new TreasuryRepository(db), new UnitOfWork(db), new AuditTrail(db), new SqlWriteTransaction(db));

    private static ExpensesHandler ExpensesFor(GHOSTDbContext db)
        => new(new MoneyLedgerRepository(db), new ShiftRepository(db), new UnitOfWork(db), new AuditTrail(db), new AdminPayableStore(db), TreasuryFor(db), writeTransaction: new SqlWriteTransaction(db));

    private static Task<decimal> DrawerAsync(GHOSTDbContext db, Guid shiftId)
        => new ShiftRepository(db).GetWithCashAsync(shiftId).ContinueWith(t => t.Result!.ExpectedCash);

    private static Task<Guid> PayAsync(GHOSTDbContext db, Guid admin, MoneySource source, decimal amount, string category = "كهرباء")
        => ExpensesFor(db).RecordAsync(new RecordExpenseEntryCommand(
                admin, category, amount, DateTimeOffset.UtcNow, source, null, "CI: reversal policy", null))
            .ContinueWith(t =>
            {
                Assert.True(t.Result.IsSuccess, t.Result.Error);
                return t.Result.Value!.ExpenseId;
            });

    /// <summary>Point 1: an expense paid out of the drawer comes back into the open drawer as its own movement.</summary>
    [ScratchFact]
    public async Task An_expense_paid_from_the_drawer_returns_to_the_open_drawer()
    {
        var (admin, _, shiftId) = await ScratchDb.SeedOpenShiftAsync(100m);
        Guid expenseId;
        await using (var db = ScratchDb.NewContext())
        {
            expenseId = await PayAsync(db, admin, MoneySource.Drawer, 40m);
            Assert.Equal(60m, await DrawerAsync(db, shiftId));
        }

        await using (var db = ScratchDb.NewContext())
        {
            var reversed = await ExpensesFor(db).ReverseAsync(new ReverseExpenseEntryCommand(admin, expenseId, "CI: reverse it"));
            Assert.True(reversed.IsSuccess, reversed.Error);
        }

        await using var read = ScratchDb.NewContext();
        var shift = await new ShiftRepository(read).GetWithCashAsync(shiftId);
        Assert.Equal(100m, shift!.ExpectedCash);
        var back = Assert.Single(shift.CashTransactions, c => c.SourceId == expenseId && c.Direction == CashDirection.In);
        Assert.Equal(CashTransactionType.Adjustment, back.Type);
        Assert.Equal(40m, back.Amount);
        // The original expense row is untouched and the reversal is its own row pointing at it.
        var original = await read.ExpenseEntries.SingleAsync(e => e.Id == expenseId);
        Assert.Null(original.ReversalOfId);
        Assert.Equal(40m, original.Amount);
        Assert.Equal(1, await read.ExpenseEntries.CountAsync(e => e.ReversalOfId == expenseId));
    }

    /// <summary>Point 1 through the treasury: paid while a shift was open, it rode that drawer, so it comes back to it.</summary>
    [ScratchFact]
    public async Task An_expense_paid_from_the_treasury_with_a_shift_open_returns_to_the_open_drawer()
    {
        var (admin, _, shiftId) = await ScratchDb.SeedOpenShiftAsync(100m);
        Guid expenseId;
        await using (var db = ScratchDb.NewContext())
        {
            expenseId = await PayAsync(db, admin, MoneySource.Treasury, 40m);
            Assert.Equal(60m, await DrawerAsync(db, shiftId));
        }

        await using (var db = ScratchDb.NewContext())
        {
            var reversed = await ExpensesFor(db).ReverseAsync(new ReverseExpenseEntryCommand(admin, expenseId, "CI: reverse it"));
            Assert.True(reversed.IsSuccess, reversed.Error);
        }

        await using var read = ScratchDb.NewContext();
        Assert.Equal(100m, await DrawerAsync(read, shiftId));
        // Point 6: the collection row the settlement wrote is still there, untouched.
        var draw = await read.Set<TreasuryDraw>().AsNoTracking()
            .SingleAsync(d => d.IdempotencyKey != null && d.IdempotencyKey.EndsWith(expenseId.ToString()));
        Assert.Equal(40m, draw.Amount);
    }

    /// <summary>
    /// Points 2 and 3 for the treasury case with no cash row: paid with no shift open, the money came off the closed
    /// drawer's remainder. The reversal still needs exactly one open drawer, and it puts the money back into it.
    /// </summary>
    [ScratchFact]
    public async Task A_treasury_expense_with_no_cash_row_returns_to_the_one_open_drawer()
    {
        var (admin, staff, shiftId) = await ScratchDb.SeedOpenShiftAsync(100m);
        await using (var db = ScratchDb.NewContext())
        {
            var shift = await db.Shifts.FirstAsync(s => s.Id == shiftId);
            shift.Close(100m, "CI: counted at close");
            await db.SaveChangesAsync();
        }

        Guid expenseId;
        decimal poolAfterPayment;
        await using (var db = ScratchDb.NewContext())
        {
            var paid = await ExpensesFor(db).RecordAsync(new RecordExpenseEntryCommand(
                admin, "كهرباء", 40m, DateTimeOffset.UtcNow, MoneySource.Treasury, null, "CI: no shift open", null));
            Assert.True(paid.IsSuccess, paid.Error);
            expenseId = paid.Value!.ExpenseId;
            // No cash row: the money left the closed drawer's remainder instead.
            Assert.Null(paid.Value.CashTransactionId);
            poolAfterPayment = (await TreasuryFor(db).GetPoolAsync()).Value!.PoolTotal;
            Assert.Equal(60m, poolAfterPayment);
        }

        await using (var db = ScratchDb.NewContext())
        {
            var shifts = new ShiftRepository(db);
            var dayId = await db.Shifts.Where(s => s.Id == shiftId).Select(s => s.BusinessDayId).FirstAsync();
            var opened = await new OpenShiftHandler(new BusinessDayRepository(db), new UnitOfWork(db), new AuditTrail(db), null, shifts)
                .HandleAsync(new OpenShiftCommand(dayId, staff, poolAfterPayment));
            Assert.True(opened.IsSuccess, opened.Error);

            var reversed = await ExpensesFor(db).ReverseAsync(new ReverseExpenseEntryCommand(admin, expenseId, "CI: reverse it"));
            Assert.True(reversed.IsSuccess, reversed.Error);
            // The drawer opened on the 60 that was left and got the 40 back: it now holds 100.
            Assert.Equal(100m, (await shifts.GetWithCashAsync(opened.Value))!.ExpectedCash);
        }
    }

    /// <summary>Point 2: with no open shift the reversal is refused whole - no reversal row, no cash movement.</summary>
    [ScratchFact]
    public async Task Reversing_with_no_open_shift_is_refused_and_writes_nothing()
    {
        var (admin, _, shiftId) = await ScratchDb.SeedOpenShiftAsync(100m);
        Guid expenseId;
        await using (var db = ScratchDb.NewContext())
        {
            expenseId = await PayAsync(db, admin, MoneySource.Drawer, 40m);
            var shift = await db.Shifts.FirstAsync(s => s.Id == shiftId);
            shift.Close(60m, "CI: counted at close");
            await db.SaveChangesAsync();
        }

        await using (var db = ScratchDb.NewContext())
        {
            var reversed = await ExpensesFor(db).ReverseAsync(new ReverseExpenseEntryCommand(admin, expenseId, "CI: reverse it"));
            Assert.False(reversed.IsSuccess);
            Assert.Contains("No shift is open to take the money back into", reversed.Error);
        }

        await using var read = ScratchDb.NewContext();
        Assert.Equal(0, await read.ExpenseEntries.CountAsync(e => e.ReversalOfId == expenseId));
        Assert.Equal(60m, await new ShiftRepository(read).CashInDrawerNowAsync());
        var shiftRows = await new ShiftRepository(read).GetWithCashAsync(shiftId);
        Assert.DoesNotContain(shiftRows!.CashTransactions, c => c.SourceId == expenseId && c.Direction == CashDirection.In);
    }

    // The two-open-shift cases the owner named cannot be built here: the schema holds a unique filtered index on
    // Shifts.Status ("Single physical cash register: at most one open shift globally"), so SQL Server refuses a second
    // open shift. Those branches are covered by ExpenseReversalDrawerRuleTests on an in-memory database, where the
    // relational constraint does not apply.

    /// <summary>Point 5: a duplicate and two concurrent reversals leave exactly one reversal and one cash movement.</summary>
    [ScratchFact]
    public async Task Two_concurrent_reversals_leave_exactly_one_reversal_and_one_cash_movement()
    {
        var (admin, _, shiftId) = await ScratchDb.SeedOpenShiftAsync(100m);
        Guid expenseId;
        await using (var db = ScratchDb.NewContext()) expenseId = await PayAsync(db, admin, MoneySource.Drawer, 40m);

        async Task<bool> ReverseOnceAsync()
        {
            await using var db = ScratchDb.NewContext();
            var result = await ExpensesFor(db).ReverseAsync(new ReverseExpenseEntryCommand(admin, expenseId, "CI: reverse it"));
            return result.IsSuccess;
        }

        var results = await Task.WhenAll(ReverseOnceAsync(), ReverseOnceAsync());
        _output.WriteLine($"two concurrent reversals: {results.Count(r => r)} accepted, {results.Count(r => !r)} refused");

        await using var read = ScratchDb.NewContext();
        Assert.Single(results, r => r);
        Assert.Equal(1, await read.ExpenseEntries.CountAsync(e => e.ReversalOfId == expenseId));
        var shift = await new ShiftRepository(read).GetWithCashAsync(shiftId);
        Assert.Single(shift!.CashTransactions, c => c.SourceId == expenseId && c.Direction == CashDirection.In);
        Assert.Equal(100m, shift.ExpectedCash);

        // A third attempt after the fact is refused with the plain message, not a database error.
        await using (var db = ScratchDb.NewContext())
        {
            var again = await ExpensesFor(db).ReverseAsync(new ReverseExpenseEntryCommand(admin, expenseId, "CI: again"));
            Assert.False(again.IsSuccess);
            Assert.Contains("already reversed", again.Error);
        }
    }

    /// <summary>
    /// Point 7: the shift report must not read a reversed amount as money still out of the drawer, even when the
    /// reversal landed in a later shift than the one that paid.
    /// </summary>
    [ScratchFact]
    public async Task The_shift_report_nets_a_reversal_that_landed_in_a_later_shift()
    {
        var (admin, staff, firstShiftId) = await ScratchDb.SeedOpenShiftAsync(100m);
        Guid expenseId;
        Guid secondShiftId;

        await using (var db = ScratchDb.NewContext())
        {
            expenseId = await PayAsync(db, admin, MoneySource.Drawer, 40m);
            var first = await db.Shifts.FirstAsync(s => s.Id == firstShiftId);
            first.Close(60m, "CI: counted at close");
            await db.SaveChangesAsync();

            var shifts = new ShiftRepository(db);
            var dayId = await db.Shifts.Where(s => s.Id == firstShiftId).Select(s => s.BusinessDayId).FirstAsync();
            var opened = await new OpenShiftHandler(new BusinessDayRepository(db), new UnitOfWork(db), new AuditTrail(db), null, shifts)
                .HandleAsync(new OpenShiftCommand(dayId, staff, 60m));
            Assert.True(opened.IsSuccess, opened.Error);
            secondShiftId = opened.Value;

            var reversed = await ExpensesFor(db).ReverseAsync(new ReverseExpenseEntryCommand(admin, expenseId, "CI: reverse it"));
            Assert.True(reversed.IsSuccess, reversed.Error);
        }

        await using var read = ScratchDb.NewContext();
        var rows = await new ReportQueries(read).GetShiftReportAsync(DateTimeOffset.UtcNow.AddHours(-2), DateTimeOffset.UtcNow.AddHours(2));
        var firstRow = Assert.Single(rows, r => r.ShiftId == firstShiftId);
        var secondRow = Assert.Single(rows, r => r.ShiftId == secondShiftId);

        _output.WriteLine($"first shift expenses {firstRow.Expenses}, second shift expenses {secondRow.Expenses}, second shift expected cash {secondRow.ExpectedCash}");

        // The expense was 40 out of the first drawer and the reversal put it back into the second: across the two shifts
        // the expense column nets to zero, so no report reads the 40 as money still out of the drawer.
        Assert.Equal(0m, firstRow.Expenses + secondRow.Expenses);
        Assert.Equal(40m, firstRow.Expenses);
        Assert.Equal(-40m, secondRow.Expenses);
        // And the drawer that took the money back holds it.
        Assert.Equal(100m, secondRow.ExpectedCash);

        // One transaction, one drawer. The reversal row, the cash movement and the audit row all name the drawer that
        // took the money back; the link to the shift that paid is ReversalOfId, not a second ShiftId.
        var reversalRow = await read.ExpenseEntries.AsNoTracking().SingleAsync(e => e.ReversalOfId == expenseId);
        var secondShift = await new ShiftRepository(read).GetWithCashAsync(secondShiftId);
        var back = Assert.Single(secondShift!.CashTransactions, c => c.SourceId == expenseId && c.Direction == CashDirection.In);
        var audit = await read.AuditLogs.AsNoTracking()
            .SingleAsync(a => a.Action == "Expense.Reversed" && a.EntityId == reversalRow.Id.ToString());
        using var audited = System.Text.Json.JsonDocument.Parse(audit.NewValues!);
        var auditedShift = audited.RootElement.GetProperty("drawerShiftId").GetGuid();

        _output.WriteLine($"paying shift {firstShiftId}, receiving shift {secondShiftId}");
        _output.WriteLine($"reversal row shift {reversalRow.ShiftId}, cash movement shift {back.ShiftId}, audit drawer shift {auditedShift}");

        Assert.Equal(secondShiftId, reversalRow.ShiftId);
        Assert.Equal(secondShiftId, back.ShiftId);
        Assert.Equal(secondShiftId, auditedShift);
        Assert.NotEqual(firstShiftId, reversalRow.ShiftId);
        Assert.Equal(expenseId, reversalRow.ReversalOfId);
    }

    /// <summary>
    /// The audit row the reversal writes: one row, naming the original expense and its amount, the reversal amount, the
    /// cash movement, the drawer that received the money and the reason. It fails the moment the reversal stops writing
    /// one, which is what a missing row looked like until now - nothing anywhere noticed.
    /// </summary>
    [ScratchFact]
    public async Task The_reversal_writes_one_audit_row_that_names_the_expense_the_cash_the_drawer_and_the_reason()
    {
        var (admin, _, shiftId) = await ScratchDb.SeedOpenShiftAsync(100m);
        Guid expenseId;
        await using (var db = ScratchDb.NewContext()) expenseId = await PayAsync(db, admin, MoneySource.Drawer, 40m);

        Guid cashId;
        await using (var db = ScratchDb.NewContext())
        {
            var reversed = await ExpensesFor(db).ReverseAsync(new ReverseExpenseEntryCommand(admin, expenseId, "CI: the wrong heading"));
            Assert.True(reversed.IsSuccess, reversed.Error);
            cashId = reversed.Value!.CashTransactionId!.Value;
        }

        await using var read = ScratchDb.NewContext();
        var reversalRow = await read.ExpenseEntries.AsNoTracking().SingleAsync(e => e.ReversalOfId == expenseId);
        // Scoped to this reversal: the scratch database carries the reversals other tests wrote.
        var row = await read.AuditLogs.AsNoTracking()
            .SingleAsync(a => a.Action == "Expense.Reversed" && a.EntityId == reversalRow.Id.ToString());
        Assert.Equal("ExpenseEntry", row.EntityType);
        Assert.Equal(reversalRow.Id.ToString(), row.EntityId);

        using var doc = System.Text.Json.JsonDocument.Parse(row.NewValues!);
        var values = doc.RootElement;
        Assert.Equal(expenseId, values.GetProperty("originalExpenseId").GetGuid());
        Assert.Equal(40m, values.GetProperty("originalAmount").GetDecimal());
        Assert.Equal(40m, values.GetProperty("reversalAmount").GetDecimal());
        Assert.Equal(cashId, values.GetProperty("cashTransactionId").GetGuid());
        Assert.Equal(shiftId, values.GetProperty("drawerShiftId").GetGuid());
        Assert.Equal("CI: the wrong heading", values.GetProperty("reason").GetString());

        // The same reason in the other two places, so one reversal is not three stories.
        var shift = await new ShiftRepository(read).GetWithCashAsync(shiftId);
        var movement = Assert.Single(shift!.CashTransactions, c => c.Id == cashId);
        Assert.Equal("CI: the wrong heading", movement.Reason);
        Assert.Equal("CI: the wrong heading", reversalRow.Note);

        _output.WriteLine($"audit row: {row.NewValues}");
        _output.WriteLine($"cash movement reason: {movement.Reason}, reversal note: {reversalRow.Note}");
    }

    /// <summary>
    /// When nobody types a reason the three places that record one used to disagree: the note carried the expense id, the
    /// cash movement said only "عكس مصروف", and the audit row recorded null. They now carry the same string.
    /// </summary>
    [ScratchFact]
    public async Task When_nobody_types_a_reason_the_note_the_cash_movement_and_the_audit_all_carry_the_same_one()
    {
        var (admin, _, shiftId) = await ScratchDb.SeedOpenShiftAsync(100m);
        Guid expenseId;
        await using (var db = ScratchDb.NewContext()) expenseId = await PayAsync(db, admin, MoneySource.Drawer, 40m);
        await using (var db = ScratchDb.NewContext())
        {
            var reversed = await ExpensesFor(db).ReverseAsync(new ReverseExpenseEntryCommand(admin, expenseId, null));
            Assert.True(reversed.IsSuccess, reversed.Error);
        }

        var expected = $"عكس مصروف {expenseId}";
        await using var read = ScratchDb.NewContext();
        var reversalRow = await read.ExpenseEntries.AsNoTracking().SingleAsync(e => e.ReversalOfId == expenseId);
        var shift = await new ShiftRepository(read).GetWithCashAsync(shiftId);
        var movement = Assert.Single(shift!.CashTransactions, c => c.SourceId == expenseId && c.Direction == CashDirection.In);
        var audit = await read.AuditLogs.AsNoTracking()
            .SingleAsync(a => a.Action == "Expense.Reversed" && a.EntityId == reversalRow.Id.ToString());
        using var doc = System.Text.Json.JsonDocument.Parse(audit.NewValues!);
        var auditedReason = doc.RootElement.GetProperty("reason").GetString();

        _output.WriteLine($"note: {reversalRow.Note}");
        _output.WriteLine($"cash movement reason: {movement.Reason}");
        _output.WriteLine($"audit reason: {auditedReason}");

        Assert.Equal(expected, reversalRow.Note);
        Assert.Equal(expected, movement.Reason);
        Assert.Equal(expected, auditedReason);
        Assert.False(string.IsNullOrWhiteSpace(auditedReason));
    }

    /// <summary>
    /// A real row-version clash between two DIFFERENT expenses on one drawer: the loser's unit of work read the drawer
    /// before the winner saved, so its copy of the row version is stale. This is the path that ends in the "drawer
    /// changed" message rather than "already reversed", and until now no test produced it on SQL Server.
    /// </summary>
    [ScratchFact]
    public async Task Two_reversals_of_different_expenses_on_one_drawer_clash_on_the_row_version()
    {
        var (admin, _, shiftId) = await ScratchDb.SeedOpenShiftAsync(100m);
        Guid firstExpense, secondExpense;
        await using (var db = ScratchDb.NewContext())
        {
            firstExpense = await PayAsync(db, admin, MoneySource.Drawer, 40m, "كهرباء");
            secondExpense = await PayAsync(db, admin, MoneySource.Drawer, 25m, "مياه");
            Assert.Equal(35m, await DrawerAsync(db, shiftId));
        }

        // The second reversal's unit of work holds the drawer as it was before the first reversal saved.
        await using var stale = ScratchDb.NewContext();
        var held = await new ShiftRepository(stale).GetWithCashAsync(shiftId);
        Assert.Equal(35m, held!.ExpectedCash);

        await using (var db = ScratchDb.NewContext())
        {
            var first = await ExpensesFor(db).ReverseAsync(new ReverseExpenseEntryCommand(admin, firstExpense, "CI: first"));
            Assert.True(first.IsSuccess, first.Error);
        }

        var second = await ExpensesFor(stale).ReverseAsync(new ReverseExpenseEntryCommand(admin, secondExpense, "CI: second"));
        _output.WriteLine($"the reversal holding the stale drawer answered: {second.Error}");

        Assert.False(second.IsSuccess);
        Assert.Contains("The drawer changed at the same moment this reversal was being saved", second.Error);
        Assert.DoesNotContain("already reversed", second.Error);

        // Nothing was written, and the rows it tried to write are not left tracked for a later save to pick up.
        Assert.Empty(stale.ChangeTracker.Entries().Where(e => e.State == EntityState.Added));
        // Through the unit of work, which is what turns the provider's concurrency exception into the message above.
        await Assert.ThrowsAsync<GHOST.Application.Common.Exceptions.PersistenceConflictException>(
            () => new UnitOfWork(stale).SaveChangesAsync());

        await using var read = ScratchDb.NewContext();
        Assert.Equal(0, await read.ExpenseEntries.CountAsync(e => e.ReversalOfId == secondExpense));
        var firstReversal = await read.ExpenseEntries.AsNoTracking().SingleAsync(e => e.ReversalOfId == firstExpense);
        var shift = await new ShiftRepository(read).GetWithCashAsync(shiftId);
        Assert.Equal(75m, shift!.ExpectedCash);
        Assert.DoesNotContain(shift.CashTransactions, c => c.SourceId == secondExpense && c.Direction == CashDirection.In);
        // One audit row, for the reversal that was written; none at all for the one that was refused.
        Assert.Equal(1, await read.AuditLogs.CountAsync(a => a.Action == "Expense.Reversed" && a.EntityId == firstReversal.Id.ToString()));
        Assert.Equal(0, await read.AuditLogs.CountAsync(a => a.NewValues != null && a.NewValues.Contains(secondExpense.ToString())));
    }
}
