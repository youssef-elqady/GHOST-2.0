using GHOST.Application.Abstractions.Auditing;
using GHOST.Application.Abstractions.Persistence;
using GHOST.Application.Expenses;
using GHOST.Application.Workers;
using GHOST.Domain.Entities;
using GHOST.Infrastructure.Identity;
using GHOST.Infrastructure.Persistence;
using GHOST.Infrastructure.Persistence.Repositories;
using Microsoft.EntityFrameworkCore;

namespace GHOST.Tests.Workers;

/// <summary>
/// The real stack behind one worker test: the in-memory database with the real WorkerStore, ShiftRepository,
/// AttendanceStore and ExpenseQueries, so a test can prove the cash actually moved and the row actually landed instead
/// of proving a fake was called. Every read that matters for money goes through <see cref="NewContext"/>, which sees only
/// what was saved - a movement the handler started and then refused must not show up there.
/// </summary>
internal sealed class WorkerTestWorld
{
    private readonly DbContextOptions<GHOSTDbContext> _options;

    private WorkerTestWorld(DbContextOptions<GHOSTDbContext> options)
    {
        _options = options;
        Audit = new RecordingAudit();
    }

    public RecordingAudit Audit { get; }

    /// <summary>
    /// The handler with a fresh context behind it, the way one request gets one scope in the app. A handler that kept the
    /// context from an earlier call would answer from a shift it loaded before the test closed it.
    /// </summary>
    public WorkersHandler Handler
    {
        get
        {
            var db = new GHOSTDbContext(_options);
            return new WorkersHandler(new WorkerStore(db), new ShiftRepository(db), new UnitOfWork(db), Audit,
                new AttendanceStore(db), new ExpenseQueries(db));
        }
    }

    public static WorkerTestWorld New()
        => new(new DbContextOptionsBuilder<GHOSTDbContext>()
            .UseInMemoryDatabase($"worker-{Guid.NewGuid():N}")
            .Options);

    /// <summary>A context over the same stored data. One per request in the app, one per assertion here.</summary>
    public GHOSTDbContext NewContext() => new(_options);

    public async Task<Shift> OpenShiftAsync(DateOnly day, Guid staffUserId, decimal openingCash)
    {
        await using var db = NewContext();
        var businessDay = new BusinessDay(day);
        var shift = businessDay.OpenShift(staffUserId, openingCash);
        db.BusinessDays.Add(businessDay);
        await db.SaveChangesAsync();
        return shift;
    }

    public async Task<Worker> AddWorkerAsync(string name, Guid? linkedUserId = null)
    {
        await using var db = NewContext();
        var worker = Worker.Create(name, null, linkedUserId);
        db.Workers.Add(worker);
        await db.SaveChangesAsync();
        return worker;
    }

    /// <summary>A staff account, so a ledger row can name who took the money.</summary>
    public async Task AddUserAsync(Guid id, string fullName)
    {
        await using var db = NewContext();
        db.Users.Add(new ApplicationUser { Id = id, UserName = id.ToString("N"), FullName = fullName });
        await db.SaveChangesAsync();
    }

    /// <summary>Closes a stored shift with the cash it actually holds, so a closed shift is really closed in the test.</summary>
    public async Task CloseShiftAsync(Guid shiftId, decimal actualCash)
    {
        await using var db = NewContext();
        var shift = await db.Shifts.Include(s => s.CashTransactions).SingleAsync(s => s.Id == shiftId);
        shift.Close(actualCash, null);
        await db.SaveChangesAsync();
    }

    /// <summary>The cash the drawer really holds, read back from storage.</summary>
    public async Task<decimal> ExpectedCashAsync(Guid shiftId)
    {
        await using var db = NewContext();
        return (await db.Shifts.SingleAsync(s => s.Id == shiftId)).ExpectedCash;
    }

    public async Task<IReadOnlyList<CashTransaction>> CashMovementsAsync(Guid shiftId)
    {
        await using var db = NewContext();
        return await db.CashTransactions.Where(c => c.ShiftId == shiftId).OrderBy(c => c.CreatedAt).ToListAsync();
    }

    public async Task<IReadOnlyList<WorkerWithdrawal>> WithdrawalsAsync()
    {
        await using var db = NewContext();
        return await db.WorkerWithdrawals.OrderBy(w => w.CreatedAt).ToListAsync();
    }
}

/// <summary>Keeps every audit entry a handler wrote, in order, so a test can say what was recorded about a money move.</summary>
internal sealed class RecordingAudit : IAuditTrail
{
    public List<(Guid Actor, string Action, string EntityType, string EntityId, string? Json)> Entries { get; } = new();

    public void Record(Guid actor, string action, string entityType, string entityId, string? json = null)
        => Entries.Add((actor, action, entityType, entityId, json));

    public bool Has(string action) => Entries.Any(e => e.Action == action);
}

internal sealed class CountingUnitOfWork : IUnitOfWork
{
    public int Saves { get; private set; }

    public Task<int> SaveChangesAsync(CancellationToken ct = default)
    {
        Saves++;
        return Task.FromResult(1);
    }
}

/// <summary>Day rates and attendance rows a balance test hands to the handler, filtered the way the real store filters.</summary>
internal sealed class FakeAttendance : IAttendanceStore
{
    public List<WorkerDayRate> Rates { get; } = new();
    public List<WorkerAttendance> Rows { get; } = new();

    public Task<IReadOnlyList<WorkerDayRate>> DayRatesAsync(DateOnly upTo, CancellationToken ct = default)
        => Task.FromResult<IReadOnlyList<WorkerDayRate>>(Rates.Where(r => r.EffectiveFrom <= upTo).ToList());

    public Task<WorkerDayRate?> GetDayRateStartingAsync(Guid workerId, DateOnly from, CancellationToken ct = default)
        => Task.FromResult(Rates.FirstOrDefault(r => r.WorkerId == workerId && r.EffectiveFrom == from));

    public Task AddDayRateAsync(WorkerDayRate rate, CancellationToken ct = default)
    {
        Rates.Add(rate);
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<WorkerAttendance>> AttendanceAsync(DateOnly from, DateOnly toExclusive, CancellationToken ct = default)
        => Task.FromResult<IReadOnlyList<WorkerAttendance>>(Rows.Where(a => a.Day >= from && a.Day < toExclusive).ToList());

    public Task<WorkerAttendance?> GetAttendanceAsync(Guid workerId, DateOnly day, CancellationToken ct = default)
        => Task.FromResult(Rows.FirstOrDefault(a => a.WorkerId == workerId && a.Day == day));

    public Task<WorkerAttendance?> GetAttendanceForShiftAsync(Guid workerId, Guid shiftId, CancellationToken ct = default)
        => Task.FromResult(Rows.FirstOrDefault(a => a.WorkerId == workerId && a.ShiftId == shiftId));

    public Task AddAttendanceAsync(WorkerAttendance row, CancellationToken ct = default)
    {
        Rows.Add(row);
        return Task.CompletedTask;
    }
}

/// <summary>The salaries page's own money, for a balance test that needs a cashier to have taken something.</summary>
internal sealed class FakeExpenses : IExpenseQueries
{
    public Dictionary<Guid, decimal> Taken { get; } = new();

    /// <summary>The salary ledger as the handler reads it: a row here is what the month's salaries page would show.</summary>
    public Dictionary<Guid, SalaryRow> SalaryRows { get; } = new();

    public Task<ExpensePage> ListAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken = default)
        => Task.FromResult(new ExpensePage(Array.Empty<ExpenseRow>(), Array.Empty<ExpenseCategoryRow>(), 0m, 0m, 0m, 0m));

    public Task<IReadOnlyList<string>> GetCategoriesAsync(CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());

    public Task<SalaryPage> GetSalariesAsync(DateOnly month, CancellationToken cancellationToken = default)
    {
        var rows = SalaryRows.Values.ToArray();
        return Task.FromResult(new SalaryPage(month, month.AddMonths(1), rows, rows.Sum(r => r.MonthlyAmount),
            rows.Sum(r => r.Due), rows.Sum(r => r.Paid), rows.Sum(r => r.Remaining)));
    }

    public Task<IReadOnlyList<SalaryRecordRow>> GetSalaryRecordAsync(Guid staffUserId, DateOnly uptoMonth, int months, CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<SalaryRecordRow>>(Array.Empty<SalaryRecordRow>());

    public Task<IReadOnlyDictionary<Guid, decimal>> TakenByStaffUserAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyDictionary<Guid, decimal>>(new Dictionary<Guid, decimal>(Taken));

    public Task<ConsumptionPage> GetConsumptionsAsync(DateTimeOffset from, DateTimeOffset to, Guid? staffUserId, CancellationToken cancellationToken = default)
        => Task.FromResult(new ConsumptionPage(Array.Empty<ConsumptionRow>(), 0m, 0m));
}

/// <summary>
/// The worker tables as the handler sees them, in memory. The month scoping of withdrawals is the store's job and is
/// proven against the real store elsewhere; here every withdrawal counts, so a test never depends on the machine's clock.
/// </summary>
internal sealed class FakeWorkerStore : IWorkerStore
{
    public List<Worker> Workers { get; } = new();
    public List<WorkerWage> Wages { get; } = new();
    public List<WorkerMonthDays> Days { get; } = new();
    public List<WorkerWithdrawal> Withdrawals { get; } = new();
    public List<WorkerWithdrawalRowDto> LedgerRows { get; } = new();

    /// <summary>Open cashier minutes for the whole month.</summary>
    public Dictionary<Guid, decimal> Minutes { get; } = new();

    /// <summary>Open cashier minutes from the first of the month up to the day a rate started.</summary>
    public Dictionary<Guid, decimal> MinutesBeforeSwitch { get; } = new();

    /// <summary>When set, a minute request that ends at or before it is answered from <see cref="MinutesBeforeSwitch"/>.</summary>
    public DateTimeOffset? SwitchAt { get; set; }

    public List<(DateTimeOffset From, DateTimeOffset To)> MinuteRanges { get; } = new();

    // ---- what a guard test needs the store to answer or to refuse (all of these keep the store's normal behaviour at
    // their defaults, so no existing test changes).

    /// <summary>What UserExistsAsync answers. A linked staff account exists unless a test says it does not.</summary>
    public bool UserExists { get; set; } = true;

    /// <summary>What UserAlreadyLinkedAsync answers.</summary>
    public bool UserAlreadyLinked { get; set; }

    /// <summary>When set, GetAsync answers this instead of the stored rows: a row a read cannot reach.</summary>
    public Func<Guid, Worker?>? GetOverride { get; set; }

    /// <summary>Answers the next name lookups in order, so a first read can miss and a second can find a winner.</summary>
    public Queue<Worker?> FindResults { get; } = new();

    /// <summary>When set, the matching write throws it: a store that lost a race.</summary>
    public Exception? AddFails { get; set; }
    public Exception? AddWageFails { get; set; }
    public Exception? AddDaysFails { get; set; }
    public Exception? AddWithdrawalFails { get; set; }
    public (DateTimeOffset From, DateTimeOffset To)? LastLedgerRange { get; private set; }
    public Guid? LastLedgerWorkerId { get; private set; }

    public Task<IReadOnlyList<Worker>> ListActiveAsync(CancellationToken ct = default)
        => Task.FromResult<IReadOnlyList<Worker>>(Workers.Where(w => w.IsActive).ToList());

    public Task<Worker?> GetAsync(Guid id, CancellationToken ct = default)
        => Task.FromResult(GetOverride is { } answer ? answer(id) : Workers.FirstOrDefault(w => w.Id == id));

    public Task<Worker?> FindByNormalizedNameAsync(string normalizedName, CancellationToken ct = default)
        => Task.FromResult(FindResults.Count > 0 ? FindResults.Dequeue() : Workers.FirstOrDefault(w => w.NormalizedName == normalizedName));

    public Task AddAsync(Worker worker, CancellationToken ct = default)
    {
        if (AddFails is { } refusal) throw refusal;
        Workers.Add(worker);
        return Task.CompletedTask;
    }

    public Task<bool> UserExistsAsync(Guid userId, CancellationToken ct = default) => Task.FromResult(UserExists);
    public Task<bool> UserAlreadyLinkedAsync(Guid userId, CancellationToken ct = default) => Task.FromResult(UserAlreadyLinked);

    public Task<IReadOnlyList<WorkerWithdrawalRowDto>> ListForWorkerAsync(Guid workerId, DateTimeOffset fromInclusive, DateTimeOffset toExclusive, CancellationToken ct = default)
    {
        LastLedgerWorkerId = workerId;
        LastLedgerRange = (fromInclusive, toExclusive);
        return Task.FromResult<IReadOnlyList<WorkerWithdrawalRowDto>>(LedgerRows.Where(r => r.CreatedAt >= fromInclusive && r.CreatedAt < toExclusive).ToList());
    }

    public Task<WorkerWithdrawal?> GetWithdrawalByKeyAsync(Guid userId, string key, CancellationToken ct = default)
        => Task.FromResult(Withdrawals.FirstOrDefault(w => w.CreatedById == userId && w.IdempotencyKey == key));

    public Task<WorkerWithdrawal?> GetWithdrawalAsync(Guid id, CancellationToken ct = default)
        => Task.FromResult(Withdrawals.FirstOrDefault(w => w.Id == id));

    public Task<bool> IsReversedAsync(Guid withdrawalId, CancellationToken ct = default)
        => Task.FromResult(Withdrawals.Any(w => w.ReversalOfId == withdrawalId));

    public Task AddWithdrawalAsync(WorkerWithdrawal withdrawal, CancellationToken ct = default)
    {
        if (AddWithdrawalFails is { } refusal) throw refusal;
        Withdrawals.Add(withdrawal);
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<MyWorkerWithdrawalDto>> ListForShiftByUserAsync(Guid shiftId, Guid userId, CancellationToken ct = default)
        => Task.FromResult<IReadOnlyList<MyWorkerWithdrawalDto>>(Withdrawals
            .Where(w => w.ShiftId == shiftId && w.CreatedById == userId && w.ReversalOfId is null
                        && !Withdrawals.Any(r => r.ReversalOfId == w.Id))
            .Select(w => new MyWorkerWithdrawalDto(w.Id, Workers.FirstOrDefault(x => x.Id == w.WorkerId)?.Name ?? string.Empty, w.Amount, w.Note, w.CreatedAt))
            .ToList());

    public Task<WorkerWage?> GetWageInForceAsync(Guid workerId, DateOnly onDay, CancellationToken ct = default)
        => Task.FromResult(Wages.Where(w => w.WorkerId == workerId && w.EffectiveFrom <= onDay)
            .OrderByDescending(w => w.EffectiveFrom).FirstOrDefault());

    public Task<WorkerWage?> GetWageStartingAsync(Guid workerId, DateOnly from, CancellationToken ct = default)
        => Task.FromResult(Wages.FirstOrDefault(w => w.WorkerId == workerId && w.EffectiveFrom == from));

    public Task AddWageAsync(WorkerWage wage, CancellationToken ct = default)
    {
        if (AddWageFails is { } refusal) throw refusal;
        Wages.Add(wage);
        return Task.CompletedTask;
    }

    public Task<WorkerMonthDays?> GetDaysAsync(Guid workerId, DateOnly month, CancellationToken ct = default)
        => Task.FromResult(Days.FirstOrDefault(d => d.WorkerId == workerId && d.Month == month));

    public Task AddDaysAsync(WorkerMonthDays days, CancellationToken ct = default)
    {
        if (AddDaysFails is { } refusal) throw refusal;
        Days.Add(days);
        return Task.CompletedTask;
    }

    public Task<IReadOnlyDictionary<Guid, decimal>> WithdrawnByWorkerAsync(DateTimeOffset fromInclusive, DateTimeOffset toExclusive, CancellationToken ct = default)
        => Task.FromResult<IReadOnlyDictionary<Guid, decimal>>(Withdrawals
            .GroupBy(w => w.WorkerId)
            .ToDictionary(g => g.Key, g => g.Sum(w => w.ReversalOfId is null ? w.Amount : -w.Amount)));

    public Task<IReadOnlyDictionary<Guid, decimal>> DaysByWorkerAsync(DateOnly month, CancellationToken ct = default)
        => Task.FromResult<IReadOnlyDictionary<Guid, decimal>>(Days.Where(d => d.Month == month)
            .ToDictionary(d => d.WorkerId, d => d.DaysWorked));

    public Task<IReadOnlyDictionary<Guid, decimal>> ShiftMinutesByUserAsync(DateTimeOffset fromInclusive, DateTimeOffset toExclusive, DateTimeOffset now, CancellationToken ct = default)
    {
        MinuteRanges.Add((fromInclusive, toExclusive));
        var before = SwitchAt is { } cut && toExclusive <= cut;
        return Task.FromResult<IReadOnlyDictionary<Guid, decimal>>(new Dictionary<Guid, decimal>(before ? MinutesBeforeSwitch : Minutes));
    }
}
