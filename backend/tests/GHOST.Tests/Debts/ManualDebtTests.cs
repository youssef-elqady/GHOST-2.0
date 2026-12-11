using GHOST.Application.Abstractions.Auditing;
using GHOST.Application.Abstractions.Persistence;
using GHOST.Application.Customers;
using GHOST.Application.Workers;
using GHOST.Application.Debts;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Domain.Exceptions;

namespace GHOST.Tests.Debts;

/// <summary>
/// A debt the Admin writes on any person by name. Recording moves no cash; settlement is the only
/// moment money enters the drawer (money IN only, never above the remaining). A wrong entry is
/// corrected by reversal, never edited or deleted; entries can be hidden, not destroyed.
/// </summary>
public sealed class ManualDebtTests
{
    private static readonly Guid Admin = Guid.NewGuid();

    private sealed class Shifts(params Shift[] shifts) : IShiftRepository
    {
        public Task<Shift?> GetWithCashAsync(Guid id, CancellationToken ct = default) => Task.FromResult(shifts.FirstOrDefault(s => s.Id == id));
        public Task<Shift?> GetAsync(Guid id, CancellationToken ct = default) => Task.FromResult(shifts.FirstOrDefault(s => s.Id == id));
        public Task<IReadOnlyList<Shift>> GetOpenShiftsForUserWithCashAsync(Guid userId, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<Shift>>(shifts.Where(s => s.StaffUserId == userId && s.Status == ShiftStatus.Open).ToList());
        public Task<IReadOnlyList<Shift>> GetOpenShiftsWithCashAsync(CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<Shift>>(shifts.Where(s => s.Status == ShiftStatus.Open).ToList());
        public Task<bool> HandoverExistsAsync(Guid fromShiftId, Guid toShiftId, CancellationToken ct = default) => Task.FromResult(false);
        public Task AddHandoverAsync(ShiftHandover handover, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class Store : IManualDebtStore
    {
        public Task<System.Collections.Generic.IReadOnlyList<GHOST.Domain.Entities.ManualDebt>> ListForPersonAsync(Guid customerId, CancellationToken ct = default)
            => Task.FromResult<System.Collections.Generic.IReadOnlyList<GHOST.Domain.Entities.ManualDebt>>(System.Array.Empty<GHOST.Domain.Entities.ManualDebt>());
        public Task<System.Collections.Generic.IReadOnlyList<GHOST.Domain.Entities.StaffConsumption>> ListConsumptionsAsync(System.Collections.Generic.IReadOnlyCollection<Guid> debtIds, CancellationToken ct = default)
            => Task.FromResult<System.Collections.Generic.IReadOnlyList<GHOST.Domain.Entities.StaffConsumption>>(System.Array.Empty<GHOST.Domain.Entities.StaffConsumption>());
        public Task<System.Collections.Generic.IReadOnlyList<GHOST.Domain.Entities.CashTransaction>> ListCashMovementsAsync(System.Collections.Generic.IReadOnlyCollection<Guid> debtIds, CancellationToken ct = default)
            => Task.FromResult<System.Collections.Generic.IReadOnlyList<GHOST.Domain.Entities.CashTransaction>>(System.Array.Empty<GHOST.Domain.Entities.CashTransaction>());

        public readonly List<ManualDebt> Debts = new();
        public Task<ManualDebt?> GetAsync(Guid id, CancellationToken ct = default) => Task.FromResult(Debts.FirstOrDefault(d => d.Id == id));
        public Task<IReadOnlyList<ManualDebt>> ListAsync(bool includeHidden, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<ManualDebt>>(Debts.Where(d => includeHidden || d.Status != ManualDebtStatus.Hidden).ToList());
        public Task AddAsync(ManualDebt debt, CancellationToken ct = default) { Debts.Add(debt); return Task.CompletedTask; }
        public Task<ManualDebt?> FindByKeyAsync(string key, CancellationToken ct = default)
            => Task.FromResult(Debts.FirstOrDefault(d => d.IdempotencyKey == key));
        public Task<ManualDebtSettlement?> FindSettlementByKeyAsync(string key, CancellationToken ct = default)
            => Task.FromResult(Debts.SelectMany(d => d.Settlements).FirstOrDefault(s => s.IdempotencyKey == key));
    }

    private sealed class Audit : IAuditTrail
    {
        public readonly List<string> Actions = new();
        public void Record(Guid actorUserId, string action, string entityType, string entityId, string? newValuesJson = null) => Actions.Add(action);
    }

    private sealed class Uow : IUnitOfWork { public Task<int> SaveChangesAsync(CancellationToken cancellationToken = default) => Task.FromResult(1); }

    private sealed class Customers : ICustomerStore
    {
        public readonly List<Customer> All = new();
        public Task<IReadOnlyList<Customer>> ListAsync(string? search, int take, bool includeInactive, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<Customer>>(All.Take(take).ToList());
        public Task<Customer?> FindByNormalizedNameAsync(string normalizedName, CancellationToken ct = default)
            => Task.FromResult(All.FirstOrDefault(c => c.NormalizedName == normalizedName));
        public Task<Customer?> GetAsync(Guid id, CancellationToken ct = default) => Task.FromResult(All.FirstOrDefault(c => c.Id == id));
        public Task AddAsync(Customer customer, CancellationToken ct = default) { All.Add(customer); return Task.CompletedTask; }
    }

    /// <summary>Only the lookup a worker debt needs; everything else is not this test's business.</summary>
    private sealed class Workers : IWorkerStore
    {
        public readonly List<Worker> All = new();
        public Task<Worker?> GetAsync(Guid id, CancellationToken ct = default) => Task.FromResult(All.FirstOrDefault(w => w.Id == id));
        public Task<IReadOnlyList<Worker>> ListActiveAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<Worker>>(All.Where(w => w.IsActive).ToList());
        public Task<Worker?> FindByNormalizedNameAsync(string n, CancellationToken ct = default) => Task.FromResult(All.FirstOrDefault(w => w.NormalizedName == n));
        public Task AddAsync(Worker w, CancellationToken ct = default) { All.Add(w); return Task.CompletedTask; }
        public Task<bool> UserExistsAsync(Guid userId, CancellationToken ct = default) => Task.FromResult(false);
        public Task<bool> UserAlreadyLinkedAsync(Guid userId, CancellationToken ct = default) => Task.FromResult(false);
        public Task<IReadOnlyList<WorkerWithdrawalRowDto>> ListForWorkerAsync(Guid a, DateTimeOffset b, DateTimeOffset c, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<WorkerWithdrawal?> GetWithdrawalByKeyAsync(Guid u, string k, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<WorkerWithdrawal?> GetWithdrawalAsync(Guid id, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> IsReversedAsync(Guid id, CancellationToken ct = default) => throw new NotSupportedException();
        public Task AddWithdrawalAsync(WorkerWithdrawal w, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<MyWorkerWithdrawalDto>> ListForShiftByUserAsync(Guid a, Guid b, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<WorkerWage?> GetWageInForceAsync(Guid w, DateOnly d, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<WorkerWage?> GetWageStartingAsync(Guid w, DateOnly d, CancellationToken ct = default) => throw new NotSupportedException();
        public Task AddWageAsync(WorkerWage w, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<WorkerMonthDays?> GetDaysAsync(Guid w, DateOnly d, CancellationToken ct = default) => throw new NotSupportedException();
        public Task AddDaysAsync(WorkerMonthDays d, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyDictionary<Guid, decimal>> WithdrawnByWorkerAsync(DateTimeOffset a, DateTimeOffset b, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyDictionary<Guid, decimal>> DaysByWorkerAsync(DateOnly m, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyDictionary<Guid, decimal>> ShiftMinutesByUserAsync(DateTimeOffset a, DateTimeOffset b, DateTimeOffset n, CancellationToken ct = default) => throw new NotSupportedException();
    }

    /// <summary>No treasury cash-ins in these tests: every settlement goes through a drawer.</summary>
    private sealed class Draws : GHOST.Application.Cash.ITreasuryRepository
    {
        public Task<GHOST.Application.Cash.ClosedShiftCashSnapshot?> GetLatestClosedShiftCashAsync(CancellationToken ct = default)
            => Task.FromResult<GHOST.Application.Cash.ClosedShiftCashSnapshot?>(null);
        public Task AddDrawAsync(GHOST.Domain.Entities.TreasuryDraw draw, CancellationToken ct = default) => Task.CompletedTask;
        public Task<GHOST.Domain.Entities.TreasuryDraw?> FindDrawByIdempotencyKeyAsync(string key, CancellationToken ct = default)
            => Task.FromResult<GHOST.Domain.Entities.TreasuryDraw?>(null);
        public Task<System.Collections.Generic.IReadOnlyList<GHOST.Domain.Entities.TreasuryDraw>> ListDrawsAsync(CancellationToken ct = default)
            => Task.FromResult<System.Collections.Generic.IReadOnlyList<GHOST.Domain.Entities.TreasuryDraw>>(System.Array.Empty<GHOST.Domain.Entities.TreasuryDraw>());
        public Task<System.Collections.Generic.IReadOnlyList<GHOST.Application.Cash.TreasuryCashInBalance>> GetCashInBalancesAsync(CancellationToken ct = default)
            => Task.FromResult<System.Collections.Generic.IReadOnlyList<GHOST.Application.Cash.TreasuryCashInBalance>>(System.Array.Empty<GHOST.Application.Cash.TreasuryCashInBalance>());
        public Task AddCashInAsync(GHOST.Domain.Entities.TreasuryCashIn cashIn, CancellationToken ct = default) => Task.CompletedTask;
        public Task<GHOST.Domain.Entities.TreasuryCashIn?> FindCashInByIdempotencyKeyAsync(string key, CancellationToken ct = default)
            => Task.FromResult<GHOST.Domain.Entities.TreasuryCashIn?>(null);
        public Task<System.Collections.Generic.IReadOnlyList<GHOST.Domain.Entities.TreasuryCashIn>> ListCashInsAsync(CancellationToken ct = default)
            => Task.FromResult<System.Collections.Generic.IReadOnlyList<GHOST.Domain.Entities.TreasuryCashIn>>(System.Array.Empty<GHOST.Domain.Entities.TreasuryCashIn>());
    }

    private sealed record Parts(ManualDebtsHandler Handler, Store Store, Audit Audit, Customers People, Workers Workers);

    private static Parts Build(params Shift[] shifts)
    {
        var store = new Store(); var audit = new Audit(); var people = new Customers(); var workers = new Workers();
        return new Parts(new ManualDebtsHandler(store, new Shifts(shifts), new Uow(), audit, people, workers, new Draws()), store, audit, people, workers);
    }

    private static (ManualDebtsHandler Handler, Store Store, Audit Audit) Sut(params Shift[] shifts)
    {
        var parts = Build(shifts);
        return (parts.Handler, parts.Store, parts.Audit);
    }

    private static Shift OpenShift(decimal opening) => new BusinessDay(new DateOnly(2026, 11, 21)).OpenShift(Admin, opening);

    [Fact]
    public async Task The_same_key_with_a_different_amount_is_refused_not_answered_with_the_first_debt()
    {
        // Backend review, 4 Dec 2026, P3: the key found the earlier debt and returned it whatever the caller sent, so a
        // mistyped amount or a reused key would silently answer with the wrong debt. A different debt is refused instead.
        var parts = Build();
        var first = await parts.Handler.RecordAsync(new RecordManualDebtCommand("عميل تجريبي", null, null, 100m, "سبب", Admin, "same-key"));
        Assert.True(first.IsSuccess);

        var reused = await parts.Handler.RecordAsync(new RecordManualDebtCommand("عميل تجريبي", null, null, 500m, "سبب", Admin, "same-key"));

        Assert.False(reused.IsSuccess);
        Assert.Contains("different debt", reused.Error);
        Assert.Single(parts.Store.Debts);
        Assert.Equal(100m, parts.Store.Debts[0].Amount);
    }

    [Fact]
    public async Task The_same_key_with_the_same_amount_but_another_reason_is_refused()
    {
        // Backend review round 4, 4 Dec 2026: the reason was not compared, so 100 "إيجار" and 100 "كهربا" with one key
        // silently answered with the first debt and the second one was never recorded.
        var parts = Build();
        var first = await parts.Handler.RecordAsync(new RecordManualDebtCommand("عميل تجريبي", null, null, 100m, "إيجار", Admin, "reason-key"));
        Assert.True(first.IsSuccess);

        var reused = await parts.Handler.RecordAsync(new RecordManualDebtCommand("عميل تجريبي", null, null, 100m, "كهربا", Admin, "reason-key"));

        Assert.False(reused.IsSuccess);
        Assert.Contains("different debt", reused.Error);
        Assert.Single(parts.Store.Debts);
    }

    [Fact]
    public async Task The_same_key_for_a_typed_name_and_another_typed_name_is_refused()
    {
        // Round 4: the person was compared only when the caller sent an id, so a typed-name debt for one person and the
        // same key for another person replayed silently.
        var parts = Build();
        var first = await parts.Handler.RecordAsync(new RecordManualDebtCommand("أحمد", null, null, 100m, "سبب", Admin, "name-key"));
        Assert.True(first.IsSuccess);

        var reused = await parts.Handler.RecordAsync(new RecordManualDebtCommand("محمد", null, null, 100m, "سبب", Admin, "name-key"));

        Assert.False(reused.IsSuccess);
        Assert.Contains("different debt", reused.Error);
    }

    [Fact]
    public async Task The_same_command_with_the_same_key_still_replays_as_one_debt()
    {
        // The replay that must keep working: the same debt sent twice (double tap, lost response) is one debt, and the
        // typed name is folded the same way the person lookup folds it, so a spacing difference is not a different person.
        var parts = Build();
        var first = await parts.Handler.RecordAsync(new RecordManualDebtCommand("أحمد  علي", null, null, 100m, "سبب", Admin, "replay-key"));
        Assert.True(first.IsSuccess);

        var again = await parts.Handler.RecordAsync(new RecordManualDebtCommand(" أحمد علي ", null, null, 100m, "سبب ", Admin, "replay-key"));

        Assert.True(again.IsSuccess);
        Assert.Equal(first.Value!.Id, again.Value!.Id);
        Assert.Single(parts.Store.Debts);
    }

    [Fact]
    public async Task Record_IsLedgerOnly_NoCashMoves()
    {
        var open = OpenShift(500m);
        var (handler, store, audit) = Sut(open);

        var result = await handler.RecordAsync(new RecordManualDebtCommand("عميل الجيران", null, null, 150m, "سجّل بالدفتر", Admin, null));

        Assert.True(result.IsSuccess, result.Error);
        Assert.Equal(500m, open.ExpectedCash);
        Assert.Single(open.CashTransactions); // opening balance only
        var debt = Assert.Single(store.Debts);
        Assert.Equal("عميل الجيران", debt.DebtorName);
        Assert.Equal(150m, debt.Amount);
        Assert.Equal(150m, debt.Remaining);
        Assert.Equal(ManualDebtStatus.Open, debt.Status);
        Assert.Contains("ManualDebt.Recorded", audit.Actions);
    }

    [Fact]
    public async Task Record_RequiresNameAmountReasonAndActor()
    {
        var (handler, store, _) = Sut();
        Assert.False((await handler.RecordAsync(new RecordManualDebtCommand(" ", null, null, 10m, "سبب", Admin, null))).IsSuccess);
        Assert.False((await handler.RecordAsync(new RecordManualDebtCommand("اسم", null, null, 0m, "سبب", Admin, null))).IsSuccess);
        Assert.False((await handler.RecordAsync(new RecordManualDebtCommand("اسم", null, null, 10.005m, "سبب", Admin, null))).IsSuccess);
        Assert.False((await handler.RecordAsync(new RecordManualDebtCommand("اسم", null, null, 10m, " ", Admin, null))).IsSuccess);
        Assert.False((await handler.RecordAsync(new RecordManualDebtCommand("اسم", null, null, 10m, "سبب", Guid.Empty, null))).IsSuccess);
        Assert.Empty(store.Debts);
    }

    [Fact]
    public async Task Settle_MovesCashIntoTheOneOpenDrawer_AndDropsRemaining()
    {
        var open = OpenShift(500m);
        var (handler, store, audit) = Sut(open);
        var created = (await handler.RecordAsync(new RecordManualDebtCommand("شخص", null, null, 200m, "سبب", Admin, null))).Value!;
        var debt = store.Debts.Single(d => d.Id == created.Id);

        var result = await handler.SettleAsync(new SettleManualDebtCommand(debt.Id, 120m, Admin, "دفعة أولى", null));

        Assert.True(result.IsSuccess, result.Error);
        Assert.Equal(620m, open.ExpectedCash);
        var cash = open.CashTransactions.Last();
        Assert.Equal(CashTransactionType.DebtPayment, cash.Type);
        Assert.Equal(CashDirection.In, cash.Direction);
        Assert.Equal(80m, result.Value.Remaining);
        Assert.Single(debt.Settlements);
        Assert.Equal(ManualDebtStatus.Open, debt.Status);
        Assert.Contains("ManualDebt.Settled", audit.Actions);
    }

    [Fact]
    public async Task Settle_InFull_ClosesTheDebt()
    {
        var open = OpenShift(0m);
        var (handler, store, _) = Sut(open);
        var created = (await handler.RecordAsync(new RecordManualDebtCommand("شخص", null, null, 200m, "سبب", Admin, null))).Value!;
        var debt = store.Debts.Single(d => d.Id == created.Id);

        var result = await handler.SettleAsync(new SettleManualDebtCommand(debt.Id, 200m, Admin, null, null));

        Assert.True(result.IsSuccess, result.Error);
        Assert.Equal(0m, result.Value.Remaining);
        Assert.Equal(ManualDebtStatus.Settled, debt.Status);
    }

    [Fact]
    public async Task Settle_NeverAboveTheRemaining_NothingSaved()
    {
        var open = OpenShift(500m);
        var (handler, store, _) = Sut(open);
        var created = (await handler.RecordAsync(new RecordManualDebtCommand("شخص", null, null, 100m, "سبب", Admin, null))).Value!;
        var debt = store.Debts.Single(d => d.Id == created.Id);

        var result = await handler.SettleAsync(new SettleManualDebtCommand(debt.Id, 150m, Admin, null, null));

        Assert.False(result.IsSuccess);
        Assert.Equal(500m, open.ExpectedCash);
        Assert.Empty(debt.Settlements);
    }

    [Fact]
    public async Task Settle_WithNoShift_ComesInThroughTheTreasury_AndTwoShiftsAreRefused()
    {
        // Owner, 11 Dec 2026: after hours a debt is paid into the treasury instead of a drawer, so a settlement no longer
        // needs a shift open. Two open shifts are still refused, because the money would have two drawers to land in.
        var (handler, store, _) = Sut();
        var created = (await handler.RecordAsync(new RecordManualDebtCommand("شخص", null, null, 100m, "سبب", Admin, null))).Value!;
        var settled = await handler.SettleAsync(new SettleManualDebtCommand(created.Id, 50m, Admin, null, null));
        Assert.True(settled.IsSuccess);
        var debt = store.Debts.Single(d => d.Id == created.Id);
        Assert.Equal(50m, debt.SettledAmount);
        Assert.Null(debt.Settlements.Single().ShiftId);
        Assert.NotNull(debt.Settlements.Single().CashInId);

        var (handler2, _, _) = Sut(OpenShift(0m), OpenShift(0m));
        var created2 = (await handler2.RecordAsync(new RecordManualDebtCommand("شخص", null, null, 100m, "سبب", Admin, null))).Value!;
        Assert.False((await handler2.SettleAsync(new SettleManualDebtCommand(created2.Id, 50m, Admin, null, null))).IsSuccess);
    }

    [Fact]
    public async Task Settle_SameKey_DoesNotMoveCashTwice()
    {
        var open = OpenShift(500m);
        var (handler, store, _) = Sut(open);
        var created = (await handler.RecordAsync(new RecordManualDebtCommand("شخص", null, null, 100m, "سبب", Admin, null))).Value!;
        var debt = store.Debts.Single(d => d.Id == created.Id);

        var first = await handler.SettleAsync(new SettleManualDebtCommand(debt.Id, 60m, Admin, null, "k1"));
        var replay = await handler.SettleAsync(new SettleManualDebtCommand(debt.Id, 60m, Admin, null, "k1"));

        Assert.True(first.IsSuccess && replay.IsSuccess);
        Assert.Equal(560m, open.ExpectedCash);
        Assert.Single(debt.Settlements);

        var different = await handler.SettleAsync(new SettleManualDebtCommand(debt.Id, 70m, Admin, null, "k1"));
        Assert.False(different.IsSuccess);
        Assert.Equal(560m, open.ExpectedCash);
    }

    [Fact]
    public async Task Settle_RefusedOnSettledOrReversedDebt()
    {
        var open = OpenShift(0m);
        var (handler, store, _) = Sut(open);
        var created = (await handler.RecordAsync(new RecordManualDebtCommand("شخص", null, null, 100m, "سبب", Admin, null))).Value!;
        var debt = store.Debts.Single(d => d.Id == created.Id);
        await handler.SettleAsync(new SettleManualDebtCommand(debt.Id, 100m, Admin, null, null));
        Assert.False((await handler.SettleAsync(new SettleManualDebtCommand(debt.Id, 10m, Admin, null, null))).IsSuccess);

        var created2 = (await handler.RecordAsync(new RecordManualDebtCommand("تاني", null, null, 50m, "سبب", Admin, null))).Value!;
        var debt2 = store.Debts.Single(d => d.Id == created2.Id);
        await handler.ReverseAsync(debt2.Id, Admin, "اتسجلت بالغلط");
        Assert.False((await handler.SettleAsync(new SettleManualDebtCommand(debt2.Id, 10m, Admin, null, null))).IsSuccess);
    }

    [Fact]
    public async Task Reverse_OnlyBeforeAnySettlement_AndNeedsAReason()
    {
        var open = OpenShift(0m);
        var (handler, store, audit) = Sut(open);
        var created = (await handler.RecordAsync(new RecordManualDebtCommand("شخص", null, null, 100m, "سبب", Admin, null))).Value!;
        var debt = store.Debts.Single(d => d.Id == created.Id);

        Assert.False((await handler.ReverseAsync(debt.Id, Admin, " ")).IsSuccess);
        var ok = await handler.ReverseAsync(debt.Id, Admin, "اتسجلت بالغلط");
        Assert.True(ok.IsSuccess, ok.Error);
        Assert.Equal(ManualDebtStatus.Reversed, debt.Status);
        Assert.Contains("ManualDebt.Reversed", audit.Actions);

        var created2 = (await handler.RecordAsync(new RecordManualDebtCommand("تاني", null, null, 100m, "سبب", Admin, null))).Value!;
        var debt2 = store.Debts.Single(d => d.Id == created2.Id);
        await handler.SettleAsync(new SettleManualDebtCommand(debt2.Id, 40m, Admin, null, null));
        Assert.False((await handler.ReverseAsync(debt2.Id, Admin, "غلط")).IsSuccess);
    }

    [Fact]
    public async Task Hide_KeepsTheRecord_ButDropsItFromTheDefaultList()
    {
        var (handler, store, audit) = Sut();
        var created = (await handler.RecordAsync(new RecordManualDebtCommand("شخص", null, null, 100m, "سبب", Admin, null))).Value!;
        var debt = store.Debts.Single(d => d.Id == created.Id);

        var ok = await handler.HideAsync(debt.Id, Admin);
        Assert.True(ok.IsSuccess, ok.Error);
        Assert.Equal(ManualDebtStatus.Hidden, debt.Status);
        Assert.Single(store.Debts);
        Assert.Empty((await handler.ListAsync(false)).Value!);
        Assert.Single((await handler.ListAsync(true)).Value!);
        Assert.Contains("ManualDebt.Hidden", audit.Actions);
    }

    // Owner (4 Dec 2026): a debt belongs to a person, never to a name typed into a box. The person is picked from the
    // people already on the system, and a name that is not there yet becomes a new person. The person is what makes a
    // person's debts add up, so the debt must carry the person's id, not only the name that was typed.

    [Fact]
    public async Task Record_WithANewName_MakesThePerson_AndLinksTheDebt()
    {
        var parts = Build();

        var result = await parts.Handler.RecordAsync(new RecordManualDebtCommand("رضا", null, null, 100m, "سلفة", Admin, null));

        Assert.True(result.IsSuccess, result.Error);
        var person = Assert.Single(parts.People.All);
        var debt = Assert.Single(parts.Store.Debts);
        Assert.Equal(person.Id, debt.CustomerId);
        Assert.Equal("رضا", debt.DebtorName);
        Assert.Contains("Customer.Created", parts.Audit.Actions);
    }

    [Fact]
    public async Task Record_Twice_WithTheSameName_LandsOnOnePerson()
    {
        var parts = Build();

        Assert.True((await parts.Handler.RecordAsync(new RecordManualDebtCommand("رضا", null, null, 100m, "سلفة", Admin, null))).IsSuccess);
        Assert.True((await parts.Handler.RecordAsync(new RecordManualDebtCommand("  رضا ", null, null, 25m, "من الشيفت", Admin, null))).IsSuccess);

        var person = Assert.Single(parts.People.All);
        Assert.Equal(2, parts.Store.Debts.Count);
        Assert.All(parts.Store.Debts, d => Assert.Equal(person.Id, d.CustomerId));
    }

    [Fact]
    public async Task Record_WithAPickedPerson_UsesThePersonName_NotTheTypedOne()
    {
        var parts = Build();
        var person = Customer.Create("رضا محمد", null, Admin);
        parts.People.All.Add(person);

        var result = await parts.Handler.RecordAsync(new RecordManualDebtCommand("رضا", person.Id, null, 100m, "سلفة", Admin, null));

        Assert.True(result.IsSuccess, result.Error);
        var debt = Assert.Single(parts.Store.Debts);
        Assert.Equal(person.Id, debt.CustomerId);
        Assert.Equal("رضا محمد", debt.DebtorName);
        Assert.Single(parts.People.All); // the typed name did not make a second person
    }

    [Fact]
    public async Task Record_WithTwoPeople_IsRefused()
    {
        var parts = Build();
        var person = Customer.Create("رضا", null, Admin);
        parts.People.All.Add(person);

        var result = await parts.Handler.RecordAsync(new RecordManualDebtCommand("رضا", person.Id, Guid.NewGuid(), 100m, "سلفة", Admin, null));

        Assert.False(result.IsSuccess);
        Assert.Empty(parts.Store.Debts);
    }

    [Fact]
    public async Task Record_WithAPersonThatDoesNotExist_IsRefused()
    {
        var parts = Build();

        var result = await parts.Handler.RecordAsync(new RecordManualDebtCommand("رضا", Guid.NewGuid(), null, 100m, "سلفة", Admin, null));

        Assert.False(result.IsSuccess);
        Assert.Empty(parts.Store.Debts);
        Assert.Empty(parts.People.All);
    }

    // Owner's review, 4 Dec 2026, P2: the key travels with a manual debt but was never read, so a double tap or a retry
    // made two debts for one entry. The same key must make one debt, exactly as a settlement already does.

    [Fact]
    public async Task Record_with_the_same_key_twice_makes_one_debt()
    {
        var (handler, store, _) = Sut();
        var key = "manual-" + Guid.NewGuid().ToString("N");
        var command = new RecordManualDebtCommand("عميل الجيران", null, null, 150m, "سجّل بالدفتر", Admin, key);

        var first = await handler.RecordAsync(command);
        var second = await handler.RecordAsync(command);

        Assert.True(first.IsSuccess, first.Error);
        Assert.True(second.IsSuccess, second.Error);
        Assert.Single(store.Debts);
        Assert.Equal(first.Value!.Id, second.Value!.Id);
    }

    [Fact]
    public async Task Record_with_two_different_keys_makes_two_debts()
    {
        var (handler, store, _) = Sut();

        Assert.True((await handler.RecordAsync(new RecordManualDebtCommand("عميل", null, null, 150m, "سبب", Admin, "k1"))).IsSuccess);
        Assert.True((await handler.RecordAsync(new RecordManualDebtCommand("عميل", null, null, 150m, "سبب", Admin, "k2"))).IsSuccess);

        Assert.Equal(2, store.Debts.Count);
    }

    // Owner's review, 4 Dec 2026, P3: a debt on a worker belongs to that worker, so the name on it is the worker's own and
    // not whatever the client happened to send.

    [Fact]
    public async Task A_worker_debt_takes_the_worker_s_name_not_the_one_typed()
    {
        var parts = Build();
        var worker = Worker.Create("محمود صبري", Admin);
        parts.Workers.All.Add(worker);

        var result = await parts.Handler.RecordAsync(new RecordManualDebtCommand("اسم غلط", null, worker.Id, 150m, "سلفة", Admin, null));

        Assert.True(result.IsSuccess, result.Error);
        Assert.Equal("محمود صبري", parts.Store.Debts.Single().DebtorName);
    }

    [Fact]
    public async Task A_worker_debt_for_a_worker_who_is_not_on_the_list_is_refused()
    {
        var parts = Build();

        var result = await parts.Handler.RecordAsync(new RecordManualDebtCommand("اسم", null, Guid.NewGuid(), 150m, "سلفة", Admin, null));

        Assert.False(result.IsSuccess);
        Assert.Empty(parts.Store.Debts);
    }
}
