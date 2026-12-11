namespace GHOST.Application.Expenses;

/// <summary>One expense row as the admin list shows it: both drawer and outside-drawer money, reversals marked.</summary>
public sealed record ExpenseRow(
    Guid Id,
    DateTimeOffset PaidAt,
    string Category,
    decimal Amount,
    string Source,
    Guid? StaffUserId,
    string? StaffName,
    string? Note,
    bool IsReversal);

public sealed record ExpenseCategoryRow(string Category, int Count, decimal Amount);

public sealed record ExpensePage(
    IReadOnlyList<ExpenseRow> Items,
    IReadOnlyList<ExpenseCategoryRow> ByCategory,
    decimal Total,
    decimal DrawerTotal,
    decimal OutsideTotal);

/// <summary>What one staff member is owed this month and what has already been paid or advanced.</summary>
/// <summary>
/// One person's month. MonthlyAmount is the salary they are on, shown as it is. Due is what they have actually earned in the
/// worked part of the month (owner, 7 Dec 2026: "المستحق هو المبلغ المستحق عن فترة العمل، مش المرتب الشهري كامل"), and
/// Remaining is Due minus what was paid minus the deductions - never the full month minus them.
/// </summary>
public sealed record SalaryRow(
    Guid? StaffUserId,
    Guid? WorkerId,
    string Name,
    decimal MonthlyAmount,
    decimal Due,
    decimal Paid,
    decimal Advances,
    decimal Remaining);

public sealed record SalaryPage(DateOnly From, DateOnly To, IReadOnlyList<SalaryRow> Items, decimal TotalMonthly, decimal TotalDue, decimal TotalPaid, decimal TotalRemaining);

public interface IExpenseQueries
{
    Task<ExpensePage> ListAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken = default);

    /// <summary>The fixed headings plus any heading the admin has used, so the picker never loses a name.</summary>
    Task<IReadOnlyList<string>> GetCategoriesAsync(CancellationToken cancellationToken = default);

    Task<SalaryPage> GetSalariesAsync(DateOnly month, CancellationToken cancellationToken = default);

    /// <summary>
    /// What each staff member took in the window: salary entries, advances, goods at the staff price and drawer
    /// advances. The workers page reads it so it reports the same month as the salaries page.
    /// </summary>
    Task<IReadOnlyDictionary<Guid, decimal>> TakenByStaffUserAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken = default);

    /// <summary>What staff took in a period, newest first, with the amount charged to each person.</summary>
    Task<ConsumptionPage> GetConsumptionsAsync(DateTimeOffset from, DateTimeOffset to, Guid? staffUserId, CancellationToken cancellationToken = default);
}

/// <summary>One staff consumption as the admin sees it.</summary>
public sealed record ConsumptionRow(
    Guid Id,
    DateTimeOffset TakenAt,
    Guid? StaffUserId,
    string StaffName,
    string ProductName,
    decimal Quantity,
    decimal UnitPrice,
    decimal Amount,
    bool IsReversal,
    decimal Cost = 0m);

/// <summary>Cost is what the drink cost the shop (drink level, whole line). It is for the Admin only; there is no per-ingredient detail here.</summary>
public sealed record ConsumptionPage(IReadOnlyList<ConsumptionRow> Items, decimal Total, decimal TotalCost = 0m);
