using GHOST.Application.Abstractions.Auditing;
using GHOST.Application.Abstractions.Persistence;
using GHOST.Application.Cash;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Domain.Exceptions;

namespace GHOST.Tests.Cash;

/// <summary>
/// The owner collects cash from the venue's one treasury (BD-09). While a shift is open the
/// treasury is that drawer's expected cash; after hours it is the latest closed shift's counted
/// cash minus what was already collected from it. Cash that moved on (handover or a later
/// shift) is never counted twice, so the pool can never overstate what is physically there.
/// </summary>
public sealed class TreasuryTests
{
    private static readonly Guid Admin = Guid.NewGuid();
    private static readonly Guid Staff = Guid.NewGuid();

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

    private sealed class Draws : ITreasuryRepository
    {
        public Task<System.Collections.Generic.IReadOnlyList<GHOST.Application.Cash.TreasuryCashInBalance>> GetCashInBalancesAsync(CancellationToken ct = default)
            => Task.FromResult<System.Collections.Generic.IReadOnlyList<GHOST.Application.Cash.TreasuryCashInBalance>>(System.Array.Empty<GHOST.Application.Cash.TreasuryCashInBalance>());
        public Task AddCashInAsync(GHOST.Domain.Entities.TreasuryCashIn cashIn, CancellationToken ct = default) => Task.CompletedTask;
        public Task<GHOST.Domain.Entities.TreasuryCashIn?> FindCashInByIdempotencyKeyAsync(string key, CancellationToken ct = default)
            => Task.FromResult<GHOST.Domain.Entities.TreasuryCashIn?>(null);
        public Task<System.Collections.Generic.IReadOnlyList<GHOST.Domain.Entities.TreasuryCashIn>> ListCashInsAsync(CancellationToken ct = default)
            => Task.FromResult<System.Collections.Generic.IReadOnlyList<GHOST.Domain.Entities.TreasuryCashIn>>(System.Array.Empty<GHOST.Domain.Entities.TreasuryCashIn>());

        public readonly List<TreasuryDraw> Added = new();
        public ClosedShiftCashSnapshot? LatestClosed;

        public Task<ClosedShiftCashSnapshot?> GetLatestClosedShiftCashAsync(CancellationToken ct = default) => Task.FromResult(LatestClosed);
        public Task AddDrawAsync(TreasuryDraw draw, CancellationToken ct = default) { Added.Add(draw); return Task.CompletedTask; }
        public Task<TreasuryDraw?> FindDrawByIdempotencyKeyAsync(string key, CancellationToken ct = default)
            => Task.FromResult(Added.FirstOrDefault(d => d.IdempotencyKey == key));
        public Task<IReadOnlyList<TreasuryDraw>> ListDrawsAsync(CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<TreasuryDraw>>(Added);
    }

    private sealed class Audit : IAuditTrail
    {
        public readonly List<(Guid Actor, string Action, string EntityType)> Entries = new();
        public void Record(Guid actorUserId, string action, string entityType, string entityId, string? newValuesJson = null)
            => Entries.Add((actorUserId, action, entityType));
    }

    private sealed class Uow : IUnitOfWork
    {
        public Task<int> SaveChangesAsync(CancellationToken cancellationToken = default) => Task.FromResult(1);
    }

    private static (TreasuryHandler Handler, Draws Draws, Audit Audit) Sut(params Shift[] shifts)
    {
        var draws = new Draws();
        var audit = new Audit();
        return (new TreasuryHandler(new Shifts(shifts), draws, new Uow(), audit), draws, audit);
    }

    private static Shift OpenShift(decimal opening)
    {
        var day = new BusinessDay(new DateOnly(2026, 11, 21));
        return day.OpenShift(Staff, opening);
    }

    private static Shift ClosedShift(decimal opening, decimal actual)
    {
        var shift = OpenShift(opening);
        shift.RecordCash(CashTransactionType.SaleCash, CashDirection.In, actual - opening, Staff);
        shift.Close(actual, null);
        return shift;
    }

    [Fact]
    public async Task Pool_WhenShiftOpen_IsTheDrawerExpectedCashOnly()
    {
        var open = OpenShift(500m);
        var (handler, _, _) = Sut(open);

        var pool = await handler.GetPoolAsync();

        Assert.True(pool.IsSuccess);
        Assert.Equal(500m, pool.Value!.PoolTotal);
        Assert.Equal(open.Id, pool.Value.OpenShiftId);
        Assert.Equal(500m, pool.Value.OpenDrawerCash);
        Assert.Empty(pool.Value.UncollectedClosedShifts);
    }

    [Fact]
    public async Task Settle_MidShift_WritesTypedCashOnTheOpenShift()
    {
        var open = OpenShift(500m);
        var (handler, draws, audit) = Sut(open);
        var sourceId = Guid.NewGuid();

        var result = await handler.SettleAsync(new TreasurySettlementCommand(
            Admin, 200m, "تسوية: دفع مورد",
            CashTransactionType.SupplierPayment, null, null,
            "SupplierPayment", sourceId, "k1"));

        Assert.True(result.IsSuccess, result.Error);
        Assert.Equal(300m, open.ExpectedCash);
        var entry = open.CashTransactions.Last();
        Assert.Equal(CashTransactionType.SupplierPayment, entry.Type);
        Assert.Equal(CashDirection.Out, entry.Direction);
        Assert.Equal(200m, entry.Amount);
        Assert.Equal(sourceId, entry.SourceId);
        Assert.Equal(entry.Id, result.Value!.CashTransactionId);
        Assert.Equal(open.Id, result.Value.ShiftId);
        var draw = Assert.Single(draws.Added);
        Assert.Equal("تسوية: دفع مورد", draw.Reason);
        Assert.True(Assert.Single(draw.Parts).ShiftWasOpen);
        Assert.Contains(audit.Entries, e => e.Action == "Treasury.Settled" && e.Actor == Admin);
    }

    [Fact]
    public async Task Settle_AfterHours_PartsAgainstLatestClosedShiftWithoutTouchingCash()
    {
        var (handler, draws, _) = Sut();
        var closedId = Guid.NewGuid();
        draws.LatestClosed = new ClosedShiftCashSnapshot(closedId, 800m, DateTimeOffset.UtcNow, 300m);

        var result = await handler.SettleAsync(new TreasurySettlementCommand(
            Admin, 400m, "تسوية: مرتب",
            CashTransactionType.Expense, "مرتبات", Guid.NewGuid(),
            "ExpenseEntry", Guid.NewGuid(), null));

        Assert.True(result.IsSuccess, result.Error);
        Assert.Null(result.Value!.CashTransactionId);
        Assert.Null(result.Value.ShiftId);
        var draw = Assert.Single(draws.Added);
        var part = Assert.Single(draw.Parts);
        Assert.Equal(closedId, part.ShiftId);
        Assert.False(part.ShiftWasOpen);
    }

    [Fact]
    public async Task Settle_RefusesWhenPoolIsShort_AndSavesNothing()
    {
        var (handler, draws, _) = Sut();
        draws.LatestClosed = new ClosedShiftCashSnapshot(Guid.NewGuid(), 800m, DateTimeOffset.UtcNow, 700m);

        var result = await handler.SettleAsync(new TreasurySettlementCommand(
            Admin, 200m, "تسوية", CashTransactionType.Expense, null, null, "ExpenseEntry", Guid.NewGuid(), null));

        Assert.False(result.IsSuccess);
        Assert.Contains("does not hold enough", result.Error);
        Assert.Empty(draws.Added);
    }

    [Fact]
    public async Task Settle_SameIdempotencyKey_ReturnsOriginalDrawWithoutPayingTwice()
    {
        var open = OpenShift(500m);
        var (handler, draws, _) = Sut(open);
        var sourceId = Guid.NewGuid();

        var first = await handler.SettleAsync(new TreasurySettlementCommand(
            Admin, 200m, "تسوية: مرتب", CashTransactionType.Expense, "مرتبات", null, "ExpenseEntry", sourceId, "dup"));
        var second = await handler.SettleAsync(new TreasurySettlementCommand(
            Admin, 200m, "تسوية: مرتب", CashTransactionType.Expense, "مرتبات", null, "ExpenseEntry", sourceId, "dup"));

        Assert.True(first.IsSuccess, first.Error);
        Assert.True(second.IsSuccess, second.Error);
        Assert.Equal(first.Value!.DrawId, second.Value!.DrawId);
        Assert.Equal(300m, open.ExpectedCash);
        Assert.Single(draws.Added);
        Assert.Equal(2, open.CashTransactions.Count); // opening + one settlement only
    }

    [Fact]
    public async Task Pool_WhenNothingOpen_IsLatestClosedCashMinusCollections()
    {
        var (handler, draws, _) = Sut();
        draws.LatestClosed = new ClosedShiftCashSnapshot(Guid.NewGuid(), 800m, DateTimeOffset.UtcNow, 300m);

        var pool = await handler.GetPoolAsync();

        Assert.True(pool.IsSuccess);
        Assert.Null(pool.Value!.OpenShiftId);
        Assert.Equal(500m, pool.Value.PoolTotal);
        var closed = Assert.Single(pool.Value.UncollectedClosedShifts);
        Assert.Equal(800m, closed.ActualCash);
        Assert.Equal(300m, closed.AlreadyCollected);
        Assert.Equal(500m, closed.Uncollected);
    }

    [Fact]
    public async Task Collect_MidShift_MovesDrawerCashOnceAndRecordsOwnerCollection()
    {
        var open = OpenShift(500m);
        var (handler, draws, audit) = Sut(open);

        var result = await handler.CollectAsync(new CollectFromTreasuryCommand(Admin, 200m, "تحصيل مالك", null));

        Assert.True(result.IsSuccess, result.Error);
        Assert.Equal(300m, open.ExpectedCash);
        var entry = open.CashTransactions.Last();
        Assert.Equal(CashTransactionType.OwnerCollection, entry.Type);
        Assert.Equal(CashDirection.Out, entry.Direction);
        Assert.Equal(200m, entry.Amount);
        Assert.Equal("تحصيل مالك", entry.Reason);

        var draw = Assert.Single(draws.Added);
        Assert.Equal(200m, draw.Amount);
        var part = Assert.Single(draw.Parts);
        Assert.Equal(open.Id, part.ShiftId);
        Assert.Equal(200m, part.Amount);
        Assert.True(part.ShiftWasOpen);
        Assert.Equal(300m, result.Value!.PoolAfter);
        Assert.Contains(audit.Entries, e => e.Action == "Treasury.OwnerCollected" && e.Actor == Admin);
    }

    [Fact]
    public async Task Collect_AfterHours_PartsAgainstLatestClosedShift()
    {
        var closedId = Guid.NewGuid();
        var (handler, draws, _) = Sut();
        draws.LatestClosed = new ClosedShiftCashSnapshot(closedId, 800m, DateTimeOffset.UtcNow, 0m);

        var result = await handler.CollectAsync(new CollectFromTreasuryCommand(Admin, 300m, "تحصيل", null));

        Assert.True(result.IsSuccess, result.Error);
        var draw = Assert.Single(draws.Added);
        var part = Assert.Single(draw.Parts);
        Assert.Equal(closedId, part.ShiftId);
        Assert.False(part.ShiftWasOpen);
        Assert.Equal(500m, result.Value!.PoolAfter);
    }

    [Fact]
    public async Task Collect_RefusesWhenPoolIsShort_AndSavesNothing()
    {
        var open = OpenShift(500m);
        var (handler, draws, audit) = Sut(open);

        var result = await handler.CollectAsync(new CollectFromTreasuryCommand(Admin, 600m, "تحصيل", null));

        Assert.False(result.IsSuccess);
        Assert.Equal(500m, open.ExpectedCash);
        Assert.Single(open.CashTransactions); // only the opening balance entry
        Assert.Empty(draws.Added);
        Assert.Empty(audit.Entries);
    }

    [Fact]
    public async Task Collect_RefusesWhenThereIsNoCashAnywhere()
    {
        var (handler, draws, _) = Sut();

        var result = await handler.CollectAsync(new CollectFromTreasuryCommand(Admin, 50m, "تحصيل", null));

        Assert.False(result.IsSuccess);
        Assert.Empty(draws.Added);
    }

    [Fact]
    public async Task Collect_RefusesWhenTwoShiftsAreOpen_NeverPicksOne()
    {
        var (handler, draws, _) = Sut(OpenShift(100m), OpenShift(200m));

        var result = await handler.CollectAsync(new CollectFromTreasuryCommand(Admin, 50m, "تحصيل", null));

        Assert.False(result.IsSuccess);
        Assert.Empty(draws.Added);
    }

    [Fact]
    public async Task Collect_RequiresReasonAndPositiveTwoDecimalAmount()
    {
        var open = OpenShift(500m);
        var (handler, draws, _) = Sut(open);

        Assert.False((await handler.CollectAsync(new CollectFromTreasuryCommand(Admin, 10m, " ", null))).IsSuccess);
        Assert.False((await handler.CollectAsync(new CollectFromTreasuryCommand(Admin, 0m, "تحصيل", null))).IsSuccess);
        Assert.False((await handler.CollectAsync(new CollectFromTreasuryCommand(Admin, -5m, "تحصيل", null))).IsSuccess);
        Assert.False((await handler.CollectAsync(new CollectFromTreasuryCommand(Admin, 10.005m, "تحصيل", null))).IsSuccess);
        Assert.False((await handler.CollectAsync(new CollectFromTreasuryCommand(Guid.Empty, 10m, "تحصيل", null))).IsSuccess);
        Assert.Equal(500m, open.ExpectedCash);
        Assert.Empty(draws.Added);
    }

    [Fact]
    public async Task Collect_SameIdempotencyKey_ReturnsOriginalDrawWithoutMovingCashTwice()
    {
        var open = OpenShift(500m);
        var (handler, draws, _) = Sut(open);

        var first = await handler.CollectAsync(new CollectFromTreasuryCommand(Admin, 200m, "تحصيل", "key-1"));
        var replay = await handler.CollectAsync(new CollectFromTreasuryCommand(Admin, 200m, "تحصيل", "key-1"));

        Assert.True(first.IsSuccess && replay.IsSuccess);
        Assert.Equal(first.Value!.DrawId, replay.Value!.DrawId);
        Assert.Equal(300m, open.ExpectedCash);
        Assert.Single(draws.Added);

        var different = await handler.CollectAsync(new CollectFromTreasuryCommand(Admin, 250m, "تحصيل", "key-1"));
        Assert.False(different.IsSuccess);
        Assert.Equal(300m, open.ExpectedCash);
    }

    [Fact]
    public async Task Pool_AfterCollectingFromClosedShift_DropsByCollectedAmount()
    {
        var closedId = Guid.NewGuid();
        var (handler, draws, _) = Sut();
        draws.LatestClosed = new ClosedShiftCashSnapshot(closedId, 800m, DateTimeOffset.UtcNow, 0m);

        await handler.CollectAsync(new CollectFromTreasuryCommand(Admin, 300m, "تحصيل", null));
        draws.LatestClosed = new ClosedShiftCashSnapshot(closedId, 800m, DateTimeOffset.UtcNow, 300m);

        var pool = await handler.GetPoolAsync();
        Assert.Equal(500m, pool.Value!.PoolTotal);
    }

    [Fact]
    public void Domain_OwnerCollection_IsOutAndReasonRequired()
    {
        var open = OpenShift(500m);

        Assert.Throws<BusinessRuleValidationException>(() =>
            open.RecordCash(CashTransactionType.OwnerCollection, CashDirection.In, 10m, Staff, "x"));
        Assert.Throws<BusinessRuleValidationException>(() =>
            open.RecordCash(CashTransactionType.OwnerCollection, CashDirection.Out, 10m, Staff, null));

        open.RecordCash(CashTransactionType.OwnerCollection, CashDirection.Out, 10m, Staff, "تحصيل مالك");
        Assert.Equal(490m, open.ExpectedCash);
    }
}
