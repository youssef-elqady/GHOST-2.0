using GHOST.Application.Abstractions.Auditing;
using GHOST.Application.Abstractions.Persistence;
using GHOST.Application.Workers;
using GHOST.Domain.Entities;

namespace GHOST.Tests.Workers;

/// <summary>Deactivating a person: hidden from lists and withdrawals, history untouched, same name comes back, cashier accounts refused.</summary>
public sealed class WorkerDeactivateTests
{
    private static readonly Guid Admin = Guid.NewGuid();

    private sealed class Store : IWorkerStore
    {
        public List<Worker> Workers { get; } = new();
        public Task<IReadOnlyList<Worker>> ListActiveAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<Worker>>(Workers.Where(w => w.IsActive).ToList());
        public Task<Worker?> GetAsync(Guid id, CancellationToken ct = default) => Task.FromResult(Workers.FirstOrDefault(w => w.Id == id));
        public Task<Worker?> FindByNormalizedNameAsync(string n, CancellationToken ct = default) => Task.FromResult(Workers.FirstOrDefault(w => w.NormalizedName == n));
        public Task AddAsync(Worker w, CancellationToken ct = default) { Workers.Add(w); return Task.CompletedTask; }
        public Task<bool> UserExistsAsync(Guid userId, CancellationToken ct = default) => Task.FromResult(true);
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

    private sealed class Uow : IUnitOfWork
    {
        public int Saves;
        public Task<int> SaveChangesAsync(CancellationToken ct = default) { Saves++; return Task.FromResult(1); }
    }

    private sealed class Audit : IAuditTrail
    {
        public List<string> Actions { get; } = new();
        public void Record(Guid actor, string action, string entityType, string entityId, string? json = null) => Actions.Add(action);
    }

    private static (WorkersHandler handler, Store store, Uow uow, Audit audit) Setup()
    {
        var store = new Store(); var uow = new Uow(); var audit = new Audit();
        return (new WorkersHandler(store, new FakeShiftRepository(), uow, audit, new NoAttendanceStore(), new NoExpenses()), store, uow, audit);
    }

    [Fact]
    public async Task Deactivate_hides_the_person_from_the_list_and_keeps_the_row()
    {
        var (h, store, uow, audit) = Setup();
        var created = (await h.CreateAsync("ropy", null, Admin)).Value!;
        var r = await h.DeactivateAsync(created.Id, Admin);
        Assert.True(r.IsSuccess);
        Assert.Empty(await h.ListAsync());
        Assert.Single(store.Workers);
        Assert.False(store.Workers[0].IsActive);
        Assert.Contains("Worker.Deactivated", audit.Actions);
        Assert.True(uow.Saves >= 2);
    }

    [Fact]
    public async Task Deactivated_person_cannot_take_a_withdrawal_or_be_deactivated_twice()
    {
        var (h, _, _, _) = Setup();
        var created = (await h.CreateAsync("ropy", null, Admin)).Value!;
        await h.DeactivateAsync(created.Id, Admin);
        Assert.False((await h.DeactivateAsync(created.Id, Admin)).IsSuccess);
        var w = await h.RecordWithdrawalAsync(new RecordWorkerWithdrawalCommand(created.Id, 5m, Guid.NewGuid(), null, null));
        Assert.False(w.IsSuccess);
        Assert.Equal("Worker was not found.", w.Error);
    }

    [Fact]
    public async Task Adding_the_same_name_again_brings_the_same_person_back_without_a_duplicate()
    {
        var (h, store, _, audit) = Setup();
        var created = (await h.CreateAsync("محمد روي", null, Admin)).Value!;
        await h.DeactivateAsync(created.Id, Admin);
        var again = await h.CreateAsync("محمد  روي", null, Admin);
        Assert.True(again.IsSuccess);
        Assert.Equal(created.Id, again.Value!.Id);
        Assert.Single(store.Workers);
        Assert.Single(await h.ListAsync());
        Assert.Contains("Worker.Reactivated", audit.Actions);
    }

    [Fact]
    public async Task A_person_linked_to_a_staff_account_cannot_be_deactivated()
    {
        var (h, store, _, _) = Setup();
        var created = (await h.CreateAsync("كاشير", Guid.NewGuid(), Admin)).Value!;
        var r = await h.DeactivateAsync(created.Id, Admin);
        Assert.False(r.IsSuccess);
        Assert.True(store.Workers[0].IsActive);
    }

    [Fact]
    public async Task Unknown_person_and_empty_actor_are_refused()
    {
        var (h, _, uow, _) = Setup();
        Assert.False((await h.DeactivateAsync(Guid.NewGuid(), Admin)).IsSuccess);
        Assert.False((await h.DeactivateAsync(Guid.NewGuid(), Guid.Empty)).IsSuccess);
        Assert.Equal(0, uow.Saves);
    }
}
