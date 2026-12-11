using GHOST.Application.Abstractions.Persistence;
using GHOST.Application.BusinessDays.CloseShift;
using GHOST.Application.Common.Exceptions;
using GHOST.Domain.Entities;
using Microsoft.Extensions.DependencyInjection;

namespace GHOST.Tests;

public sealed class CloseShiftHandlerTests
{
    [Fact]
    public async Task HandleAsync_ClosesShiftAndReturnsCashDifference()
    {
        var day = new BusinessDay(new DateOnly(2026, 10, 19));
        var shift = day.OpenShift(Guid.NewGuid(), 250m);
        shift.RecordCash(GHOST.Domain.Enums.CashTransactionType.StockPurchaseReversal, GHOST.Domain.Enums.CashDirection.In, 150m, shift.StaffUserId, "test top-up");
        var repository = new FakeBusinessDayRepository(day);
        var unitOfWork = new FakeUnitOfWork();
        var handler = Handler(repository, unitOfWork);

        var result = await handler.HandleAsync(new CloseShiftCommand(
            day.Id, shift.Id, 375m, "مشتريات نقدية مسجلة"));

        Assert.True(result.IsSuccess, result.Error);
        var snapshot = Assert.IsType<ClosedShiftSnapshot>(result.Value);
        Assert.Equal("Closed", snapshot.Status);
        Assert.Equal(400m, snapshot.ExpectedCash);
        Assert.Equal(375m, snapshot.ActualCash);
        Assert.Equal(-25m, snapshot.CashDifference);
        Assert.Equal("مشتريات نقدية مسجلة", snapshot.ClosingReason);
        Assert.Equal(1, unitOfWork.SaveCalls);
    }

    [Fact]
    public async Task HandleAsync_RejectsCashDifferenceWithoutReason()
    {
        var day = new BusinessDay(new DateOnly(2026, 10, 19));
        var shift = day.OpenShift(Guid.NewGuid(), 250m);
        shift.RecordCash(GHOST.Domain.Enums.CashTransactionType.StockPurchaseReversal, GHOST.Domain.Enums.CashDirection.In, 150m, shift.StaffUserId, "test top-up");
        var repository = new FakeBusinessDayRepository(day);
        var unitOfWork = new FakeUnitOfWork();
        var handler = Handler(repository, unitOfWork);

        var result = await handler.HandleAsync(new CloseShiftCommand(
            day.Id, shift.Id, 375m, null));

        Assert.False(result.IsSuccess);
        Assert.Contains("reason is required", result.Error);
        Assert.Equal("Open", shift.Status.ToString());
        Assert.Equal(0, unitOfWork.SaveCalls);
    }

    [Fact]
    public async Task HandleAsync_ReturnsFailureWhenPersistenceConflicts()
    {
        var day = new BusinessDay(new DateOnly(2026, 10, 19));
        var shift = day.OpenShift(Guid.NewGuid(), 250m);
        var repository = new FakeBusinessDayRepository(day);
        var unitOfWork = new ConflictUnitOfWork();
        var handler = Handler(repository, unitOfWork);

        var result = await handler.HandleAsync(new CloseShiftCommand(
            day.Id, shift.Id, 250m, null));

        Assert.False(result.IsSuccess);
        Assert.Contains("conflicts", result.Error);
        Assert.Equal(1, unitOfWork.SaveCalls);
    }

    [Fact]
    public async Task HandleAsync_RejectsShiftFromAnotherBusinessDay()
    {
        var day = new BusinessDay(new DateOnly(2026, 10, 19));
        var otherDay = new BusinessDay(new DateOnly(2026, 10, 20));
        var shift = otherDay.OpenShift(Guid.NewGuid(), 250m);
        var repository = new FakeBusinessDayRepository(day);
        var unitOfWork = new FakeUnitOfWork();
        var handler = Handler(repository, unitOfWork);

        var result = await handler.HandleAsync(new CloseShiftCommand(
            day.Id, shift.Id, 250m, null));

        Assert.False(result.IsSuccess);
        Assert.Contains("not found", result.Error);
        Assert.Equal("Open", shift.Status.ToString());
        Assert.Equal(0, unitOfWork.SaveCalls);
    }

    [Fact]
    public async Task HandleAsync_DeficitAsStaffDebt_RecordsDebtOnTheShiftStaff()
    {
        var day = new BusinessDay(new DateOnly(2026, 10, 19));
        var shift = day.OpenShift(Guid.NewGuid(), 250m);
        var repository = new FakeBusinessDayRepository(day);
        var unitOfWork = new FakeUnitOfWork();
        var debts = new FakeManualDebtStore();
        var names = new FakeStaffNameLookup("كاشير تجريبي");
        var currentUser = new FakeCurrentUser(Guid.NewGuid());
        var handler = new CloseShiftHandler(repository, unitOfWork, new FakeAudit(), currentUser, new FakeUninvoicedGuard(), debts, names);

        var result = await handler.HandleAsync(new CloseShiftCommand(
            day.Id, shift.Id, 200m, "نقص عند العد", DeficitAsStaffDebt: true));

        Assert.True(result.IsSuccess, result.Error);
        var debt = Assert.Single(debts.Added);
        Assert.Equal(50m, debt.Amount);
        Assert.Equal("كاشير تجريبي", debt.DebtorName);
        Assert.Equal(ManualDebtStatus.Open, debt.Status);
        Assert.Contains("عجز", debt.Reason);
        Assert.Equal(currentUser.UserId!.Value, debt.RecordedById);
        Assert.Equal(debt.Id, result.Value!.StaffDebtId);
        Assert.Equal(1, unitOfWork.SaveCalls);
    }

    [Fact]
    public async Task HandleAsync_DeficitFlagWithoutDebt_RecordsNothing()
    {
        var day = new BusinessDay(new DateOnly(2026, 10, 19));
        var shift = day.OpenShift(Guid.NewGuid(), 250m);
        var repository = new FakeBusinessDayRepository(day);
        var unitOfWork = new FakeUnitOfWork();
        var debts = new FakeManualDebtStore();
        var names = new FakeStaffNameLookup("كاشير تجريبي");
        var handler = new CloseShiftHandler(repository, unitOfWork, new FakeAudit(), new FakeCurrentUser(Guid.NewGuid()), new FakeUninvoicedGuard(), debts, names);

        var result = await handler.HandleAsync(new CloseShiftCommand(
            day.Id, shift.Id, 200m, "نقص عند العد"));

        Assert.True(result.IsSuccess, result.Error);
        Assert.Empty(debts.Added);
        Assert.Null(result.Value!.StaffDebtId);
    }

    [Fact]
    public async Task HandleAsync_DeficitOnMeWithoutReason_ClosesAndNamesTheOpenerInTheDebt()
    {
        var opener = Guid.NewGuid();
        var day = new BusinessDay(new DateOnly(2026, 10, 19));
        var shift = day.OpenShift(opener, 250m);
        var repository = new FakeBusinessDayRepository(day);
        var unitOfWork = new FakeUnitOfWork();
        var debts = new FakeManualDebtStore();
        var names = new FakeStaffNameLookup("محمد روبي");
        var currentUser = new FakeCurrentUser(Guid.NewGuid());
        var handler = new CloseShiftHandler(repository, unitOfWork, new FakeAudit(), currentUser, new FakeUninvoicedGuard(), debts, names);

        // Ticking "عليا" is his own explanation: the money is on him, so the system writes the reason and names him.
        var result = await handler.HandleAsync(new CloseShiftCommand(
            day.Id, shift.Id, 200m, null, DeficitAsStaffDebt: true));

        Assert.True(result.IsSuccess, result.Error);
        Assert.Equal("Closed", shift.Status.ToString());
        var debt = Assert.Single(debts.Added);
        Assert.Equal(50m, debt.Amount);
        Assert.Equal("محمد روبي", debt.DebtorName);
        Assert.Contains("محمد روبي", debt.Reason);
        Assert.Contains("محمد روبي", shift.ClosingReason);
    }

    [Fact]
    public async Task HandleAsync_ShortageWithoutReasonAndWithoutDeficitOnMe_IsStillRefused()
    {
        var day = new BusinessDay(new DateOnly(2026, 10, 19));
        var shift = day.OpenShift(Guid.NewGuid(), 250m);
        var repository = new FakeBusinessDayRepository(day);
        var unitOfWork = new FakeUnitOfWork();
        var debts = new FakeManualDebtStore();
        var names = new FakeStaffNameLookup("محمد روبي");
        var handler = new CloseShiftHandler(repository, unitOfWork, new FakeAudit(), new FakeCurrentUser(Guid.NewGuid()), new FakeUninvoicedGuard(), debts, names);

        var result = await handler.HandleAsync(new CloseShiftCommand(day.Id, shift.Id, 200m, null));

        Assert.False(result.IsSuccess);
        Assert.Contains("reason", result.Error);
        Assert.Equal("Open", shift.Status.ToString());
        Assert.Empty(debts.Added);
        Assert.Equal(0, unitOfWork.SaveCalls);
    }

    [Fact]
    public async Task HandleAsync_DeficitFlagWithSurplus_RecordsNoDebt()
    {
        var day = new BusinessDay(new DateOnly(2026, 10, 19));
        var shift = day.OpenShift(Guid.NewGuid(), 250m);
        var repository = new FakeBusinessDayRepository(day);
        var unitOfWork = new FakeUnitOfWork();
        var debts = new FakeManualDebtStore();
        var names = new FakeStaffNameLookup("كاشير تجريبي");
        var currentUser = new FakeCurrentUser(Guid.NewGuid());
        var handler = new CloseShiftHandler(repository, unitOfWork, new FakeAudit(), currentUser, new FakeUninvoicedGuard(), debts, names);

        var result = await handler.HandleAsync(new CloseShiftCommand(
            day.Id, shift.Id, 300m, null, DeficitAsStaffDebt: true));

        Assert.True(result.IsSuccess, result.Error);
        Assert.Equal(50m, result.Value!.CashDifference);
        Assert.Empty(debts.Added);
        Assert.Null(result.Value!.StaffDebtId);
    }

    /// <summary>
    /// Every collaborator the handler needs, so a test that is not about one of them does not have to name it.
    /// </summary>
    private static CloseShiftHandler Handler(IBusinessDayRepository repository, IUnitOfWork unitOfWork)
        => new(repository, unitOfWork, new FakeAudit(), new FakeCurrentUser(Guid.NewGuid()),
            new FakeUninvoicedGuard(), new FakeManualDebtStore(), new FakeStaffNameLookup("كاشير تجريبي"));

    /// <summary>
    /// The five collaborators used to be optional, so a registration that went missing made the handler silently skip the
    /// uninvoiced-session guard, drop the audit row and lose who closed the shift. A close like that looks clean and is not
    /// (owner's review, 4 Dec 2026). A missing registration now fails where it is used, not months later in a report.
    /// </summary>
    [Fact]
    public void A_missing_guard_registration_fails_the_container_instead_of_dropping_the_guard()
    {
        var services = new ServiceCollection();
        services.AddScoped(_ => (IBusinessDayRepository)new FakeBusinessDayRepository(new BusinessDay(new DateOnly(2026, 10, 19))));
        services.AddScoped(_ => (IUnitOfWork)new FakeUnitOfWork());
        services.AddScoped(_ => (GHOST.Application.Abstractions.Auditing.IAuditTrail)new FakeAudit());
        services.AddScoped(_ => (GHOST.Application.Abstractions.CurrentUser.ICurrentUser)new FakeCurrentUser(Guid.NewGuid()));
        services.AddScoped(_ => (GHOST.Application.Debts.IManualDebtStore)new FakeManualDebtStore());
        services.AddScoped(_ => (IStaffNameLookup)new FakeStaffNameLookup("كاشير تجريبي"));
        // IUninvoicedSessionGuard is deliberately not registered.
        services.AddScoped<CloseShiftHandler>();

        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();

        var error = Assert.Throws<InvalidOperationException>(() =>
            scope.ServiceProvider.GetRequiredService<CloseShiftHandler>());
        Assert.Contains(nameof(IUninvoicedSessionGuard), error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_null_collaborator_is_refused_at_construction()
    {
        var repository = new FakeBusinessDayRepository(new BusinessDay(new DateOnly(2026, 10, 19)));
        var unitOfWork = new FakeUnitOfWork();
        var audit = new FakeAudit();
        var currentUser = new FakeCurrentUser(Guid.NewGuid());
        var guard = new FakeUninvoicedGuard();
        var debts = new FakeManualDebtStore();
        var names = new FakeStaffNameLookup("كاشير تجريبي");

        Assert.Throws<ArgumentNullException>(() => new CloseShiftHandler(repository, unitOfWork, audit, currentUser, null!, debts, names));
        Assert.Throws<ArgumentNullException>(() => new CloseShiftHandler(repository, unitOfWork, null!, currentUser, guard, debts, names));
        Assert.Throws<ArgumentNullException>(() => new CloseShiftHandler(repository, unitOfWork, audit, null!, guard, debts, names));
    }

    private sealed class FakeAudit : GHOST.Application.Abstractions.Auditing.IAuditTrail
    {
        public void Record(Guid actor, string action, string type, string id, string? json = null) { }
    }

    private sealed class FakeUninvoicedGuard : IUninvoicedSessionGuard
    {
        public Task<int> CountCompletedWithoutInvoiceAsync(Guid shiftId, CancellationToken cancellationToken = default)
            => Task.FromResult(0);
    }

    private sealed class FakeManualDebtStore : GHOST.Application.Debts.IManualDebtStore
    {
        public Task<System.Collections.Generic.IReadOnlyList<GHOST.Domain.Entities.ManualDebt>> ListForPersonAsync(Guid customerId, CancellationToken ct = default)
            => Task.FromResult<System.Collections.Generic.IReadOnlyList<GHOST.Domain.Entities.ManualDebt>>(System.Array.Empty<GHOST.Domain.Entities.ManualDebt>());
        public Task<System.Collections.Generic.IReadOnlyList<GHOST.Domain.Entities.StaffConsumption>> ListConsumptionsAsync(System.Collections.Generic.IReadOnlyCollection<Guid> debtIds, CancellationToken ct = default)
            => Task.FromResult<System.Collections.Generic.IReadOnlyList<GHOST.Domain.Entities.StaffConsumption>>(System.Array.Empty<GHOST.Domain.Entities.StaffConsumption>());
        public Task<System.Collections.Generic.IReadOnlyList<GHOST.Domain.Entities.CashTransaction>> ListCashMovementsAsync(System.Collections.Generic.IReadOnlyCollection<Guid> debtIds, CancellationToken ct = default)
            => Task.FromResult<System.Collections.Generic.IReadOnlyList<GHOST.Domain.Entities.CashTransaction>>(System.Array.Empty<GHOST.Domain.Entities.CashTransaction>());

        public List<ManualDebt> Added { get; } = new();

        public Task<ManualDebt?> GetAsync(Guid id, CancellationToken cancellationToken = default)
            => Task.FromResult(Added.FirstOrDefault(d => d.Id == id));

        public Task<IReadOnlyList<ManualDebt>> ListAsync(bool includeHidden, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<ManualDebt>>(Added);

        public Task AddAsync(ManualDebt debt, CancellationToken cancellationToken = default)
        {
            Added.Add(debt);
            return Task.CompletedTask;
        }

        public Task<ManualDebt?> FindByKeyAsync(string key, CancellationToken cancellationToken = default)
            => Task.FromResult(Added.FirstOrDefault(d => d.IdempotencyKey == key));

        public Task<ManualDebtSettlement?> FindSettlementByKeyAsync(string key, CancellationToken cancellationToken = default)
            => Task.FromResult<ManualDebtSettlement?>(null);
    }

    private sealed class FakeStaffNameLookup : IStaffNameLookup
    {
        private readonly string? _name;

        public FakeStaffNameLookup(string? name) => _name = name;

        public Task<string?> GetNameAsync(Guid userId, CancellationToken cancellationToken = default)
            => Task.FromResult(_name);
    }

    private sealed class FakeCurrentUser : GHOST.Application.Abstractions.CurrentUser.ICurrentUser
    {
        public FakeCurrentUser(Guid userId) => UserId = userId;

        public Guid? UserId { get; }
        public bool IsAuthenticated => true;
        public bool IsAdmin => false;
        public bool IsStaff => true;
        public IReadOnlyCollection<string> Roles => Array.Empty<string>();
    }

    private sealed class FakeBusinessDayRepository : IBusinessDayRepository
    {
        private readonly BusinessDay _day;

        public FakeBusinessDayRepository(BusinessDay day) => _day = day;

        public Task<BusinessDay?> GetForShiftOpeningAsync(
            Guid businessDayId,
            CancellationToken cancellationToken = default)
            => Task.FromResult<BusinessDay?>(
                businessDayId == _day.Id ? _day : null);

        public Task<BusinessDay?> GetByDateAsync(
            DateOnly businessDate,
            CancellationToken cancellationToken = default)
            => Task.FromResult<BusinessDay?>(
                businessDate == _day.BusinessDate ? _day : null);

        public Task<BusinessDay?> GetOpenAsync(
            CancellationToken cancellationToken = default)
            => Task.FromResult<BusinessDay?>(_day.IsClosed ? null : _day);

        public Task AddAsync(
            BusinessDay businessDay,
            CancellationToken cancellationToken = default)
            => Task.CompletedTask;
    }

    private sealed class FakeUnitOfWork : IUnitOfWork
    {
        public int SaveCalls { get; private set; }

        public Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
        {
            SaveCalls++;
            return Task.FromResult(1);
        }
    }

    private sealed class ConflictUnitOfWork : IUnitOfWork
    {
        public int SaveCalls { get; private set; }

        public Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
        {
            SaveCalls++;
            throw new PersistenceConflictException(
                "This operation conflicts with an existing record.");
        }
    }
}
