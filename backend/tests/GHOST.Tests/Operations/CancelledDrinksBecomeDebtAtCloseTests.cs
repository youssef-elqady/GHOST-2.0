using GHOST.Application.Abstractions.Persistence;
using GHOST.Application.BusinessDays.CloseShift;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Infrastructure.Persistence;
using GHOST.Infrastructure.Persistence.Repositories;
using Microsoft.EntityFrameworkCore;

namespace GHOST.Tests.Operations;

/// <summary>
/// Owner, 6 Dec 2026: a drink from a cancelled session that nobody charged becomes a debt on the staff member who owned the session.
/// It is chargeable on the till until the cancelling shift closes; at close it becomes the debt and leaves the carried list in the same
/// save, so it is a drink OR a debt, never both. Runs on the EF in-memory provider (logic, not SQL Server translation).
/// </summary>
public sealed class CancelledDrinksBecomeDebtAtCloseTests
{
    private static readonly Guid SessionOwner = Guid.NewGuid();
    private static readonly Guid Closer = Guid.NewGuid();

    [Fact]
    public async Task Closing_the_shift_turns_a_waiting_drink_into_one_debt_on_the_session_owner_and_takes_it_off_the_list()
    {
        var db = new GHOSTDbContext(new DbContextOptionsBuilder<GHOSTDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString("N")).Options);
        var ownerShift = new BusinessDay(new DateOnly(2026, 12, 5)).OpenShift(SessionOwner, 100m);
        var day = new BusinessDay(new DateOnly(2026, 12, 6));
        var closingShift = day.OpenShift(Closer, 100m);
        var tea = Product.CreateActive("شاي", null, null, "مشروبات", "كوباية", 15m, Closer, trackStock: true);
        tea.ApplyMovement(StockMovementType.Purchase, 20m, Closer, "opening", unitCost: 5m);
        var session = new Session(ownerShift.Id, Guid.NewGuid(), PlayType.Single, 60m);
        session.CancelSession(closingShift.Id, "test");
        var item = new SessionItem(session.Id, tea.Id, 2m, SessionOwner);
        db.Shifts.AddRange(ownerShift, closingShift);
        db.Products.Add(tea);
        db.Sessions.Add(session);
        db.SessionItems.Add(item);
        await db.SaveChangesAsync();
        var items = new SessionItemRepository(db);
        Assert.Single(await items.ListUnchargedFromCancelledAsync()); // chargeable on the till before the close

        var debts = new Debts();
        var handler = new CloseShiftHandler(new OneDayRepository(day), new Uow(db), new NoAudit(), new User(), new NoGuard(), debts,
            new Names(), new CarriedDrinkSettlement(db));

        var result = await handler.HandleAsync(new CloseShiftCommand(day.Id, closingShift.Id, 100m, null));

        Assert.True(result.IsSuccess, result.Error);
        var debt = Assert.Single(debts.Added);
        Assert.Equal(30m, debt.Amount);                         // shelf price 15 x quantity 2
        Assert.Equal("الموظف صاحب الجلسة", debt.DebtorName);    // the session owner, not the shift's closer
        Assert.Contains("شاي", debt.Reason);
        Assert.Empty(await items.ListUnchargedFromCancelledAsync());   // gone from the carried list: cannot be charged as well
        Assert.True((await db.SessionItems.AsNoTracking().SingleAsync(i => i.Id == item.Id)).IsRemoved); // a later checkout refuses removed items
        Assert.Equal(20m, (await db.Products.AsNoTracking().SingleAsync(p => p.Id == tea.Id)).StockQuantity); // no stock moved
    }

    [Fact]
    public async Task A_second_close_records_no_second_debt()
    {
        var db = new GHOSTDbContext(new DbContextOptionsBuilder<GHOSTDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString("N")).Options);
        var ownerShift = new BusinessDay(new DateOnly(2026, 12, 5)).OpenShift(SessionOwner, 100m);
        var closingShift = new BusinessDay(new DateOnly(2026, 12, 6)).OpenShift(Closer, 100m);
        var tea = Product.CreateActive("شاي", null, null, "مشروبات", "كوباية", 15m, Closer, trackStock: true);
        var session = new Session(ownerShift.Id, Guid.NewGuid(), PlayType.Single, 60m);
        session.CancelSession(closingShift.Id, "test");
        db.Shifts.AddRange(ownerShift, closingShift);
        db.Products.Add(tea);
        db.Sessions.Add(session);
        db.SessionItems.Add(new SessionItem(session.Id, tea.Id, 1m, SessionOwner));
        await db.SaveChangesAsync();
        var settle = new CarriedDrinkSettlement(db);

        Assert.Single(await settle.TakeWaitingDrinksAsync(closingShift.Id, Closer));
        await db.SaveChangesAsync();
        Assert.Empty(await settle.TakeWaitingDrinksAsync(closingShift.Id, Closer));
    }

    private sealed class NoAudit : GHOST.Application.Abstractions.Auditing.IAuditTrail
    {
        public void Record(Guid actor, string action, string type, string id, string? json = null) { }
    }

    private sealed class User : GHOST.Application.Abstractions.CurrentUser.ICurrentUser
    {
        public Guid? UserId { get; } = Closer;
        public bool IsAuthenticated => true;
        public bool IsAdmin => false;
        public bool IsStaff => true;
    }

    private sealed class Names : IStaffNameLookup
    {
        public Task<string?> GetNameAsync(Guid userId, CancellationToken cancellationToken = default)
            => Task.FromResult<string?>(userId == SessionOwner ? "الموظف صاحب الجلسة" : "الكاشير اللي قفل");
    }

    private sealed class NoGuard : IUninvoicedSessionGuard
    {
        public Task<int> CountCompletedWithoutInvoiceAsync(Guid shiftId, CancellationToken cancellationToken = default) => Task.FromResult(0);
    }

    private sealed class Uow(GHOSTDbContext db) : IUnitOfWork
    {
        public Task<int> SaveChangesAsync(CancellationToken cancellationToken = default) => db.SaveChangesAsync(cancellationToken);
    }

    private sealed class Debts : GHOST.Application.Debts.IManualDebtStore
    {
        public Task<System.Collections.Generic.IReadOnlyList<GHOST.Domain.Entities.ManualDebt>> ListForPersonAsync(Guid customerId, CancellationToken ct = default)
            => Task.FromResult<System.Collections.Generic.IReadOnlyList<GHOST.Domain.Entities.ManualDebt>>(System.Array.Empty<GHOST.Domain.Entities.ManualDebt>());
        public Task<System.Collections.Generic.IReadOnlyList<GHOST.Domain.Entities.StaffConsumption>> ListConsumptionsAsync(System.Collections.Generic.IReadOnlyCollection<Guid> debtIds, CancellationToken ct = default)
            => Task.FromResult<System.Collections.Generic.IReadOnlyList<GHOST.Domain.Entities.StaffConsumption>>(System.Array.Empty<GHOST.Domain.Entities.StaffConsumption>());
        public Task<System.Collections.Generic.IReadOnlyList<GHOST.Domain.Entities.CashTransaction>> ListCashMovementsAsync(System.Collections.Generic.IReadOnlyCollection<Guid> debtIds, CancellationToken ct = default)
            => Task.FromResult<System.Collections.Generic.IReadOnlyList<GHOST.Domain.Entities.CashTransaction>>(System.Array.Empty<GHOST.Domain.Entities.CashTransaction>());

        public List<ManualDebt> Added { get; } = new();
        public Task<ManualDebt?> GetAsync(Guid id, CancellationToken cancellationToken = default) => Task.FromResult<ManualDebt?>(null);
        public Task<IReadOnlyList<ManualDebt>> ListAsync(bool includeHidden, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<ManualDebt>>(Added);
        public Task AddAsync(ManualDebt debt, CancellationToken cancellationToken = default) { Added.Add(debt); return Task.CompletedTask; }
        public Task<ManualDebt?> FindByKeyAsync(string key, CancellationToken cancellationToken = default) => Task.FromResult<ManualDebt?>(null);
        public Task<ManualDebtSettlement?> FindSettlementByKeyAsync(string key, CancellationToken cancellationToken = default) => Task.FromResult<ManualDebtSettlement?>(null);
    }

    private sealed class OneDayRepository(BusinessDay day) : IBusinessDayRepository
    {
        public Task<BusinessDay?> GetForShiftOpeningAsync(Guid businessDayId, CancellationToken cancellationToken = default) => Task.FromResult<BusinessDay?>(businessDayId == day.Id ? day : null);
        public Task<BusinessDay?> GetByDateAsync(DateOnly businessDate, CancellationToken cancellationToken = default) => Task.FromResult<BusinessDay?>(businessDate == day.BusinessDate ? day : null);
        public Task<BusinessDay?> GetOpenAsync(CancellationToken cancellationToken = default) => Task.FromResult<BusinessDay?>(day.IsClosed ? null : day);
        public Task AddAsync(BusinessDay businessDay, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
