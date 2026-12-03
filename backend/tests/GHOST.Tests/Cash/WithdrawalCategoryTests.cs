using GHOST.Application.Cash;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Infrastructure.Persistence;
using GHOST.Infrastructure.Persistence.Repositories;
using Microsoft.EntityFrameworkCore;

namespace GHOST.Tests.Cash;

/// <summary>
/// The admin-defined withdrawal labels: staff can only take money out under a label the admin offers right now, and the
/// label is what the monthly totals group by, so a stopped or unknown label is refused before any money moves.
/// </summary>
public sealed class WithdrawalCategoryTests
{
    private static readonly Guid Admin = Guid.NewGuid();
    private static readonly Guid Staff = Guid.NewGuid();

    private static DbContextOptions<GHOSTDbContext> NewDatabase()
        => new DbContextOptionsBuilder<GHOSTDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString("N")).Options;

    private static WithdrawalCategoriesHandler NewHandler(GHOSTDbContext db)
        => new(new WithdrawalCategoryStore(db), new UnitOfWork(db));

    [Fact]
    public async Task Admin_creates_a_label_and_staff_see_it_offered()
    {
        var options = NewDatabase();
        await using var db = new GHOSTDbContext(options);

        var created = await NewHandler(db).CreateAsync("كهربا", Admin);

        Assert.True(created.IsSuccess, created.Error);
        Assert.Equal("كهربا", created.Value!.Name);
        Assert.True(created.Value.IsActive);

        var offered = await NewHandler(db).ListAsync(includeInactive: false);
        Assert.Single(offered);
        Assert.Equal("كهربا", offered[0].Name);
    }

    [Fact]
    public async Task A_duplicate_label_is_refused_ignoring_case_and_spaces()
    {
        var options = NewDatabase();
        await using var db = new GHOSTDbContext(options);
        var handler = NewHandler(db);

        Assert.True((await handler.CreateAsync("كهربا", Admin)).IsSuccess);

        var again = await handler.CreateAsync("  كهربا  ", Admin);

        Assert.False(again.IsSuccess);
        Assert.Contains("already exists", again.Error);
        Assert.Single(await handler.ListAsync(includeInactive: true));
    }

    [Fact]
    public async Task A_stopped_label_disappears_from_the_staff_list_but_stays_for_the_admin()
    {
        var options = NewDatabase();
        await using var db = new GHOSTDbContext(options);
        var handler = NewHandler(db);
        var created = await handler.CreateAsync("إيجار", Admin);

        var stopped = await handler.SetActiveAsync(created.Value!.Id, false);

        Assert.True(stopped.IsSuccess, stopped.Error);
        Assert.Empty(await handler.ListAsync(includeInactive: false));
        var all = await handler.ListAsync(includeInactive: true);
        Assert.Single(all);
        Assert.False(all[0].IsActive);
    }

    [Fact]
    public async Task Renaming_a_label_onto_another_name_is_refused()
    {
        var options = NewDatabase();
        await using var db = new GHOSTDbContext(options);
        var handler = NewHandler(db);
        await handler.CreateAsync("كهربا", Admin);
        var rent = await handler.CreateAsync("إيجار", Admin);

        var clash = await handler.RenameAsync(rent.Value!.Id, "كهربا");

        Assert.False(clash.IsSuccess);
        Assert.Contains("already exists", clash.Error);
    }

    [Fact]
    public async Task Renaming_a_label_to_a_new_name_works()
    {
        var options = NewDatabase();
        await using var db = new GHOSTDbContext(options);
        var handler = NewHandler(db);
        var created = await handler.CreateAsync("كهربا", Admin);

        var renamed = await handler.RenameAsync(created.Value!.Id, "فاتورة نور");

        Assert.True(renamed.IsSuccess, renamed.Error);
        Assert.Equal("فاتورة نور", renamed.Value!.Name);
    }

    [Fact]
    public async Task A_withdrawal_under_an_offered_label_is_stored_under_that_label()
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
            Assert.True((await NewHandler(setup).CreateAsync("كهربا", Admin)).IsSuccess);
        }

        await using (var work = new GHOSTDbContext(options))
        {
            var handler = new ShiftCashHandler(
                new ShiftRepository(work), new UnitOfWork(work), withdrawalCategories: new WithdrawalCategoryStore(work));

            var result = await handler.RecordWithdrawalAsync(new RecordWithdrawalCommand(
                shiftId, Staff, 120m, WithdrawalCategory.Other, "فاتورة نور", null, "key-label", "كهربا"));

            Assert.True(result.IsSuccess, result.Error);
        }

        await using (var verify = new GHOSTDbContext(options))
        {
            var entry = await verify.CashTransactions.SingleAsync(t => t.Type == CashTransactionType.Withdrawal);
            Assert.Equal("كهربا", entry.Category);
            Assert.Equal(120m, entry.Amount);
            Assert.Equal(380m, (await verify.Shifts.SingleAsync(s => s.Id == shiftId)).ExpectedCash);
        }
    }

    [Fact]
    public async Task A_withdrawal_under_an_unknown_label_is_refused_and_no_money_moves()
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
            var handler = new ShiftCashHandler(
                new ShiftRepository(work), new UnitOfWork(work), withdrawalCategories: new WithdrawalCategoryStore(work));

            var result = await handler.RecordWithdrawalAsync(new RecordWithdrawalCommand(
                shiftId, Staff, 120m, WithdrawalCategory.Other, "مشتريات", null, "key-unknown", "بقالة"));

            Assert.False(result.IsSuccess);
            Assert.Contains("does not exist", result.Error);
        }

        await using (var verify = new GHOSTDbContext(options))
        {
            Assert.Equal(0, await verify.CashTransactions.CountAsync(t => t.Type == CashTransactionType.Withdrawal));
            Assert.Equal(500m, (await verify.Shifts.SingleAsync(s => s.Id == shiftId)).ExpectedCash);
        }
    }

    [Fact]
    public async Task A_withdrawal_under_a_stopped_label_is_refused()
    {
        var options = NewDatabase();
        Guid shiftId;
        await using (var setup = new GHOSTDbContext(options))
        {
            var day = new BusinessDay(new DateOnly(2026, 12, 3));
            shiftId = day.OpenShift(Staff, 500m).Id;
            await setup.BusinessDays.AddAsync(day);
            await setup.SaveChangesAsync();
            var created = await NewHandler(setup).CreateAsync("إيجار", Admin);
            await NewHandler(setup).SetActiveAsync(created.Value!.Id, false);
        }

        await using (var work = new GHOSTDbContext(options))
        {
            var handler = new ShiftCashHandler(
                new ShiftRepository(work), new UnitOfWork(work), withdrawalCategories: new WithdrawalCategoryStore(work));

            var result = await handler.RecordWithdrawalAsync(new RecordWithdrawalCommand(
                shiftId, Staff, 100m, WithdrawalCategory.Other, "إيجار المحل", null, "key-stopped", "إيجار"));

            Assert.False(result.IsSuccess);
            Assert.Contains("no longer offered", result.Error);
        }

        await using (var verify = new GHOSTDbContext(options))
            Assert.Equal(0, await verify.CashTransactions.CountAsync(t => t.Type == CashTransactionType.Withdrawal));
    }

    [Fact]
    public async Task An_advance_keeps_its_own_label_even_when_a_label_is_sent()
    {
        var options = NewDatabase();
        Guid shiftId;
        await using (var setup = new GHOSTDbContext(options))
        {
            var day = new BusinessDay(new DateOnly(2026, 12, 3));
            shiftId = day.OpenShift(Staff, 500m).Id;
            await setup.BusinessDays.AddAsync(day);
            await setup.SaveChangesAsync();
            Assert.True((await NewHandler(setup).CreateAsync("كهربا", Admin)).IsSuccess);
        }

        await using (var work = new GHOSTDbContext(options))
        {
            var handler = new ShiftCashHandler(
                new ShiftRepository(work), new UnitOfWork(work), withdrawalCategories: new WithdrawalCategoryStore(work));

            var result = await handler.RecordWithdrawalAsync(new RecordWithdrawalCommand(
                shiftId, Staff, 200m, WithdrawalCategory.Advance, "سلفة", Staff, "key-advance", "كهربا"));

            Assert.True(result.IsSuccess, result.Error);
        }

        await using (var verify = new GHOSTDbContext(options))
        {
            var entry = await verify.CashTransactions.SingleAsync(t => t.Type == CashTransactionType.Withdrawal);
            Assert.Equal("Advance", entry.Category);
            Assert.Equal(Staff, entry.BeneficiaryUserId);
        }
    }
}
