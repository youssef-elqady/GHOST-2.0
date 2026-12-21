namespace GHOST.Application.Reports;

/// <summary>One cancelled session, with who cancelled it and when (owner's ruling, 3 Dec 22:35: logged and reported).</summary>
public sealed record SessionCancellationRow(
    Guid SessionId,
    string? DeviceName,
    string? StaffName,
    DateTimeOffset StartedAt,
    DateTimeOffset CancelledAt,
    string? Reason,
    bool IsVoided,
    long PlayedSeconds,
    decimal Amount,
    string? CancelledByName);

public sealed record TopProductRow(Guid ProductId, string Name, decimal Quantity, decimal Revenue, decimal Profit);

public sealed record LowStockRow(Guid ProductId, string Name, decimal StockQuantity, decimal MinStock, string Level);

public sealed record DashboardSummary(
    DateTimeOffset From,
    DateTimeOffset To,
    int InvoiceCount,
    decimal GrossRevenue,
    decimal GamingRevenue,
    decimal ProductRevenue,
    decimal Discounts,
    decimal Refunds,
    decimal NetRevenue,
    decimal ProductCost,
    decimal ProductProfit,
    decimal Expenses,
    decimal Withdrawals,
    decimal StockPurchases,
    decimal GamingHours,
    int ActiveSessions,
    int PendingReceipts,
    int PendingPricingProducts,
    IReadOnlyList<TopProductRow> TopProducts,
    IReadOnlyList<LowStockRow> LowStock,
    /// <summary>Cost of goods a refund returned to stock in the period: not a cost of goods sold any more.</summary>
    decimal ReturnedToStockCost = 0m,
    /// <summary>What customers still owe on unpaid invoices: outside revenue, not in profit until collected.</summary>
    decimal OutstandingDebt = 0m);

/// <summary>
/// One day of the daily series. Revenue is what the venue recorded (the invoice totals, after any discount); the two
/// activity figures are the item lines, which carry the prices before the discount, so Discounts is the row that
/// explains the difference: gaming + products - discounts = revenue (15 Dec 2026).
/// </summary>
public sealed record DailyRow(
    DateOnly Date,
    int Invoices,
    decimal Revenue,
    decimal GamingRevenue,
    decimal ProductRevenue,
    decimal Discounts,
    /// <summary>
    /// What the refunds approved that day took back: the full value of every invoice they cancelled, dated on the refund.
    /// It is not the cash handed over - a partly paid invoice gives back only what was paid and cancels the rest as debt.
    /// </summary>
    decimal Refunds = 0m,
    /// <summary>Revenue minus refunds: what the day kept.</summary>
    decimal NetRevenue = 0m);

public sealed record ShiftReportRow(
    Guid ShiftId,
    Guid StaffUserId,
    string StaffName,
    DateTimeOffset OpenedAt,
    DateTimeOffset? ClosedAt,
    string Status,
    decimal OpeningCash,
    decimal SalesCash,
    decimal Expenses,
    decimal Withdrawals,
    decimal StockPurchases,
    decimal Refunds,
    decimal ExpectedCash,
    decimal? ActualCash,
    decimal? Difference,
    decimal SupplierPayments = 0m,
    decimal DebtPayments = 0m,
    decimal OwnerCollections = 0m,
    decimal Adjustments = 0m,
    decimal DrawnAfterClose = 0m);

public sealed record EmployeeReportRow(
    Guid StaffUserId,
    string StaffName,
    int Shifts,
    int Invoices,
    decimal Revenue,
    decimal Expenses,
    decimal Withdrawals,
    decimal CashDifferences,
    /// <summary>Value of the invoices this person sold that were refunded in the period (dated on the refund).</summary>
    decimal Refunds = 0m,
    /// <summary>Revenue minus refunds: what this person's sales actually kept.</summary>
    decimal NetRevenue = 0m);

public sealed record DeviceReportRow(
    Guid DeviceId,
    string Name,
    string Category,
    int Sessions,
    decimal Hours,
    decimal Revenue);

/// <summary>Operating expenses for the period, grouped by the category typed when they were recorded.</summary>
public sealed record ExpenseCategoryRow(string Category, int Count, decimal Amount);

/// <summary>Approximate monthly cost of multi-month bills and the net after spreading them. APPROXIMATE: for the owner's visibility only, never an invoice or a price.</summary>
public sealed record ProfitSpreadReport(
    IReadOnlyList<SpreadCategoryRow> Categories,
    decimal AllocatedForPeriod,
    decimal SpreadBillsCountedInPeriod,
    decimal AdjustedNetApprox);

/// <summary>Profit statement for a period, with the expenses behind the net figure broken out.</summary>
public sealed record ProfitReport(
    DateTimeOffset From,
    DateTimeOffset To,
    ProfitStatement Statement,
    IReadOnlyList<ExpenseCategoryRow> ExpensesByCategory,
    ProfitSpreadReport? Spread = null,
    /// <summary>Who took what, at what price and at what cost. Staff consumption is a sale, so it is named here.</summary>
    IReadOnlyList<StaffConsumptionRow>? StaffConsumptions = null,
    /// <summary>
    /// The activity lines the page prints (play time, films, drinks, products, staff consumption), each with its revenue
    /// and its cost, from the same sale scope as the statement. They settle into the statement's own gross and net profit
    /// to the piaster, so no screen has to rebuild them from a second report.
    /// </summary>
    IReadOnlyList<ProfitActivityLine>? ActivityLines = null);

/// <summary>One line of what an employee took: the person, the product, the units, the price and what it cost the shop.</summary>
public sealed record StaffConsumptionRow(
    Guid StaffUserId,
    string StaffName,
    Guid ProductId,
    string ProductName,
    decimal Quantity,
    decimal Amount,
    decimal Cost);

/// <summary>
/// Products sold in a period, grouped by the product's own category, on exactly the profit statement's arithmetic:
/// every product line of every paid or refunded invoice (a refunded line keeps its revenue here, and the statement's
/// refund line takes that money back once), plus what staff took at the staff price. The rows therefore add up to the
/// statement's product revenue and product cost, which is what lets the profit page show one line per activity and
/// still reconcile to the net profit printed below it.
/// </summary>
public sealed record ProductCategorySalesRow(string Category, decimal Units, decimal Revenue, decimal Cost);

/// <summary>What was taken out of the drawer under one label in a range: how many times, and how much.</summary>
public sealed record WithdrawalCategoryTotalRow(string Category, int Count, decimal Total);

/// <summary>How one product sold and what it earned: units, revenue, the frozen cost, and the profit.</summary>
public sealed record MarginRow(
    Guid ProductId,
    string Name,
    string Category,
    decimal Units,
    decimal Revenue,
    decimal Cost,
    decimal Profit,
    decimal MarginPercent,
    /// <summary>How many of these units were taken by staff at the staff price (still a sale, shown so it is visible).</summary>
    decimal StaffUnits = 0m);

public interface IReportQueries
{
    Task<IReadOnlyList<DailyRow>> GetDailySeriesAsync(
        DateTimeOffset from, DateTimeOffset to, TimeSpan utcOffset, CancellationToken cancellationToken = default, TimeZoneInfo? zone = null);

    Task<IReadOnlyList<ShiftReportRow>> GetShiftReportAsync(
        DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<EmployeeReportRow>> GetEmployeeReportAsync(
        DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken = default);

    /// <summary>Money taken out of the drawer in a range, totalled per admin-defined label, largest first.</summary>
    Task<IReadOnlyList<WithdrawalCategoryTotalRow>> GetWithdrawalsByCategoryAsync(
        DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken = default);

    /// <summary>Cancelled and voided sessions in a range, newest first, with who cancelled each one.</summary>
    Task<IReadOnlyList<SessionCancellationRow>> GetSessionCancellationsAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<DeviceReportRow>> GetDeviceReportAsync(
        DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken = default);

    Task<DashboardSummary> GetDashboardAsync(
        DateTimeOffset from,
        DateTimeOffset to,
        CancellationToken cancellationToken = default);

    /// <summary>Revenue, cost of the products sold, operating expenses and the resulting net profit.</summary>
    Task<ProfitReport> GetProfitAsync(
        DateTimeOffset from,
        DateTimeOffset to,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Products sold per category in the statement's arithmetic, so the activity lines on the profit page add up to the
    /// statement they sit above. Read-only.
    /// </summary>
    Task<IReadOnlyList<ProductCategorySalesRow>> GetProductSalesByCategoryAsync(
        DateTimeOffset from,
        DateTimeOffset to,
        CancellationToken cancellationToken = default);

    /// <summary>Products that sold in the period with their margin. Refunded invoices are left out.</summary>
    Task<IReadOnlyList<MarginRow>> GetMarginsAsync(
        DateTimeOffset from,
        DateTimeOffset to,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Revenue, direct cost and margin per activity (games split by play type, products) per Cairo month.
    /// Same paid/refunded basis as the dashboard, so the gaming rows sum to the gaming revenue figure.
    /// </summary>
    Task<IReadOnlyList<ActivityProfitRow>> GetProfitByActivityAsync(
        DateTimeOffset from,
        DateTimeOffset to,
        CancellationToken cancellationToken = default);
}
