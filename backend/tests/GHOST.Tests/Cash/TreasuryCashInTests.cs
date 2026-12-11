using GHOST.Application.Abstractions.Auditing;
using GHOST.Application.Abstractions.Persistence;
using GHOST.Application.Cash;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Domain.Exceptions;

namespace GHOST.Tests.Cash;

/// <summary>
/// Money that moves at the treasury level with no shift open (owner, 11 Dec 2026): a debt the Admin collected comes in,
/// a refund he pays back goes out, and both are part of the same treasury pool the owner collects from. The reason is
/// from his fixed list - a collected debt, or a refund - and nothing else enters the treasury.
/// </summary>
public sealed class TreasuryCashInTests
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

    private sealed class Treasury : ITreasuryRepository
    {
        public readonly List<TreasuryDraw> Draws = new();
        public readonly List<TreasuryCashIn> CashIns = new();
        public ClosedShiftCashSnapshot? LatestClosed;

        public Task<ClosedShiftCashSnapshot?> GetLatestClosedShiftCashAsync(CancellationToken ct = default) => Task.FromResult(LatestClosed);
        public Task AddDrawAsync(TreasuryDraw draw, CancellationToken ct = default) { Draws.Add(draw); return Task.CompletedTask; }
        public Task<TreasuryDraw?> FindDrawByIdempotencyKeyAsync(string key, CancellationToken ct = default)
            => Task.FromResult(Draws.FirstOrDefault(d => d.IdempotencyKey == key));
        public Task<IReadOnlyList<TreasuryDraw>> ListDrawsAsync(CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<TreasuryDraw>>(Draws);

        public Task<IReadOnlyList<TreasuryCashInBalance>> GetCashInBalancesAsync(CancellationToken ct = default)
        {
            var drawn = Draws.SelectMany(d => d.Parts).Where(p => p.CashInId is not null)
                .GroupBy(p => p.CashInId!.Value)
                .ToDictionary(g => g.Key, g => g.Sum(p => p.Amount));
            return Task.FromResult<IReadOnlyList<TreasuryCashInBalance>>(CashIns
                .Select(c => new TreasuryCashInBalance(c.Id, c.Purpose, c.Amount, drawn.GetValueOrDefault(c.Id), c.CreatedAt))
                .ToList());
        }

        public Task AddCashInAsync(TreasuryCashIn cashIn, CancellationToken ct = default) { CashIns.Add(cashIn); return Task.CompletedTask; }
        public Task<TreasuryCashIn?> FindCashInByIdempotencyKeyAsync(string key, CancellationToken ct = default)
            => Task.FromResult(CashIns.FirstOrDefault(c => c.IdempotencyKey == key));
        public Task<IReadOnlyList<TreasuryCashIn>> ListCashInsAsync(CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<TreasuryCashIn>>(CashIns);
    }

    private sealed class Audit : IAuditTrail
    {
        public readonly List<string> Actions = new();
        public void Record(Guid actorUserId, string action, string entityType, string entityId, string? newValuesJson = null)
            => Actions.Add(action);
    }

    private sealed class Uow : IUnitOfWork
    {
        public Task<int> SaveChangesAsync(CancellationToken cancellationToken = default) => Task.FromResult(1);
    }

    private static (TreasuryHandler Handler, Treasury Treasury) Sut(params Shift[] shifts)
    {
        var treasury = new Treasury();
        return (new TreasuryHandler(new Shifts(shifts), treasury, new Uow(), new Audit()), treasury);
    }

    private static Shift OpenShift(decimal opening)
    {
        var day = new BusinessDay(new DateOnly(2026, 12, 11));
        return day.OpenShift(Staff, opening);
    }

    [Fact]
    public async Task CollectedDebt_AddsToThePool_WithNoShiftOpen()
    {
        var (handler, _) = Sut();

        var recorded = await handler.RecordCashInAsync(new RecordTreasuryCashInCommand(Admin, 250m, TreasuryCashPurpose.DebtCollection, null, null));
        var pool = await handler.GetPoolAsync();

        Assert.True(recorded.IsSuccess);
        Assert.Equal(250m, pool.Value!.PoolTotal);
        Assert.Single(pool.Value.UnspentCashIns);
    }

    [Fact]
    public async Task RefundPaidBack_TakesFromThePool()
    {
        var (handler, _) = Sut();
        await handler.RecordCashInAsync(new RecordTreasuryCashInCommand(Admin, 300m, TreasuryCashPurpose.DebtCollection, null, null));

        var refund = await handler.RecordCashInAsync(new RecordTreasuryCashInCommand(Admin, 120m, TreasuryCashPurpose.Refund, null, null));
        var pool = await handler.GetPoolAsync();

        Assert.True(refund.IsSuccess);
        Assert.Equal(-120m, refund.Value!.SignedAmount);
        Assert.Equal(180m, pool.Value!.PoolTotal);
    }

    [Fact]
    public async Task RefundBiggerThanTheTreasury_IsRefused()
    {
        var (handler, treasury) = Sut();

        var refund = await handler.RecordCashInAsync(new RecordTreasuryCashInCommand(Admin, 120m, TreasuryCashPurpose.Refund, null, null));

        Assert.False(refund.IsSuccess);
        Assert.Empty(treasury.CashIns);
    }

    [Fact]
    public async Task Collection_DrawsTheDrawerFirst_ThenTheCollectedDebt()
    {
        var open = OpenShift(100m);
        var (handler, _) = Sut(open);
        await handler.RecordCashInAsync(new RecordTreasuryCashInCommand(Admin, 200m, TreasuryCashPurpose.DebtCollection, null, null));

        var collected = await handler.CollectAsync(new CollectFromTreasuryCommand(Admin, 250m, "إيداع", null));

        Assert.True(collected.IsSuccess);
        // 100 left the drawer as an OwnerCollection row; the other 150 came out of the collected debt.
        Assert.Equal(0m, open.ExpectedCash);
        Assert.Equal(50m, collected.Value!.PoolAfter);
    }

    [Fact]
    public async Task CashIn_IsIdempotent_OnTheSameKey()
    {
        var (handler, treasury) = Sut();
        var command = new RecordTreasuryCashInCommand(Admin, 75m, TreasuryCashPurpose.DebtCollection, null, "key-1");

        await handler.RecordCashInAsync(command);
        var again = await handler.RecordCashInAsync(command);

        Assert.True(again.IsSuccess);
        Assert.Single(treasury.CashIns);
    }

    [Fact]
    public void CashIn_RefusesAReasonThatIsNotOnTheList()
    {
        Assert.Throws<BusinessRuleValidationException>(() =>
            TreasuryCashIn.Create(50m, (TreasuryCashPurpose)9, Admin));
    }

    [Fact]
    public void CashIn_RefusesHalfASourceLink()
    {
        Assert.Throws<BusinessRuleValidationException>(() =>
            TreasuryCashIn.Create(50m, TreasuryCashPurpose.DebtCollection, Admin, sourceType: nameof(ManualDebt), sourceId: null));
    }

    [Fact]
    public void CashIn_RefusesZeroAndNegativeAmounts()
    {
        Assert.Throws<BusinessRuleValidationException>(() => TreasuryCashIn.Create(0m, TreasuryCashPurpose.DebtCollection, Admin));
        Assert.Throws<BusinessRuleValidationException>(() => TreasuryCashIn.Create(-5m, TreasuryCashPurpose.DebtCollection, Admin));
    }

    [Fact]
    public void Settlement_ComesInThroughAShiftOrThroughTheTreasury_NotBoth()
    {
        var debt = ManualDebt.Create("ولد", null, null, 100m, "شيبسي", Admin);

        Assert.Throws<BusinessRuleValidationException>(() =>
            debt.SettleFromTreasury(50m, Guid.Empty, Admin, null, null));

        var settlement = debt.SettleFromTreasury(50m, Guid.NewGuid(), Admin, null, null);
        Assert.Null(settlement.ShiftId);
        Assert.NotNull(settlement.CashInId);
        Assert.Equal(50m, debt.Remaining);
    }

    [Fact]
    public void PersonTake_NeedsTheDebtItIsChargedTo()
    {
        Assert.Throws<BusinessRuleValidationException>(() =>
            StaffConsumption.RecordForPerson(Guid.Empty, Guid.NewGuid(), 1m, 10m, 4m, DateTimeOffset.UtcNow, Admin));

        var take = StaffConsumption.RecordForPerson(Guid.NewGuid(), Guid.NewGuid(), 2m, 10m, 4m, DateTimeOffset.UtcNow, Admin);
        Assert.Null(take.StaffUserId);
        Assert.NotNull(take.ManualDebtId);
        Assert.Equal(20m, take.Amount);
        Assert.True(take.IsPersonTake);
    }
}
