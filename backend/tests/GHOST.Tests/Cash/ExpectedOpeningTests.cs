using GHOST.Application.Abstractions.Auditing;
using GHOST.Application.Abstractions.Persistence;
using GHOST.Application.Cash;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;

namespace GHOST.Tests.Cash;

/// <summary>
/// The number the shift screen shows at opening is what the drawer actually holds now, not the last closing figure:
/// if the owner collected money between shifts, the remainder is what the next shift opens with (owner, 19:13).
/// </summary>
public sealed class ExpectedOpeningTests
{
    private static readonly Guid Admin = Guid.NewGuid();

    private sealed class Shifts(ClosedShiftCashSnapshot? latest, params Shift[] rows) : IShiftRepository
    {
        /// <summary>The same rule the real repository applies: the last counted cash less what left the drawer after
        /// the close. The handler must read the suggestion from here, so the fake carries it too.</summary>
        public Task<decimal?> CashInDrawerNowAsync(CancellationToken ct = default)
            => Task.FromResult(latest is null ? (decimal?)null : latest.ActualCash - latest.AlreadyCollected);

        public Task<Shift?> GetWithCashAsync(Guid id, CancellationToken ct = default) => Task.FromResult(rows.FirstOrDefault(s => s.Id == id));
        public Task<Shift?> GetAsync(Guid id, CancellationToken ct = default) => Task.FromResult(rows.FirstOrDefault(s => s.Id == id));
        public Task<IReadOnlyList<Shift>> GetOpenShiftsForUserWithCashAsync(Guid userId, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<Shift>>(rows.Where(s => s.StaffUserId == userId && s.Status == ShiftStatus.Open).ToList());
        public Task<IReadOnlyList<Shift>> GetOpenShiftsWithCashAsync(CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<Shift>>(rows.Where(s => s.Status == ShiftStatus.Open).ToList());
        public Task<bool> HandoverExistsAsync(Guid fromShiftId, Guid toShiftId, CancellationToken ct = default) => Task.FromResult(false);
        public Task AddHandoverAsync(ShiftHandover handover, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class Draws(ClosedShiftCashSnapshot? latest) : ITreasuryRepository
    {
        public Task<System.Collections.Generic.IReadOnlyList<GHOST.Application.Cash.TreasuryCashInBalance>> GetCashInBalancesAsync(CancellationToken ct = default)
            => Task.FromResult<System.Collections.Generic.IReadOnlyList<GHOST.Application.Cash.TreasuryCashInBalance>>(System.Array.Empty<GHOST.Application.Cash.TreasuryCashInBalance>());
        public Task AddCashInAsync(GHOST.Domain.Entities.TreasuryCashIn cashIn, CancellationToken ct = default) => Task.CompletedTask;
        public Task<GHOST.Domain.Entities.TreasuryCashIn?> FindCashInByIdempotencyKeyAsync(string key, CancellationToken ct = default)
            => Task.FromResult<GHOST.Domain.Entities.TreasuryCashIn?>(null);
        public Task<System.Collections.Generic.IReadOnlyList<GHOST.Domain.Entities.TreasuryCashIn>> ListCashInsAsync(CancellationToken ct = default)
            => Task.FromResult<System.Collections.Generic.IReadOnlyList<GHOST.Domain.Entities.TreasuryCashIn>>(System.Array.Empty<GHOST.Domain.Entities.TreasuryCashIn>());

        public Task<ClosedShiftCashSnapshot?> GetLatestClosedShiftCashAsync(CancellationToken ct = default) => Task.FromResult(latest);
        public Task AddDrawAsync(TreasuryDraw draw, CancellationToken ct = default) => Task.CompletedTask;
        public Task<TreasuryDraw?> FindDrawByIdempotencyKeyAsync(string key, CancellationToken ct = default) => Task.FromResult<TreasuryDraw?>(null);
        public Task<IReadOnlyList<TreasuryDraw>> ListDrawsAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<TreasuryDraw>>(Array.Empty<TreasuryDraw>());
    }

    private sealed class Uow : IUnitOfWork
    {
        public Task<int> SaveChangesAsync(CancellationToken ct = default) => Task.FromResult(0);
    }

    private sealed class Audit : IAuditTrail
    {
        public void Record(Guid userId, string action, string entityType, string entityId, string? details = null) { }
    }

    private static TreasuryHandler Handler(ClosedShiftCashSnapshot? latest, params Shift[] open)
        => new(new Shifts(latest, open), new Draws(latest), new Uow(), new Audit());

    [Fact]
    public async Task Closed_at_100_and_admin_collects_50_the_next_shift_opens_at_50()
    {
        // The owner's example (Dec 6): the shift closed at 100, the admin collected 50, the next shift opens at 50.
        var latest = new ClosedShiftCashSnapshot(Guid.NewGuid(), 100m, DateTimeOffset.UtcNow, AlreadyCollected: 50m);
        Assert.Equal(50m, await Handler(latest).GetExpectedOpeningAsync());
    }

    [Fact]
    public async Task Opening_with_no_collection_is_the_last_closing()
    {
        var latest = new ClosedShiftCashSnapshot(Guid.NewGuid(), 500m, DateTimeOffset.UtcNow, AlreadyCollected: 0m);
        Assert.Equal(500m, await Handler(latest).GetExpectedOpeningAsync());
    }

    [Fact]
    public async Task Opening_after_an_owner_collection_between_shifts_is_the_remainder()
    {
        // The shift closed with 500 and the owner collected 200 afterwards: the drawer now holds 300.
        var latest = new ClosedShiftCashSnapshot(Guid.NewGuid(), 500m, DateTimeOffset.UtcNow, AlreadyCollected: 200m);
        Assert.Equal(300m, await Handler(latest).GetExpectedOpeningAsync());
    }

    [Fact]
    public async Task A_surplus_of_100_carries_the_counted_1100_forward_not_the_expected_1000()
    {
        // The owner's worked example: expected 1,000, counted 1,100, surplus 100. The next shift opens with the counted
        // 1,100. The expected 1,000 and the 100 surplus are not part of the opening figure and are never sent to staff.
        var latest = new ClosedShiftCashSnapshot(Guid.NewGuid(), ActualCash: 1100m, DateTimeOffset.UtcNow, AlreadyCollected: 0m);

        Assert.Equal(1100m, await Handler(latest).GetExpectedOpeningAsync());
    }

    [Fact]
    public async Task Opening_on_a_database_that_never_closed_a_shift_is_zero()
    {
        Assert.Equal(0m, await Handler(null).GetExpectedOpeningAsync());
    }

    [Fact]
    public async Task Opening_is_unknown_while_a_shift_is_still_open()
    {
        var open = new BusinessDay(new DateOnly(2026, 12, 3)).OpenShift(Admin, 100m);
        Assert.Null(await Handler(null, open).GetExpectedOpeningAsync());
    }
}
