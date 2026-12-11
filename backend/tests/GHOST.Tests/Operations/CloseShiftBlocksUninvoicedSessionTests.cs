using GHOST.Application.Abstractions.Persistence;
using GHOST.Application.BusinessDays.CloseShift;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Infrastructure.Persistence;
using GHOST.Infrastructure.Persistence.Repositories;
using Microsoft.EntityFrameworkCore;

namespace GHOST.Tests.Operations;

/// <summary>
/// A shift cannot close while a session that ended in it has no invoice. The query runs on the EF in-memory provider (logic only,
/// not the SQL Server translation); the handler runs on fakes. Running sessions are deliberately NOT blocked (sessions span a handover).
/// </summary>
public sealed class CloseShiftBlocksUninvoicedSessionTests
{
    private static readonly Guid Staff = Guid.NewGuid();

    private static GHOSTDbContext NewDb(string name)
        => new(new DbContextOptionsBuilder<GHOSTDbContext>().UseInMemoryDatabase(name).Options);

    private static Session CompletedIn(GHOSTDbContext db, Shift shift)
    {
        var session = new Session(shift.Id, Guid.NewGuid(), PlayType.Single, 60m);
        session.CompleteSession(shift.Id);
        db.Sessions.Add(session);
        return session;
    }

    [Fact]
    public async Task GuardCountsOnlyCompletedSessionsOfThisShiftWithoutAPaidOrRefundedInvoice()
    {
        var name = Guid.NewGuid().ToString("N");
        var day = new BusinessDay(new DateOnly(2026, 12, 2));
        var shift = day.OpenShift(Staff, 100m);
        var otherShift = new BusinessDay(new DateOnly(2026, 12, 3)).OpenShift(Guid.NewGuid(), 100m);
        await using (var db = NewDb(name))
        {
            db.Shifts.AddRange(shift, otherShift);
            CompletedIn(db, shift);                                  // counts
            CompletedIn(db, otherShift);                             // ended in another shift: not this shift's
            var paid = CompletedIn(db, shift);                       // invoiced: does not count
            db.Sessions.Add(new Session(shift.Id, Guid.NewGuid(), PlayType.Single, 60m)); // still running: not counted
            var cancelled = new Session(shift.Id, Guid.NewGuid(), PlayType.Single, 60m);
            cancelled.CancelSession(shift.Id, "test");               // cancelled: not counted
            db.Sessions.Add(cancelled);
            await db.SaveChangesAsync();
            db.Sales.Add(Sale.CheckoutCash(shift, Staff, "GS-2026-90001", Array.Empty<Sale.ProductLine>(), new Sale.GamingLine(paid, "Gaming session"), null, "k-guard-1"));
            await db.SaveChangesAsync();
        }

        await using var read = NewDb(name);
        var guard = new UninvoicedSessionGuard(read);
        Assert.Equal(1, await guard.CountCompletedWithoutInvoiceAsync(shift.Id));
        Assert.Equal(1, await guard.CountCompletedWithoutInvoiceAsync(otherShift.Id));
        Assert.Equal(0, await guard.CountCompletedWithoutInvoiceAsync(Guid.NewGuid()));
    }

    [Fact]
    public async Task HandlerRefusesToCloseWhileASessionIsUninvoiced_AndChangesNothing()
    {
        var day = new BusinessDay(new DateOnly(2026, 12, 2));
        var shift = day.OpenShift(Staff, 100m);
        var uow = new CountingUnitOfWork();
        var handler = new CloseShiftHandler(new OneDayRepository(day), uow, new NoAudit(), new NoUser(), new FixedGuard(2), new NoDebts(), new Names());

        var result = await handler.HandleAsync(new CloseShiftCommand(day.Id, shift.Id, 100m, null));

        Assert.False(result.IsSuccess);
        Assert.StartsWith("This shift has completed sessions that are not invoiced yet", result.Error);
        Assert.Equal(ShiftStatus.Open, shift.Status);
        Assert.Equal(0, uow.SaveCalls);
    }

    [Fact]
    public async Task HandlerClosesNormallyWhenNothingIsPending()
    {
        var day = new BusinessDay(new DateOnly(2026, 12, 2));
        var shift = day.OpenShift(Staff, 100m);
        var uow = new CountingUnitOfWork();
        var handler = new CloseShiftHandler(new OneDayRepository(day), uow, new NoAudit(), new NoUser(), new FixedGuard(0), new NoDebts(), new Names());

        var result = await handler.HandleAsync(new CloseShiftCommand(day.Id, shift.Id, 100m, null));

        Assert.True(result.IsSuccess, result.Error);
        Assert.Equal(ShiftStatus.Closed, shift.Status);
        Assert.Equal(1, uow.SaveCalls);
    }

    [Fact]
    public async Task RunningSessionsDoNotBlockClose_FlaggedRisk_SessionsSpanAHandover()
    {
        // Real guard + real query: an ACTIVE session in the shift does not stop the shift from closing (current behaviour, unchanged).
        var name = Guid.NewGuid().ToString("N");
        var day = new BusinessDay(new DateOnly(2026, 12, 2));
        var shift = day.OpenShift(Staff, 100m);
        await using var db = NewDb(name);
        db.Shifts.Add(shift);
        db.Sessions.Add(new Session(shift.Id, Guid.NewGuid(), PlayType.Single, 60m));
        await db.SaveChangesAsync();
        var handler = new CloseShiftHandler(new OneDayRepository(day), new CountingUnitOfWork(), new NoAudit(), new NoUser(), new UninvoicedSessionGuard(db), new NoDebts(), new Names());

        var result = await handler.HandleAsync(new CloseShiftCommand(day.Id, shift.Id, 100m, null));

        Assert.True(result.IsSuccess, result.Error);
        Assert.Equal(ShiftStatus.Closed, shift.Status);
    }

    private sealed class NoAudit : GHOST.Application.Abstractions.Auditing.IAuditTrail
    {
        public void Record(Guid actor, string action, string type, string id, string? json = null) { }
    }

    private sealed class NoUser : GHOST.Application.Abstractions.CurrentUser.ICurrentUser
    {
        public Guid? UserId { get; } = Guid.NewGuid();
        public bool IsAuthenticated => true;
        public bool IsAdmin => false;
        public bool IsStaff => true;
    }

    private sealed class NoDebts : GHOST.Application.Debts.IManualDebtStore
    {
        public Task<System.Collections.Generic.IReadOnlyList<GHOST.Domain.Entities.ManualDebt>> ListForPersonAsync(Guid customerId, CancellationToken ct = default)
            => Task.FromResult<System.Collections.Generic.IReadOnlyList<GHOST.Domain.Entities.ManualDebt>>(System.Array.Empty<GHOST.Domain.Entities.ManualDebt>());
        public Task<System.Collections.Generic.IReadOnlyList<GHOST.Domain.Entities.StaffConsumption>> ListConsumptionsAsync(System.Collections.Generic.IReadOnlyCollection<Guid> debtIds, CancellationToken ct = default)
            => Task.FromResult<System.Collections.Generic.IReadOnlyList<GHOST.Domain.Entities.StaffConsumption>>(System.Array.Empty<GHOST.Domain.Entities.StaffConsumption>());
        public Task<System.Collections.Generic.IReadOnlyList<GHOST.Domain.Entities.CashTransaction>> ListCashMovementsAsync(System.Collections.Generic.IReadOnlyCollection<Guid> debtIds, CancellationToken ct = default)
            => Task.FromResult<System.Collections.Generic.IReadOnlyList<GHOST.Domain.Entities.CashTransaction>>(System.Array.Empty<GHOST.Domain.Entities.CashTransaction>());

        public Task<GHOST.Domain.Entities.ManualDebt?> GetAsync(Guid id, CancellationToken cancellationToken = default)
            => Task.FromResult<GHOST.Domain.Entities.ManualDebt?>(null);
        public Task<IReadOnlyList<GHOST.Domain.Entities.ManualDebt>> ListAsync(bool includeHidden, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<GHOST.Domain.Entities.ManualDebt>>(Array.Empty<GHOST.Domain.Entities.ManualDebt>());
        public Task AddAsync(GHOST.Domain.Entities.ManualDebt debt, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<GHOST.Domain.Entities.ManualDebt?> FindByKeyAsync(string key, CancellationToken cancellationToken = default)
            => Task.FromResult<GHOST.Domain.Entities.ManualDebt?>(null);
        public Task<GHOST.Domain.Entities.ManualDebtSettlement?> FindSettlementByKeyAsync(string key, CancellationToken cancellationToken = default)
            => Task.FromResult<GHOST.Domain.Entities.ManualDebtSettlement?>(null);
    }

    private sealed class Names : IStaffNameLookup
    {
        public Task<string?> GetNameAsync(Guid userId, CancellationToken cancellationToken = default)
            => Task.FromResult<string?>("كاشير تجريبي");
    }

    private sealed class FixedGuard(int count) : IUninvoicedSessionGuard
    {
        public Task<int> CountCompletedWithoutInvoiceAsync(Guid shiftId, CancellationToken cancellationToken = default) => Task.FromResult(count);
    }

    private sealed class OneDayRepository(BusinessDay day) : IBusinessDayRepository
    {
        public Task<BusinessDay?> GetForShiftOpeningAsync(Guid businessDayId, CancellationToken cancellationToken = default) => Task.FromResult<BusinessDay?>(businessDayId == day.Id ? day : null);
        public Task<BusinessDay?> GetByDateAsync(DateOnly businessDate, CancellationToken cancellationToken = default) => Task.FromResult<BusinessDay?>(businessDate == day.BusinessDate ? day : null);
        public Task<BusinessDay?> GetOpenAsync(CancellationToken cancellationToken = default) => Task.FromResult<BusinessDay?>(day.IsClosed ? null : day);
        public Task AddAsync(BusinessDay businessDay, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class CountingUnitOfWork : IUnitOfWork
    {
        public int SaveCalls { get; private set; }
        public Task<int> SaveChangesAsync(CancellationToken cancellationToken = default) { SaveCalls++; return Task.FromResult(1); }
    }
}
