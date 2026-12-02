using GHOST.Application.Abstractions.Auditing;
using GHOST.Application.Abstractions.Persistence;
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
        public readonly List<ManualDebt> Debts = new();
        public Task<ManualDebt?> GetAsync(Guid id, CancellationToken ct = default) => Task.FromResult(Debts.FirstOrDefault(d => d.Id == id));
        public Task<IReadOnlyList<ManualDebt>> ListAsync(bool includeHidden, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<ManualDebt>>(Debts.Where(d => includeHidden || d.Status != ManualDebtStatus.Hidden).ToList());
        public Task AddAsync(ManualDebt debt, CancellationToken ct = default) { Debts.Add(debt); return Task.CompletedTask; }
        public Task<ManualDebtSettlement?> FindSettlementByKeyAsync(string key, CancellationToken ct = default)
            => Task.FromResult(Debts.SelectMany(d => d.Settlements).FirstOrDefault(s => s.IdempotencyKey == key));
    }

    private sealed class Audit : IAuditTrail
    {
        public readonly List<string> Actions = new();
        public void Record(Guid actorUserId, string action, string entityType, string entityId, string? newValuesJson = null) => Actions.Add(action);
    }

    private sealed class Uow : IUnitOfWork { public Task<int> SaveChangesAsync(CancellationToken cancellationToken = default) => Task.FromResult(1); }

    private static (ManualDebtsHandler Handler, Store Store, Audit Audit) Sut(params Shift[] shifts)
    {
        var store = new Store(); var audit = new Audit();
        return (new ManualDebtsHandler(store, new Shifts(shifts), new Uow(), audit), store, audit);
    }

    private static Shift OpenShift(decimal opening) => new BusinessDay(new DateOnly(2026, 11, 21)).OpenShift(Admin, opening);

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
    public async Task Settle_NeedsExactlyOneOpenShift()
    {
        var (handler, _, _) = Sut();
        var created = (await handler.RecordAsync(new RecordManualDebtCommand("شخص", null, null, 100m, "سبب", Admin, null))).Value!;
        Assert.False((await handler.SettleAsync(new SettleManualDebtCommand(created.Id, 50m, Admin, null, null))).IsSuccess);

        var (handler2, store2, _) = Sut(OpenShift(0m), OpenShift(0m));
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
}
