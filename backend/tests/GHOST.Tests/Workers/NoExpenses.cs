using GHOST.Application.Expenses;

namespace GHOST.Tests.Workers;

/// <summary>
/// The money the salaries page reads, for tests that only care about the workers page: nothing was paid, nothing was
/// taken. The workers page takes it as a required collaborator (AtomicUnitOfWorkWiringTests), never as an optional one.
/// </summary>
internal sealed class NoExpenses : IExpenseQueries
{
    public Task<ExpensePage> ListAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken = default)
        => Task.FromResult(new ExpensePage(Array.Empty<ExpenseRow>(), Array.Empty<ExpenseCategoryRow>(), 0m, 0m, 0m, 0m));

    public Task<IReadOnlyList<string>> GetCategoriesAsync(CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());

    public Task<SalaryPage> GetSalariesAsync(DateOnly month, CancellationToken cancellationToken = default)
        => Task.FromResult(new SalaryPage(month, month.AddMonths(1), Array.Empty<SalaryRow>(), 0m, 0m, 0m, 0m));

    public Task<IReadOnlyList<SalaryRecordRow>> GetSalaryRecordAsync(Guid staffUserId, DateOnly uptoMonth, int months, CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<SalaryRecordRow>>(Array.Empty<SalaryRecordRow>());

    public Task<IReadOnlyDictionary<Guid, decimal>> TakenByStaffUserAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyDictionary<Guid, decimal>>(new Dictionary<Guid, decimal>());

    public Task<ConsumptionPage> GetConsumptionsAsync(DateTimeOffset from, DateTimeOffset to, Guid? staffUserId, CancellationToken cancellationToken = default)
        => Task.FromResult(new ConsumptionPage(Array.Empty<ConsumptionRow>(), 0m, 0m));
}
