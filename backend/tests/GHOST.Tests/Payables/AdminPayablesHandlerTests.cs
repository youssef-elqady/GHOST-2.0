using GHOST.Application.Abstractions.Auditing;
using GHOST.Application.Abstractions.Persistence;
using GHOST.Application.Cash;
using GHOST.Application.Payables;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;

namespace GHOST.Tests.Payables;

/// <summary>
/// Repaying the admin out of the treasury. The money leaves the same pool every other settlement leaves from, so a
/// repayment bigger than what the treasury holds is refused, a repayment bigger than what is still owed is refused, and
/// the same tap sent twice pays once.
/// </summary>
public sealed class AdminPayablesHandlerTests
{
    private static readonly Guid Admin = Guid.NewGuid();
    private static readonly Guid Staff = Guid.NewGuid();
    private static readonly DateTimeOffset Today = new(2026, 12, 11, 10, 0, 0, TimeSpan.FromHours(2));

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
        public Task<ClosedShiftCashSnapshot?> GetLatestClosedShiftCashAsync(CancellationToken ct = default) => Task.FromResult<ClosedShiftCashSnapshot?>(null);
        public Task AddDrawAsync(TreasuryDraw draw, CancellationToken ct = default) { Added.Add(draw); return Task.CompletedTask; }
        public Task<TreasuryDraw?> FindDrawByIdempotencyKeyAsync(string key, CancellationToken ct = default)
            => Task.FromResult(Added.FirstOrDefault(d => d.IdempotencyKey == key));
        public Task<IReadOnlyList<TreasuryDraw>> ListDrawsAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<TreasuryDraw>>(Added);
    }

    private sealed class Payables : IAdminPayableStore
    {
        public readonly List<AdminPayable> Added = new();
        public bool Reversed;
        public Task AddAsync(AdminPayable p, CancellationToken ct = default) { Added.Add(p); return Task.CompletedTask; }
        public Task<AdminPayable?> GetAsync(Guid id, CancellationToken ct = default) => Task.FromResult(Added.FirstOrDefault(p => p.Id == id));
        public Task<AdminPayable?> ForExpenseAsync(Guid expenseEntryId, CancellationToken ct = default)
            => Task.FromResult(Added.FirstOrDefault(p => p.ExpenseEntryId == expenseEntryId));
        public Task<AdminPayableSettlement?> SettlementByKeyAsync(string key, CancellationToken ct = default)
            => Task.FromResult(Added.SelectMany(p => p.Settlements).FirstOrDefault(s => s.IdempotencyKey == key));
        public Task<bool> ExpenseReversedAsync(Guid expenseEntryId, CancellationToken ct = default) => Task.FromResult(Reversed);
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

    private static Shift OpenShift(decimal opening)
        => new BusinessDay(new DateOnly(2026, 12, 11)).OpenShift(Staff, opening);

    private static (AdminPayablesHandler Handler, Payables Store, Draws Draws, Audit Audit) Sut(decimal drawer = 1000m)
    {
        var shift = OpenShift(drawer);
        var store = new Payables();
        var draws = new Draws();
        var audit = new Audit();
        var treasury = new TreasuryHandler(new Shifts(shift), draws, new Uow(), new Audit());
        return (new AdminPayablesHandler(store, treasury, new Uow(), audit), store, draws, audit);
    }

    private static AdminPayable Payable(decimal amount = 400m)
        => AdminPayable.Create(amount, "كهربا من جيبي", Today, Admin);

    [Fact]
    public async Task A_full_repayment_leaves_the_drawer_and_settles_the_payable()
    {
        var (handler, store, draws, audit) = Sut(1000m);
        var payable = Payable(400m);
        await store.AddAsync(payable);

        var result = await handler.SettleAsync(new SettleAdminPayableCommand(Admin, payable.Id, 400m, null, "k1"));

        Assert.True(result.IsSuccess, result.Error);
        Assert.Equal(0m, payable.Remaining);
        Assert.Single(draws.Added);
        Assert.Single(payable.Settlements);
        Assert.NotNull(payable.Settlements.Single().CashTransactionId);
        Assert.Contains("AdminPayable.Settled", audit.Actions);
    }

    [Fact]
    public async Task A_partial_repayment_leaves_the_rest_owed()
    {
        var (handler, store, _, _) = Sut(1000m);
        var payable = Payable(400m);
        await store.AddAsync(payable);

        var result = await handler.SettleAsync(new SettleAdminPayableCommand(Admin, payable.Id, 150m, "دفعة أولى", null));

        Assert.True(result.IsSuccess, result.Error);
        Assert.Equal(250m, payable.Remaining);
        Assert.Equal(150m, result.Value!.Settled);
        Assert.Equal(250m, result.Value.Remaining);
    }

    [Fact]
    public async Task A_repayment_above_what_is_owed_is_refused_and_writes_nothing()
    {
        var (handler, store, draws, _) = Sut(1000m);
        var payable = Payable(400m);
        await store.AddAsync(payable);

        var result = await handler.SettleAsync(new SettleAdminPayableCommand(Admin, payable.Id, 500m, null, null));

        Assert.False(result.IsSuccess);
        Assert.Empty(draws.Added);
        Assert.Empty(payable.Settlements);
        Assert.Equal(400m, payable.Remaining);
    }

    [Fact]
    public async Task A_repayment_bigger_than_the_treasury_is_refused()
    {
        var (handler, store, draws, _) = Sut(100m);
        var payable = Payable(400m);
        await store.AddAsync(payable);

        var result = await handler.SettleAsync(new SettleAdminPayableCommand(Admin, payable.Id, 300m, null, null));

        Assert.False(result.IsSuccess);
        Assert.Contains("treasury does not hold enough", result.Error);
        Assert.Empty(draws.Added);
        Assert.Equal(400m, payable.Remaining);
    }

    [Fact]
    public async Task The_same_tap_twice_pays_once()
    {
        var (handler, store, draws, _) = Sut(1000m);
        var payable = Payable(400m);
        await store.AddAsync(payable);

        var first = await handler.SettleAsync(new SettleAdminPayableCommand(Admin, payable.Id, 200m, null, "tap-1"));
        var second = await handler.SettleAsync(new SettleAdminPayableCommand(Admin, payable.Id, 200m, null, "tap-1"));

        Assert.True(first.IsSuccess, first.Error);
        Assert.True(second.IsSuccess, second.Error);
        Assert.Single(draws.Added);
        Assert.Single(payable.Settlements);
        Assert.Equal(200m, payable.SettledAmount);
        Assert.Equal(first.Value!.SettlementId, second.Value!.SettlementId);
    }

    [Fact]
    public async Task The_same_key_with_a_different_amount_is_refused()
    {
        var (handler, store, _, _) = Sut(1000m);
        var payable = Payable(400m);
        await store.AddAsync(payable);
        await handler.SettleAsync(new SettleAdminPayableCommand(Admin, payable.Id, 200m, null, "tap-2"));

        var second = await handler.SettleAsync(new SettleAdminPayableCommand(Admin, payable.Id, 100m, null, "tap-2"));

        Assert.False(second.IsSuccess);
        Assert.Equal(200m, payable.SettledAmount);
    }

    [Fact]
    public async Task A_key_already_used_on_another_payable_is_refused()
    {
        var (handler, store, draws, _) = Sut(1000m);
        var first = Payable(400m);
        var second = Payable(400m);
        await store.AddAsync(first);
        await store.AddAsync(second);
        await handler.SettleAsync(new SettleAdminPayableCommand(Admin, first.Id, 200m, null, "tap-3"));

        var reuse = await handler.SettleAsync(new SettleAdminPayableCommand(Admin, second.Id, 200m, null, "tap-3"));

        Assert.False(reuse.IsSuccess);
        Assert.Equal(400m, second.Remaining);
        Assert.Empty(second.Settlements);
        Assert.Single(draws.Added);
    }

    [Fact]
    public async Task A_payable_whose_expense_was_reversed_cannot_be_repaid()
    {
        var (handler, store, draws, _) = Sut(1000m);
        var payable = AdminPayable.Create(400m, "إيجار", Today, Admin, Guid.NewGuid());
        await store.AddAsync(payable);
        store.Reversed = true;

        var result = await handler.SettleAsync(new SettleAdminPayableCommand(Admin, payable.Id, 100m, null, null));

        Assert.False(result.IsSuccess);
        Assert.Contains("reversed", result.Error);
        Assert.Empty(draws.Added);
    }

    [Fact]
    public async Task An_unknown_payable_is_refused()
    {
        var (handler, _, _, _) = Sut(1000m);

        var result = await handler.SettleAsync(new SettleAdminPayableCommand(Admin, Guid.NewGuid(), 100m, null, null));

        Assert.False(result.IsSuccess);
        Assert.Contains("not found", result.Error);
    }
}
