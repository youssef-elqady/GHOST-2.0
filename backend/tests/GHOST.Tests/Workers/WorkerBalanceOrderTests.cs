using GHOST.Application.Abstractions.Auditing;
using GHOST.Application.Abstractions.Persistence;
using GHOST.Application.Workers;
using GHOST.Domain.Entities;

namespace GHOST.Tests.Workers;

/// <summary>The worker page balance is earned minus withdrawn for the month, whatever order the entries were made in.</summary>
public sealed class WorkerBalanceOrderTests
{
    private static readonly Guid Admin = Guid.NewGuid();

    private sealed class BalStore : IWorkerStore
    {
        public List<Worker> Workers { get; } = new();
        public List<WorkerWage> Wages { get; } = new();
        public List<WorkerMonthDays> Days { get; } = new();
        public List<WorkerWithdrawal> Withdrawals { get; } = new();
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
        public Task<WorkerWage?> GetWageInForceAsync(Guid w, DateOnly d, CancellationToken ct = default) => Task.FromResult(Wages.Where(x => x.WorkerId == w && x.EffectiveFrom <= d).OrderByDescending(x => x.EffectiveFrom).FirstOrDefault());
        public Task<WorkerWage?> GetWageStartingAsync(Guid w, DateOnly d, CancellationToken ct = default) => Task.FromResult(Wages.FirstOrDefault(x => x.WorkerId == w && x.EffectiveFrom == d));
        public Task AddWageAsync(WorkerWage w, CancellationToken ct = default) { Wages.Add(w); return Task.CompletedTask; }
        public Task<WorkerMonthDays?> GetDaysAsync(Guid w, DateOnly d, CancellationToken ct = default) => Task.FromResult(Days.FirstOrDefault(x => x.WorkerId == w && x.Month == d));
        public Task AddDaysAsync(WorkerMonthDays d, CancellationToken ct = default) { Days.Add(d); return Task.CompletedTask; }
        public Task<IReadOnlyDictionary<Guid, decimal>> WithdrawnByWorkerAsync(DateTimeOffset a, DateTimeOffset b, CancellationToken ct = default) => Task.FromResult<IReadOnlyDictionary<Guid, decimal>>(Withdrawals.Where(x => x.CreatedAt >= a && x.CreatedAt < b).GroupBy(x => x.WorkerId).ToDictionary(g => g.Key, g => g.Sum(x => x.ReversalOfId == null ? x.Amount : -x.Amount)));
        public Task<IReadOnlyDictionary<Guid, decimal>> DaysByWorkerAsync(DateOnly m, CancellationToken ct = default) => Task.FromResult<IReadOnlyDictionary<Guid, decimal>>(Days.Where(x => x.Month == m).ToDictionary(x => x.WorkerId, x => x.DaysWorked));
        public Task<IReadOnlyDictionary<Guid, decimal>> ShiftMinutesByUserAsync(DateTimeOffset a, DateTimeOffset b, DateTimeOffset n, CancellationToken ct = default) => Task.FromResult<IReadOnlyDictionary<Guid, decimal>>(new Dictionary<Guid, decimal>());
    }

    private sealed class Uow : IUnitOfWork
    {
        public Task<int> SaveChangesAsync(CancellationToken ct = default) => Task.FromResult(1);
    }

    private sealed class Audit : IAuditTrail
    {
        public void Record(Guid actor, string action, string entityType, string entityId, string? json = null) { }
    }

    [Fact]
    public async Task Withdrawal_made_before_the_wage_and_days_is_still_netted()
    {
        var store = new BalStore();
        var h = new WorkersHandler(store, new FakeShiftRepository(), new Uow(), new Audit(), new NoAttendanceStore(), new NoExpenses());
        var worker = (await h.CreateAsync("محمود صبري", null, Admin)).Value!;
        // 1) the withdrawal comes first (2 EGP), 2) then the wage, 3) then the days.
        store.Withdrawals.Add(WorkerWithdrawal.Record(worker.Id, 2m, Guid.NewGuid(), Guid.NewGuid(), Admin, null, null));
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        Assert.True((await h.SetWageAsync(worker.Id, 2100m, today.ToString("yyyy-MM-dd"), Admin)).IsSuccess);
        Assert.True((await h.SetDaysAsync(worker.Id, today.ToString("yyyy-MM"), 30m, Admin)).IsSuccess);

        var row = (await h.BalancesAsync(today.ToString("yyyy-MM"), DateTimeOffset.UtcNow)).Value!.Single(r => r.WorkerId == worker.Id);
        Assert.Equal(2100m, row.Earned);
        Assert.Equal(2m, row.Withdrawn);
        Assert.Equal(2098m, row.Balance);
    }
}
