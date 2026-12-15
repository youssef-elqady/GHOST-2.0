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

/// <summary>
/// One period of expenses. Total, the per-category rows and the three source totals are money and cover the whole
/// period; Items is the screen's page and is capped. The three sources are the three places money can leave - the open
/// shift's drawer, the treasury, and outside the treasury (the owner's pocket or a bank) - and they add up to Total.
/// </summary>
public sealed record ExpensePage(
    IReadOnlyList<ExpenseRow> Items,
    IReadOnlyList<ExpenseCategoryRow> ByCategory,
    decimal Total,
    decimal DrawerTotal,
    decimal TreasuryTotal,
    decimal OutsideTotal);

/// <summary>What one staff member is owed this month and what has already been paid or advanced.</summary>
/// <summary>
/// One person's month, with the three figures kept apart (owner, 12 Dec 2026):
/// MonthlyAmount is the approved amount for the month - the month's own row first, then the standing salary term, then the
/// wage on the worker card. Due is what the work and attendance actually earned, and it is a control figure: it never
/// decides what is owed. Remaining is the approved amount minus what was paid minus the deductions, never the due minus
/// them (that was the 7 Dec rule and the owner replaced it on 12 Dec). OverPaid is how much the payments and deductions
/// went past the approved amount, and it is money paid on purpose, never a debt.
/// </summary>
public sealed record SalaryRow(
    Guid? StaffUserId,
    Guid? WorkerId,
    string Name,
    decimal MonthlyAmount,
    decimal Due,
    decimal Paid,
    decimal Advances,
    decimal Remaining,
    decimal OverPaid = 0m,
    decimal Days = 0m);

public sealed record SalaryPage(DateOnly From, DateOnly To, IReadOnlyList<SalaryRow> Items, decimal TotalMonthly, decimal TotalDue, decimal TotalPaid, decimal TotalRemaining);

/// <summary>One line of the salary record: a month, the days worked in it, and what was approved, paid and still owed.</summary>
public sealed record SalaryRecordRow(DateOnly Month, decimal Days, decimal Approved, decimal Paid, decimal Remaining);

public interface IExpenseQueries
{
    Task<ExpensePage> ListAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken = default);

    /// <summary>The fixed headings plus any heading the admin has used, so the picker never loses a name.</summary>
    Task<IReadOnlyList<string>> GetCategoriesAsync(CancellationToken cancellationToken = default);

    Task<SalaryPage> GetSalariesAsync(DateOnly month, CancellationToken cancellationToken = default);

    /// <summary>
    /// The salary record of one person, newest month first: one line per month with its own days, approved amount, what
    /// was paid and what is left. Nothing is carried from one month into another - each line is read from that month only.
    /// </summary>
    Task<IReadOnlyList<SalaryRecordRow>> GetSalaryRecordAsync(Guid staffUserId, DateOnly uptoMonth, int months, CancellationToken cancellationToken = default);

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
