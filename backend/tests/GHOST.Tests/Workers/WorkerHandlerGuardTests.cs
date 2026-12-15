using GHOST.Application.Abstractions.Auditing;
using GHOST.Application.Abstractions.Persistence;
using GHOST.Application.Common.Exceptions;
using GHOST.Application.Expenses;
using GHOST.Application.Workers;
using GHOST.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace GHOST.Tests.Workers;

/// <summary>
/// The guards on the workers page that decide whether a person exists, whether a name may change, and whether money may
/// leave a drawer. The owner's workstream (7 Dec 2026) asked for this code to be covered before it is accepted, and these
/// are the paths a cashier reaches by tapping twice, by sending a long key, or by opening a second shift: each one is
/// asserted by its own message and by what the drawer and the tables hold afterwards.
///
/// Nothing here changes a product rule. Every test drives the real handler; where a refusal can only come from a store
/// that loses a race, the store is scripted to lose it, so the handler's own answer is what is being read.
/// </summary>
public sealed class WorkerHandlerGuardTests
{
    private static readonly Guid Admin = Guid.NewGuid();
    private static readonly Guid Cashier = Guid.NewGuid();
    private static readonly DateOnly Day = new(2026, 12, 7);

    private static WorkersHandler Handler(
        IWorkerStore store,
        IShiftRepository shifts,
        IUnitOfWork? unitOfWork = null,
        IAuditTrail? audit = null,
        IExpenseQueries? expenses = null)
        => new(store, shifts, unitOfWork ?? new CountingUnitOfWork(), audit ?? new RecordingAudit(),
            new NoAttendanceStore(), expenses ?? new NoExpenses());

    private sealed class ConflictUnitOfWork : IUnitOfWork
    {
        public Task<int> SaveChangesAsync(CancellationToken ct = default)
            => throw new PersistenceConflictException("This record was changed by another request.");
    }

    // ---------------------------------------------------------------- renaming a person

    [Fact]
    public async Task Renaming_needs_an_acting_user()
    {
        var store = new FakeWorkerStore();
        var worker = Worker.Create("محمود صبري", Admin);
        store.Workers.Add(worker);

        var result = await Handler(store, new FakeShiftRepository()).RenameAsync(worker.Id, "سالي", Guid.Empty);

        Assert.False(result.IsSuccess);
        Assert.Equal("The acting user is required.", result.Error);
        Assert.Equal("محمود صبري", store.Workers.Single().Name);
    }

    [Fact]
    public async Task Renaming_a_person_who_is_not_there_is_refused()
    {
        var result = await Handler(new FakeWorkerStore(), new FakeShiftRepository()).RenameAsync(Guid.NewGuid(), "سالي", Admin);

        Assert.False(result.IsSuccess);
        Assert.Equal("The worker was not found.", result.Error);
    }

    [Fact]
    public async Task Renaming_refuses_a_blank_name_and_leaves_the_stored_name_alone()
    {
        var world = WorkerTestWorld.New();
        var worker = await world.AddWorkerAsync("محمود صبري");

        var result = await world.Handler.RenameAsync(worker.Id, "   ", Admin);

        Assert.False(result.IsSuccess);
        Assert.Contains("name is required", result.Error);
        await using var db = world.NewContext();
        Assert.Equal("محمود صبري", (await db.Workers.SingleAsync(w => w.Id == worker.Id)).Name);
    }

    [Fact]
    public async Task Renaming_a_person_saves_the_new_name_and_is_audited()
    {
        var world = WorkerTestWorld.New();
        var worker = await world.AddWorkerAsync("محمود");

        var result = await world.Handler.RenameAsync(worker.Id, "محمود صبري", Admin);

        Assert.True(result.IsSuccess, result.Error);
        Assert.Equal("محمود صبري", result.Value!.Name);
        Assert.True(world.Audit.Has("Worker.Renamed"));
        await using var db = world.NewContext();
        Assert.Equal("محمود صبري", (await db.Workers.SingleAsync(w => w.Id == worker.Id)).Name);
    }

    [Fact]
    public async Task A_rename_that_loses_a_race_is_reported_not_thrown()
    {
        var store = new FakeWorkerStore();
        var worker = Worker.Create("محمود صبري", Admin);
        store.Workers.Add(worker);

        var result = await Handler(store, new FakeShiftRepository(), new ConflictUnitOfWork())
            .RenameAsync(worker.Id, "سالي", Admin);

        Assert.False(result.IsSuccess);
        Assert.Contains("another request", result.Error);
    }

    // ---------------------------------------------------------------- adding a person

    [Fact]
    public async Task Adding_a_person_needs_an_acting_user()
    {
        var result = await Handler(new FakeWorkerStore(), new FakeShiftRepository()).CreateAsync("سالي", null, Guid.Empty);

        Assert.False(result.IsSuccess);
        Assert.Equal("The acting user is required.", result.Error);
    }

    [Fact]
    public async Task Adding_a_person_for_a_staff_account_that_does_not_exist_is_refused()
    {
        var store = new FakeWorkerStore { UserExists = false };

        var result = await Handler(store, new FakeShiftRepository()).CreateAsync("سالي", Guid.NewGuid(), Admin);

        Assert.False(result.IsSuccess);
        Assert.Equal("The linked staff account was not found.", result.Error);
        Assert.Empty(store.Workers);
    }

    [Fact]
    public async Task Adding_a_person_for_an_account_already_linked_is_refused()
    {
        var store = new FakeWorkerStore { UserAlreadyLinked = true };

        var result = await Handler(store, new FakeShiftRepository()).CreateAsync("سالي", Guid.NewGuid(), Admin);

        Assert.False(result.IsSuccess);
        Assert.Equal("This staff account is already linked to a person.", result.Error);
        Assert.Empty(store.Workers);
    }

    [Fact]
    public async Task Adding_a_person_without_a_name_is_refused()
    {
        var result = await Handler(new FakeWorkerStore(), new FakeShiftRepository()).CreateAsync("   ", null, Admin);

        Assert.False(result.IsSuccess);
        Assert.Contains("name is required", result.Error);
    }

    [Fact]
    public async Task Adding_a_name_that_is_already_on_the_list_returns_that_person_and_adds_nothing()
    {
        var world = WorkerTestWorld.New();
        var existing = await world.AddWorkerAsync("محمود صبري");

        var result = await world.Handler.CreateAsync("محمود صبري", null, Admin);

        Assert.True(result.IsSuccess, result.Error);
        Assert.Equal(existing.Id, result.Value!.Id);
        await using var db = world.NewContext();
        Assert.Single(db.Workers);
    }

    [Fact]
    public async Task Adding_a_hidden_persons_name_brings_them_back_with_their_history()
    {
        var world = WorkerTestWorld.New();
        var hidden = await world.AddWorkerAsync("محمود صبري");
        Assert.True((await world.Handler.DeactivateAsync(hidden.Id, Admin)).IsSuccess);

        var result = await world.Handler.CreateAsync("محمود صبري", null, Admin);

        Assert.True(result.IsSuccess, result.Error);
        Assert.Equal(hidden.Id, result.Value!.Id);
        Assert.True(world.Audit.Has("Worker.Reactivated"));
        await using var db = world.NewContext();
        var row = await db.Workers.SingleAsync();
        Assert.Equal(hidden.Id, row.Id);
        Assert.True(row.IsActive);
    }

    [Fact]
    public async Task A_hidden_person_that_cannot_be_read_back_is_reported_instead_of_revived()
    {
        // The name is taken by a hidden row the write path can see but a read cannot: the handler must say so rather than
        // save a second person with the same name.
        var store = new FakeWorkerStore { GetOverride = _ => null };
        store.Workers.Add(Worker.Create("محمود صبري", Admin));
        store.Workers[0].Deactivate();

        var result = await Handler(store, new FakeShiftRepository()).CreateAsync("محمود صبري", null, Admin);

        Assert.False(result.IsSuccess);
        Assert.Equal("Worker was not found.", result.Error);
        Assert.Single(store.Workers);
    }

    [Fact]
    public async Task A_new_person_that_another_request_saved_first_returns_that_person()
    {
        // The name missed on the first read, then the insert lost the unique index to a request that got there first.
        var store = new FakeWorkerStore { AddFails = new PersistenceConflictException("duplicate name") };
        var winner = Worker.Create("محمود صبري", Admin);
        store.FindResults.Enqueue(null);
        store.FindResults.Enqueue(winner);

        var result = await Handler(store, new FakeShiftRepository()).CreateAsync("محمود صبري", null, Admin);

        Assert.True(result.IsSuccess, result.Error);
        Assert.Equal(winner.Id, result.Value!.Id);
        Assert.Empty(store.Workers);
    }

    [Fact]
    public async Task A_new_person_that_conflicts_with_nothing_readable_is_reported()
    {
        var store = new FakeWorkerStore { AddFails = new PersistenceConflictException("duplicate name") };
        store.FindResults.Enqueue(null);
        store.FindResults.Enqueue(null);

        var result = await Handler(store, new FakeShiftRepository()).CreateAsync("محمود صبري", null, Admin);

        Assert.False(result.IsSuccess);
        Assert.Equal("The worker could not be saved. Try again.", result.Error);
    }

    // ---------------------------------------------------------------- a withdrawal out of the drawer

    [Fact]
    public async Task A_withdrawal_needs_an_acting_user()
    {
        var store = new FakeWorkerStore();
        var worker = Worker.Create("محمود صبري", Admin);
        store.Workers.Add(worker);

        var result = await Handler(store, new FakeShiftRepository())
            .RecordWithdrawalAsync(new RecordWorkerWithdrawalCommand(worker.Id, 100m, Guid.Empty, null, null));

        Assert.False(result.IsSuccess);
        Assert.Equal("The acting user is required.", result.Error);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-25)]
    [InlineData(10.005)]
    public async Task A_withdrawal_amount_must_be_positive_with_two_decimals(decimal amount)
    {
        var store = new FakeWorkerStore();
        var worker = Worker.Create("محمود صبري", Admin);
        store.Workers.Add(worker);

        var result = await Handler(store, new FakeShiftRepository())
            .RecordWithdrawalAsync(new RecordWorkerWithdrawalCommand(worker.Id, amount, Cashier, null, null));

        Assert.False(result.IsSuccess);
        Assert.Equal("The amount must be greater than zero with at most two decimal places.", result.Error);
        Assert.Empty(store.Withdrawals);
    }

    [Fact]
    public async Task A_withdrawal_key_longer_than_the_column_is_refused()
    {
        var store = new FakeWorkerStore();
        var worker = Worker.Create("محمود صبري", Admin);
        store.Workers.Add(worker);
        var tooLong = new string('k', WorkersHandler.MaxClientKeyLength + 1);

        var result = await Handler(store, new FakeShiftRepository())
            .RecordWithdrawalAsync(new RecordWorkerWithdrawalCommand(worker.Id, 100m, Cashier, null, tooLong));

        Assert.False(result.IsSuccess);
        Assert.Contains("cannot exceed", result.Error);
        Assert.Empty(store.Withdrawals);
    }

    [Fact]
    public async Task A_withdrawal_for_a_person_who_is_not_there_is_refused()
    {
        var result = await Handler(new FakeWorkerStore(), new FakeShiftRepository())
            .RecordWithdrawalAsync(new RecordWorkerWithdrawalCommand(Guid.NewGuid(), 100m, Cashier, null, null));

        Assert.False(result.IsSuccess);
        Assert.Equal("Worker was not found.", result.Error);
    }

    [Fact]
    public async Task A_withdrawal_for_a_hidden_person_is_refused()
    {
        var world = WorkerTestWorld.New();
        await world.OpenShiftAsync(Day, Cashier, 500m);
        var worker = await world.AddWorkerAsync("محمود صبري");
        Assert.True((await world.Handler.DeactivateAsync(worker.Id, Admin)).IsSuccess);

        var result = await world.Handler.RecordWithdrawalAsync(new RecordWorkerWithdrawalCommand(worker.Id, 100m, Cashier, null, null));

        Assert.False(result.IsSuccess);
        Assert.Equal("Worker was not found.", result.Error);
        Assert.Empty(await world.WithdrawalsAsync());
        Assert.Equal(500m, await world.ExpectedCashAsync((await world.NewContext().Shifts.SingleAsync()).Id));
    }

    [Fact]
    public async Task The_same_withdrawal_sent_twice_returns_the_first_one_and_moves_the_cash_once()
    {
        var world = WorkerTestWorld.New();
        var shift = await world.OpenShiftAsync(Day, Cashier, 500m);
        var worker = await world.AddWorkerAsync("محمود صبري");

        var first = await world.Handler.RecordWithdrawalAsync(new RecordWorkerWithdrawalCommand(worker.Id, 100m, Cashier, "سلفة", "tap-1"));
        var again = await world.Handler.RecordWithdrawalAsync(new RecordWorkerWithdrawalCommand(worker.Id, 100m, Cashier, "سلفة", "tap-1"));

        Assert.True(first.IsSuccess, first.Error);
        Assert.True(again.IsSuccess, again.Error);
        Assert.Equal(first.Value!.Id, again.Value!.Id);
        Assert.Single(await world.WithdrawalsAsync());
        Assert.Equal(400m, await world.ExpectedCashAsync(shift.Id));
    }

    [Fact]
    public async Task A_key_already_used_for_a_different_amount_is_refused()
    {
        var world = WorkerTestWorld.New();
        var shift = await world.OpenShiftAsync(Day, Cashier, 500m);
        var worker = await world.AddWorkerAsync("محمود صبري");
        Assert.True((await world.Handler.RecordWithdrawalAsync(new RecordWorkerWithdrawalCommand(worker.Id, 100m, Cashier, null, "tap-2"))).IsSuccess);

        var reused = await world.Handler.RecordWithdrawalAsync(new RecordWorkerWithdrawalCommand(worker.Id, 50m, Cashier, null, "tap-2"));

        Assert.False(reused.IsSuccess);
        Assert.Equal("This idempotency key was already used for a different withdrawal.", reused.Error);
        Assert.Single(await world.WithdrawalsAsync());
        Assert.Equal(400m, await world.ExpectedCashAsync(shift.Id));
    }

    [Fact]
    public async Task A_withdrawal_needs_exactly_one_open_shift_of_the_caller()
    {
        var store = new FakeWorkerStore();
        var worker = Worker.Create("محمود صبري", Admin);
        store.Workers.Add(worker);
        var noShift = new FakeShiftRepository();
        var twoShifts = new FakeShiftRepository();
        twoShifts.Open.Add(new BusinessDay(Day).OpenShift(Cashier, 500m));
        twoShifts.Open.Add(new BusinessDay(Day).OpenShift(Cashier, 300m));

        var withoutOne = await Handler(store, noShift)
            .RecordWithdrawalAsync(new RecordWorkerWithdrawalCommand(worker.Id, 100m, Cashier, null, null));
        var withTwo = await Handler(store, twoShifts)
            .RecordWithdrawalAsync(new RecordWorkerWithdrawalCommand(worker.Id, 100m, Cashier, null, null));

        Assert.False(withoutOne.IsSuccess);
        Assert.False(withTwo.IsSuccess);
        Assert.Contains("exactly one open shift", withoutOne.Error);
        Assert.Contains("exactly one open shift", withTwo.Error);
        Assert.Empty(store.Withdrawals);
    }

    [Fact]
    public async Task A_withdrawal_bigger_than_the_drawer_is_refused_and_moves_nothing()
    {
        var world = WorkerTestWorld.New();
        var shift = await world.OpenShiftAsync(Day, Cashier, 50m);
        var worker = await world.AddWorkerAsync("محمود صبري");

        var result = await world.Handler.RecordWithdrawalAsync(new RecordWorkerWithdrawalCommand(worker.Id, 100m, Cashier, null, null));

        Assert.False(result.IsSuccess);
        Assert.Contains("cash", result.Error, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(await world.WithdrawalsAsync());
        // Opening the drawer is the only movement on it: the refused withdrawal left no row of its own.
        Assert.DoesNotContain(await world.CashMovementsAsync(shift.Id), m => m.Category == "WorkerWithdrawal");
        Assert.Equal(50m, await world.ExpectedCashAsync(shift.Id));
    }

    [Fact]
    public async Task A_withdrawal_that_loses_a_race_while_saving_is_reported()
    {
        var store = new FakeWorkerStore { AddWithdrawalFails = new PersistenceConflictException("duplicate") };
        var worker = Worker.Create("محمود صبري", Admin);
        store.Workers.Add(worker);
        var shifts = new FakeShiftRepository();
        shifts.Open.Add(new BusinessDay(Day).OpenShift(Cashier, 500m));

        var result = await Handler(store, shifts, new ConflictUnitOfWork())
            .RecordWithdrawalAsync(new RecordWorkerWithdrawalCommand(worker.Id, 100m, Cashier, null, null));

        Assert.False(result.IsSuccess);
        Assert.Equal("This withdrawal conflicts with an existing record. Refresh and try again.", result.Error);
    }

    [Fact]
    public async Task A_key_already_used_for_a_different_person_is_refused()
    {
        var world = WorkerTestWorld.New();
        await world.OpenShiftAsync(Day, Cashier, 500m);
        var mahmoud = await world.AddWorkerAsync("محمود صبري");
        var saly = await world.AddWorkerAsync("سالي");
        Assert.True((await world.Handler.RecordWithdrawalAsync(new RecordWorkerWithdrawalCommand(mahmoud.Id, 100m, Cashier, null, "tap-3"))).IsSuccess);

        var reused = await world.Handler.RecordWithdrawalAsync(new RecordWorkerWithdrawalCommand(saly.Id, 100m, Cashier, null, "tap-3"));

        Assert.False(reused.IsSuccess);
        Assert.Equal("This idempotency key was already used for a different withdrawal.", reused.Error);
        Assert.Single(await world.WithdrawalsAsync());
    }

    [Fact]
    public async Task A_reversal_still_works_when_the_person_was_removed_from_the_list()
    {
        // The withdrawal stays in the ledger after the person is gone, and the money still has to go back: the reversal
        // names whoever it can and does not refuse because the name is no longer readable.
        var store = new FakeWorkerStore { GetOverride = _ => null };
        var worker = Worker.Create("محمود صبري", Admin);
        store.Workers.Add(worker);
        var shift = new BusinessDay(Day).OpenShift(Cashier, 500m);
        var shifts = new FakeShiftRepository();
        shifts.Stored.Add(shift);
        var original = WorkerWithdrawal.Record(worker.Id, 100m, shift.Id, Guid.NewGuid(), Cashier, null, null);
        store.Withdrawals.Add(original);

        var result = await Handler(store, shifts).ReverseWithdrawalAsync(original.Id, "خطأ", Admin);

        Assert.True(result.IsSuccess, result.Error);
        Assert.Equal(2, store.Withdrawals.Count);
        Assert.Equal(600m, shift.ExpectedCash);
    }

    [Fact]
    public async Task A_reversal_that_loses_a_race_is_reported()
    {
        var store = new FakeWorkerStore { AddWithdrawalFails = new PersistenceConflictException("duplicate") };
        var worker = Worker.Create("محمود صبري", Admin);
        store.Workers.Add(worker);
        var shift = new BusinessDay(Day).OpenShift(Cashier, 500m);
        var shifts = new FakeShiftRepository();
        shifts.Stored.Add(shift);
        var original = WorkerWithdrawal.Record(worker.Id, 100m, shift.Id, Guid.NewGuid(), Cashier, null, null);
        store.Withdrawals.Add(original);

        var result = await Handler(store, shifts, new ConflictUnitOfWork()).ReverseWithdrawalAsync(original.Id, "خطأ", Admin);

        Assert.False(result.IsSuccess);
        Assert.Equal("This withdrawal was already reversed or the drawer changed. Refresh and try again.", result.Error);
    }

    [Fact]
    public async Task A_wage_can_change_in_a_month_whose_salary_is_not_paid_yet()
    {
        var store = new FakeWorkerStore();
        var account = Guid.NewGuid();
        var worker = Worker.Create("محمود صبري", Admin, account);
        store.Workers.Add(worker);
        var expenses = new FakeExpenses();
        expenses.SalaryRows[worker.Id] = new SalaryRow(account, worker.Id, "محمود صبري", 5000m, 5000m, 0m, 0m, 5000m);

        var result = await Handler(store, new FakeShiftRepository(), expenses: expenses)
            .SetWageAsync(worker.Id, 6000m, "2026-12-01", Admin);

        Assert.True(result.IsSuccess, result.Error);
        var wage = Assert.Single(store.Wages);
        Assert.Equal(6000m, wage.MonthlySalary);
    }

    // ---------------------------------------------------------------- the staff card's own list

    [Fact]
    public async Task The_staff_list_is_empty_without_exactly_one_open_shift_of_the_caller()
    {
        var store = new FakeWorkerStore();
        var none = new FakeShiftRepository();
        var two = new FakeShiftRepository();
        two.Open.Add(new BusinessDay(Day).OpenShift(Cashier, 500m));
        two.Open.Add(new BusinessDay(Day).OpenShift(Cashier, 300m));

        Assert.Empty(await Handler(store, none).ListMineAsync(Cashier));
        Assert.Empty(await Handler(store, two).ListMineAsync(Cashier));
    }

    // ---------------------------------------------------------------- wages and days

    [Fact]
    public async Task A_wage_that_loses_a_race_is_reported_and_says_which_date()
    {
        var store = new FakeWorkerStore { AddWageFails = new PersistenceConflictException("duplicate") };
        var worker = Worker.Create("محمود صبري", Admin);
        store.Workers.Add(worker);

        var result = await Handler(store, new FakeShiftRepository(), new ConflictUnitOfWork())
            .SetWageAsync(worker.Id, 5000m, "2026-12-01", Admin);

        Assert.False(result.IsSuccess);
        Assert.Equal("A wage already starts on that date. Refresh and try again.", result.Error);
        Assert.Empty(store.Wages);
    }

    [Fact]
    public async Task Days_for_a_person_who_is_not_there_are_refused()
    {
        var result = await Handler(new FakeWorkerStore(), new FakeShiftRepository()).SetDaysAsync(Guid.NewGuid(), "2026-12", 20m, Admin);

        Assert.False(result.IsSuccess);
        Assert.Equal("Worker was not found.", result.Error);
    }

    [Fact]
    public async Task Days_that_lose_a_race_are_reported()
    {
        var store = new FakeWorkerStore { AddDaysFails = new PersistenceConflictException("duplicate") };
        var worker = Worker.Create("محمود صبري", Admin);
        store.Workers.Add(worker);

        var result = await Handler(store, new FakeShiftRepository(), new ConflictUnitOfWork())
            .SetDaysAsync(worker.Id, "2026-12", 20m, Admin);

        Assert.False(result.IsSuccess);
        Assert.Equal("The days changed meanwhile. Refresh and try again.", result.Error);
        Assert.Empty(store.Days);
    }
}
