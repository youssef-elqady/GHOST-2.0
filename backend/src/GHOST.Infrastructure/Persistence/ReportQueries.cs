using GHOST.Domain.Common;
using GHOST.Application.Reports;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Infrastructure.Identity;
using Microsoft.EntityFrameworkCore;

namespace GHOST.Infrastructure.Persistence;

/// <summary>Read-only reporting queries for the Admin dashboard (SRS FR-60).</summary>
public sealed class ReportQueries : IReportQueries
{
    private readonly GHOSTDbContext _db;

    public ReportQueries(GHOSTDbContext db) => _db = db;

    public async Task<DashboardSummary> GetDashboardAsync(
        DateTimeOffset from,
        DateTimeOffset to,
        CancellationToken cancellationToken = default)
    {
        // Refunded invoices stay in the totals and are shown as a refund, so net revenue is explicit.
        var paidStatuses = new[] { SaleStatus.Paid, SaleStatus.Refunded };

        var sales = _db.Sales.AsNoTracking()
            .Where(s => s.PaidAt != null && s.PaidAt >= from && s.PaidAt < to && paidStatuses.Contains(s.Status));

        var invoiceCount = await sales.CountAsync(cancellationToken);
        var gross = await sales.SumAsync(s => (decimal?)s.Total, cancellationToken) ?? 0m;
        var discounts = await sales.SumAsync(s => (decimal?)s.DiscountAmount, cancellationToken) ?? 0m;

        var items = _db.Set<SaleItem>().AsNoTracking()
            .Where(i => sales.Select(s => s.Id).Contains(i.SaleId));

        var gaming = await items.Where(i => i.ItemType == SaleItemType.Gaming)
            .SumAsync(i => (decimal?)i.LineTotal, cancellationToken) ?? 0m;
        var productRevenue = await items.Where(i => i.ItemType == SaleItemType.Product)
            .SumAsync(i => (decimal?)i.LineTotal, cancellationToken) ?? 0m;
        var productCost = await items.Where(i => i.ItemType == SaleItemType.Product)
            .SumAsync(i => (decimal?)(i.Quantity * i.UnitCostSnapshot), cancellationToken) ?? 0m;

        // What a refund takes back is the whole invoice it cancels, not the cash the customer happened to have paid:
        // a partly paid invoice (30 paid, 70 owed) hands 30 back and cancels the 70 debt, so a refund that took back only
        // the 30 left the 70 standing as a sale and a profit for good (DEF-2, register of 19 Dec 2026). The cash that
        // really left the drawer stays on the shift's ledger, which is what the shift report reads.
        var refunds = (await RefundsInPeriodAsync(from, to, cancellationToken)).Sum(r => r.InvoiceTotal);

        // A refund that put the goods back on the shelf gives the shop their cost back (owner, 6 Dec 2026). The figure is
        // read from the stock movements the refund itself wrote, so it is exactly what came back: a made drink, which no
        // purchase ever brought in, writes no movement and keeps its cost in ProductCost.
        var returnedToStockCost = await ReturnedToStockCostAsync(from, to, cancellationToken);
        var outstandingDebt = await OutstandingDebtAsync(cancellationToken);

        var cash = _db.CashTransactions.AsNoTracking().Where(c => c.CreatedAt >= from && c.CreatedAt < to);
        // P1: a reversed drawer expense comes back as an Adjustment-In row linked to the expense; it cancels the expense here.
        var expensesGross = await cash.Where(c => c.Type == CashTransactionType.Expense)
            .SumAsync(c => (decimal?)c.Amount, cancellationToken) ?? 0m;
        var expenseGivenBack = await cash.Where(c => c.Type == CashTransactionType.Adjustment && c.Direction == CashDirection.In && c.SourceType == "ExpenseEntry")
            .SumAsync(c => (decimal?)c.Amount, cancellationToken) ?? 0m;
        // An expense is a cost of the venue whoever paid it (owner, 5 Dec 2026). The drawer rows above only cover money that
        // left the treasury, so the entries paid from outside it - rent, repairs, anything from the owner's pocket - are
        // added here. This is the one place the period's expense figure is built: the reports cards, the profit statement
        // and the CSV exports all read it, so an outside-paid expense can never show as zero on one screen and be counted
        // on another. A treasury settlement with no open shift moves no cash either, so it joins the same list; one that
        // rode an open shift wrote its cash row (CashTransactionId set) and is already counted above.
        var outsideExpenses = await _db.ExpenseEntries.AsNoTracking()
            .Where(e => e.PaidAt >= from && e.PaidAt < to
                        && (e.Source == MoneySource.Outside
                            || (e.Source == MoneySource.Treasury && e.CashTransactionId == null)))
            .SumAsync(e => (decimal?)(e.ReversalOfId == null ? e.Amount : -e.Amount), cancellationToken) ?? 0m;
        var expenses = expensesGross - expenseGivenBack + outsideExpenses;
        var withdrawals = await cash.Where(c => c.Type == CashTransactionType.Withdrawal)
            .SumAsync(c => (decimal?)c.Amount, cancellationToken) ?? 0m;
        var purchases = await cash.Where(c => c.Type == CashTransactionType.StockPurchase)
            .SumAsync(c => (decimal?)c.Amount, cancellationToken) ?? 0m;
        var purchaseReversals = await cash.Where(c => c.Type == CashTransactionType.StockPurchaseReversal)
            .SumAsync(c => (decimal?)c.Amount, cancellationToken) ?? 0m;

        var gamingHours = await ComputeGamingHoursAsync(from, to, cancellationToken);

        var topProducts = await items.Where(i => i.ItemType == SaleItemType.Product && i.ProductId != null)
            .GroupBy(i => new { i.ProductId, i.DescriptionSnapshot })
            .Select(g => new
            {
                g.Key.ProductId,
                g.Key.DescriptionSnapshot,
                Quantity = g.Sum(i => i.Quantity),
                Revenue = g.Sum(i => i.LineTotal),
                Cost = g.Sum(i => i.Quantity * i.UnitCostSnapshot)
            })
            .OrderByDescending(x => x.Revenue)
            .Take(5)
            .ToListAsync(cancellationToken);

        var lowStock = await _db.Products.AsNoTracking()
            // Owner, 6 Dec 2026: "قليل في المخزون" is fewer than the product's threshold (10 by default), not the wider
            // early-warning band, so the dashboard card fires at the number he set.
            .Where(p => p.TrackStock && p.Status != ProductStatus.Disabled && p.StockQuantity < p.MinStock)
            .OrderBy(p => p.StockQuantity)
            .Take(20)
            .ToListAsync(cancellationToken);

        return new DashboardSummary(
            from,
            to,
            invoiceCount,
            gross,
            gaming,
            productRevenue,
            discounts,
            refunds,
            gross - refunds,
            productCost,
            productRevenue - productCost,
            expenses,
            withdrawals,
            purchases - purchaseReversals,
            gamingHours,
            await _db.Sessions.CountAsync(s => s.Status == SessionStatus.Active, cancellationToken),
            await _db.StockReceipts.CountAsync(r => r.Status == StockReceiptStatus.Pending, cancellationToken),
            await _db.Products.CountAsync(p => p.Status == ProductStatus.PendingPricing, cancellationToken),
            topProducts.Select(x => new TopProductRow(
                x.ProductId!.Value, x.DescriptionSnapshot, x.Quantity, x.Revenue, x.Revenue - x.Cost)).ToList(),
            lowStock.Select(p => new LowStockRow(
                p.Id, p.Name, p.StockQuantity, p.MinStock, p.StockLevel.ToString())).ToList(),
            returnedToStockCost,
            outstandingDebt);
    }

    /// <summary>
    /// What customers still owe the venue: the unpaid remainder of every invoice that was not refunded, whatever period
    /// it was sold in. A balance, not a figure of the period. Revenue is recognised at the sale (owner, 6 Dec 2026), so
    /// this money is reported beside the statement and never added to revenue or profit until it is collected.
    /// </summary>
    private async Task<decimal> OutstandingDebtAsync(CancellationToken cancellationToken)
        => await _db.Sales.AsNoTracking()
            .Where(s => s.Status != SaleStatus.Refunded && s.DebtAmount > s.DebtPaid)
            .SumAsync(s => (decimal?)(s.DebtAmount - s.DebtPaid), cancellationToken) ?? 0m;

    /// <summary>
    /// What the refunds of the period put back on the shelf, at the cost the sale carried. Only a refund with "return to
    /// stock" writes a SaleReturn movement, and only for goods that were really in stock, so this is the cost the shop got
    /// back and nothing else.
    /// </summary>
    private async Task<decimal> ReturnedToStockCostAsync(
        DateTimeOffset from,
        DateTimeOffset to,
        CancellationToken cancellationToken)
        => await _db.StockMovements.AsNoTracking()
            .Where(m => m.Type == StockMovementType.SaleReturn && m.CreatedAt >= from && m.CreatedAt < to)
            .SumAsync(m => (decimal?)(m.QtyDelta * m.UnitCost), cancellationToken) ?? 0m;

    /// <summary>
    /// The refunds approved in the period, each carrying the full value of the invoice it cancels: the figure the money
    /// reports take back from revenue. <see cref="Refund.Amount"/> keeps its own meaning - the cash the customer was
    /// handed - which is the shift ledger's figure, not the revenue reversal (DEF-2, register of 19 Dec 2026).
    /// </summary>
    private async Task<List<RefundReversal>> RefundsInPeriodAsync(
        DateTimeOffset from,
        DateTimeOffset to,
        CancellationToken cancellationToken)
    {
        var rows = await _db.Set<Refund>().AsNoTracking()
            .Where(r => r.CreatedAt >= from && r.CreatedAt < to)
            .Join(_db.Sales.AsNoTracking(), r => r.SaleId, s => s.Id,
                (r, s) => new { SaleId = s.Id, s.CreatedById, r.CreatedAt, s.Total })
            .ToListAsync(cancellationToken);
        return rows.Select(x => new RefundReversal(x.SaleId, x.CreatedById, x.CreatedAt, x.Total)).ToList();
    }

    private sealed record RefundReversal(Guid SaleId, Guid SoldById, DateTimeOffset RefundedAt, decimal InvoiceTotal);

    public async Task<ProfitReport> GetProfitAsync(
        DateTimeOffset from,
        DateTimeOffset to,
        CancellationToken cancellationToken = default)
    {
        // The dashboard already produces every figure the statement needs; this adds the expense breakdown.
        var dashboard = await GetDashboardAsync(from, to, cancellationToken);

        var expenses = await _db.CashTransactions.AsNoTracking()
            .Where(c => c.CreatedAt >= from && c.CreatedAt < to
                        && (c.Type == CashTransactionType.Expense
                            || (c.Type == CashTransactionType.Adjustment && c.Direction == CashDirection.In && c.SourceType == "ExpenseEntry")))
            .GroupBy(c => c.Category == null || c.Category == "" ? "غير مصنف" : c.Category)
            .Select(g => new
            {
                Category = g.Key,
                Count = g.Count(c => c.Type == CashTransactionType.Expense),
                Amount = g.Sum(c => c.Type == CashTransactionType.Expense ? c.Amount : -c.Amount)
            })
            .ToListAsync(cancellationToken);

        // Money paid from outside the drawer (rent, salaries, repairs) is an expense of the month even though no shift saw
        // it. Expenses paid from the drawer are already in the cash ledger, so only the outside ones are added here.
        // A treasury settlement with no open shift moves no cash either, so it joins this list; one that rode an open
        // shift wrote its cash entry (CashTransactionId set) and is already counted above.
        var outside = await _db.ExpenseEntries.AsNoTracking()
            .Where(e => e.PaidAt >= from && e.PaidAt < to
                        && (e.Source == MoneySource.Outside
                            || (e.Source == MoneySource.Treasury && e.CashTransactionId == null)))
            .GroupBy(e => e.Category)
            .Select(g => new
            {
                Category = g.Key,
                Count = g.Count(e => e.ReversalOfId == null),
                Amount = g.Sum(e => e.ReversalOfId == null ? e.Amount : -e.Amount)
            })
            .ToListAsync(cancellationToken);

        // Staff consumption is a sale at the staff price: it adds revenue and its cost, never hiding the goods the shop gave away.
        // Goods a named person who is not staff took are a debt on that person, not a staff charge, so they stay out of
        // this list (owner, 11 Dec 2026); their cost still counts where it always did, in the product lines.
        var staff = await _db.StaffConsumptions.AsNoTracking()
            .Where(c => c.TakenAt >= from && c.TakenAt < to && c.StaffUserId != null)
            .Select(c => new
            {
                Amount = c.ReversalOfId == null ? c.Amount : -c.Amount,
                Cost = c.ReversalOfId == null ? c.Cost : -c.Cost,
                StaffUserId = c.StaffUserId!.Value,
                c.ProductId,
                Quantity = c.ReversalOfId == null ? c.Quantity : -c.Quantity
            })
            .ToListAsync(cancellationToken);

        // Named, not just totalled: the owner asked to see who took what, so a second cup shows next to the first.
        var staffNames = await StaffNamesAsync(staff.Select(x => x.StaffUserId).Distinct(), cancellationToken);
        var staffProducts = await _db.Products.AsNoTracking()
            .Where(p => staff.Select(x => x.ProductId).Contains(p.Id))
            .Select(p => new { p.Id, p.Name })
            .ToListAsync(cancellationToken);
        var staffRows = staff
            .GroupBy(x => new { x.StaffUserId, x.ProductId })
            .Select(g => new StaffConsumptionRow(
                g.Key.StaffUserId,
                staffNames.GetValueOrDefault(g.Key.StaffUserId, string.Empty),
                g.Key.ProductId,
                staffProducts.FirstOrDefault(p => p.Id == g.Key.ProductId)?.Name ?? string.Empty,
                g.Sum(x => x.Quantity),
                g.Sum(x => x.Amount),
                g.Sum(x => x.Cost)))
            .Where(r => r.Quantity != 0)
            .OrderBy(r => r.StaffName)
            .ToList();

        var staffRevenue = staff.Sum(x => x.Amount);
        var staffCost = staff.Sum(x => x.Cost);

        var statement = ProfitMath.Compute(new ProfitInputs(
            dashboard.GrossRevenue,
            dashboard.Refunds,
            dashboard.GamingRevenue,
            dashboard.ProductRevenue,
            dashboard.Discounts,
            dashboard.ProductCost,
            dashboard.Expenses,
            dashboard.Withdrawals,
            dashboard.StockPurchases,
            staffRevenue,
            staffCost,
            dashboard.ReturnedToStockCost,
            dashboard.OutstandingDebt));

        // The lines the page prints, from the same sale scope as the statement above: one definition of what each
        // activity earned and what it cost, so the page adds nothing together itself and prints no unreachable total.
        var activityLines = await ActivityLinesAsync(from, to, staffRevenue, staffCost, cancellationToken);

        // Approximate spread of multi-month bills (electricity, internet) over their months. Visibility only.
        var spreadRows = await _db.ExpenseEntries.AsNoTracking()
            .Where(e => e.CoveredMonths > 1 && e.PaidAt < to && e.PaidAt >= from.AddMonths(-36))
            .Select(e => new { e.Category, Amount = e.ReversalOfId == null ? e.Amount : -e.Amount, e.PaidAt, e.CoveredMonths, e.Source, e.CashTransactionId })
            .ToListAsync(cancellationToken);
        var spreadInputs = spreadRows
            .Select(e => new GHOST.Application.Reports.SpreadExpenseInput(
                e.Category,
                e.Amount,
                DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(e.PaidAt, GHOST.Application.Common.VenueClock.Zone).DateTime),
                e.CoveredMonths))
            .ToList();
        var fromDate = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(from, GHOST.Application.Common.VenueClock.Zone).DateTime);
        // The report ends exclusively and the whole-month helper ends inclusively, so read the last instant the report owns.
        var toDate = DateOnly.FromDateTime(
            TimeZoneInfo.ConvertTime(to.AddTicks(-1), GHOST.Application.Common.VenueClock.Zone).DateTime);
        var allocated = GHOST.Application.Reports.ExpenseSpread.AllocatedForPeriod(spreadInputs, fromDate, toDate);
        // Add back only bills that contributed to this statement's expense figure. Drawer expenses use
        // their ledger instant, while outside/unlinked treasury entries use the exact payment instant.
        var periodExpenseCashIds = await _db.CashTransactions.AsNoTracking()
            .Where(c => c.CreatedAt >= from && c.CreatedAt < to
                        && (c.Type == CashTransactionType.Expense
                            || (c.Type == CashTransactionType.Adjustment && c.Direction == CashDirection.In && c.SourceType == "ExpenseEntry")))
            .Select(c => c.Id)
            .ToListAsync(cancellationToken);
        var countedInPeriod = decimal.Round(spreadRows
            .Where(e => e.CashTransactionId is { } cashId
                ? periodExpenseCashIds.Contains(cashId)
                : (e.Source == MoneySource.Outside || e.Source == MoneySource.Treasury) && e.PaidAt >= from && e.PaidAt < to)
            .Sum(e => e.Amount), 2);
        var spread = new ProfitSpreadReport(
            GHOST.Application.Reports.ExpenseSpread.PerCategory(spreadInputs),
            allocated,
            countedInPeriod,
            // Undo the bill already expensed, then charge only this period's share.
            decimal.Round(statement.NetProfit + countedInPeriod - allocated, 2));

        return new ProfitReport(
            from,
            to,
            statement,
            expenses
                .Select(e => new ExpenseCategoryRow(e.Category, e.Count, e.Amount))
                .Concat(outside.Select(e => new ExpenseCategoryRow(e.Category, e.Count, e.Amount)))
                .GroupBy(e => e.Category)
                .Select(g => new ExpenseCategoryRow(g.Key, g.Sum(x => x.Count), g.Sum(x => x.Amount)))
                .OrderByDescending(e => e.Amount)
                .ToList(),
            spread,
            staffRows,
            activityLines);
    }

    /// <summary>
    /// The activity lines of the statement (see <see cref="ProfitActivityLines"/>), read from the statement's own sale
    /// scope: the same paid/refunded invoices the dashboard counts, the gaming lines split by the play type of the session
    /// that earned them, the product lines split by the section of the product's category, and staff consumption as its
    /// own line at the staff price.
    /// </summary>
    private async Task<IReadOnlyList<ProfitActivityLine>> ActivityLinesAsync(
        DateTimeOffset from,
        DateTimeOffset to,
        decimal staffRevenue,
        decimal staffCost,
        CancellationToken cancellationToken)
    {
        var paidStatuses = new[] { SaleStatus.Paid, SaleStatus.Refunded };
        var saleIds = await _db.Sales.AsNoTracking()
            .Where(s => s.PaidAt != null && s.PaidAt >= from && s.PaidAt < to && paidStatuses.Contains(s.Status))
            .Select(s => s.Id)
            .ToListAsync(cancellationToken);

        var items = await _db.Set<SaleItem>().AsNoTracking()
            .Where(i => saleIds.Contains(i.SaleId))
            .Select(i => new { i.SaleId, i.ItemType, i.ProductId, i.SessionId, i.Quantity, i.LineTotal, i.UnitCostSnapshot })
            .ToListAsync(cancellationToken);

        var productIds = items.Where(i => i.ProductId != null).Select(i => i.ProductId!.Value).Distinct().ToList();
        var products = await _db.Products.AsNoTracking()
            .Where(p => productIds.Contains(p.Id))
            .Select(p => new { p.Id, p.Category, p.Name })
            .ToListAsync(cancellationToken);
        var productById = products.ToDictionary(p => p.Id);

        // A product line whose product row is gone (a deleted catalogue item) keeps its money on the products line: the
        // statement counts it, so the split has to count it too, or the lines would not reach the statement.
        var productLines = items
            .Where(i => i.ItemType == SaleItemType.Product)
            .Select(i =>
            {
                var product = i.ProductId is { } id ? productById.GetValueOrDefault(id) : null;
                return (
                    IsDrink: ProductSections.IsDrink(product?.Category, product?.Name),
                    Revenue: i.LineTotal,
                    Cost: i.Quantity * i.UnitCostSnapshot);
            })
            .ToList();

        var gamingLines = items
            .Where(i => i.ItemType == SaleItemType.Gaming)
            .Select(i => (i.SessionId, i.LineTotal))
            .ToList();
        var gaming = await AllocateGamingLinesAsync(gamingLines, cancellationToken);

        return ProfitActivityLines.Build(gaming, productLines, staffRevenue, staffCost);
    }

    /// <summary>
    /// Every billed gaming line split across the play types of the session's own segments, on whole piasters and always
    /// summing to the line exactly (see <see cref="ActivityProfitMath.AllocateGamingLine"/>). A line whose session is
    /// gone is billed as single play, which is what the monthly activity report does with it too.
    /// </summary>
    private async Task<IReadOnlyList<(string PlayType, decimal Amount)>> AllocateGamingLinesAsync(
        IReadOnlyList<(Guid? SessionId, decimal LineTotal)> lines,
        CancellationToken cancellationToken)
    {
        var sessionIds = lines.Where(l => l.SessionId != null).Select(l => l.SessionId!.Value).Distinct().ToList();
        var segmentRows = await _db.SessionSegments.AsNoTracking()
            .Where(g => sessionIds.Contains(g.SessionId))
            .Select(g => new
            {
                g.Id,
                g.SessionId,
                PlayType = g.PlayType.ToString(),
                g.AppliedHourlyRate,
                g.StartedAt,
                g.EndedAt
            })
            .ToListAsync(cancellationToken);
        var segmentIds = segmentRows.Select(g => g.Id).ToList();
        var pauseRows = await _db.SessionPauses.AsNoTracking()
            .Where(p => segmentIds.Contains(p.SessionSegmentId))
            .Select(p => new { p.SessionSegmentId, p.StartedAt, p.EndedAt })
            .ToListAsync(cancellationToken);
        var bySession = segmentRows
            .Select(g => new
            {
                g.SessionId,
                Slice = new ActivityProfitMath.GamingSlice(
                    g.PlayType,
                    BillableTicks(g.StartedAt, g.EndedAt, pauseRows.Where(p => p.SessionSegmentId == g.Id).Select(p => (p.StartedAt, p.EndedAt))),
                    g.AppliedHourlyRate)
            })
            .GroupBy(x => x.SessionId)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<ActivityProfitMath.GamingSlice>)g.Select(x => x.Slice).ToList());

        var splits = new List<(string PlayType, decimal Amount)>();
        foreach (var line in lines)
        {
            var slices = line.SessionId is { } sessionId && bySession.TryGetValue(sessionId, out var found)
                ? found
                : Array.Empty<ActivityProfitMath.GamingSlice>();
            splits.AddRange(ActivityProfitMath.AllocateGamingLine(line.LineTotal, slices));
        }
        return splits;
    }

    /// <summary>
    /// Products sold per category, in the profit statement's own arithmetic (see <see cref="ProductCategorySalesRow"/>).
    /// The basis is GetDashboardAsync's: a refunded invoice stays in the totals and the statement's refund line takes its
    /// money back once, so summing these rows gives exactly statement.ProductRevenue and statement.ProductCost. Staff
    /// consumption joins at the staff price, and only for a staff member: goods a named person who is not staff took are a
    /// debt on that person, not revenue, so they stay out of both the statement and this split.
    /// </summary>
    public async Task<IReadOnlyList<ProductCategorySalesRow>> GetProductSalesByCategoryAsync(
        DateTimeOffset from,
        DateTimeOffset to,
        CancellationToken cancellationToken = default)
    {
        var paidStatuses = new[] { SaleStatus.Paid, SaleStatus.Refunded };
        var lines = await _db.Sales.AsNoTracking()
            .Where(s => s.PaidAt != null && s.PaidAt >= from && s.PaidAt < to && paidStatuses.Contains(s.Status))
            .SelectMany(s => s.Items.Where(i => i.ItemType == SaleItemType.Product && i.ProductId != null), (s, i) => i)
            .Join(
                _db.Products.AsNoTracking(),
                i => i.ProductId,
                p => (Guid?)p.Id,
                (i, p) => new { p.Category, i.Quantity, i.LineTotal, i.UnitCostSnapshot })
            .GroupBy(x => x.Category)
            .Select(g => new
            {
                Category = g.Key,
                Units = g.Sum(x => x.Quantity),
                Revenue = g.Sum(x => x.LineTotal),
                Cost = g.Sum(x => x.Quantity * x.UnitCostSnapshot)
            })
            .ToListAsync(cancellationToken);

        var staff = await _db.StaffConsumptions.AsNoTracking()
            .Where(c => c.TakenAt >= from && c.TakenAt < to && c.StaffUserId != null)
            .Select(c => new
            {
                c.ProductId,
                Quantity = c.ReversalOfId == null ? c.Quantity : -c.Quantity,
                Amount = c.ReversalOfId == null ? c.Amount : -c.Amount,
                Cost = c.ReversalOfId == null ? c.Cost : -c.Cost
            })
            .ToListAsync(cancellationToken);
        var staffCategories = await _db.Products.AsNoTracking()
            .Where(p => staff.Select(x => x.ProductId).Contains(p.Id))
            .Select(p => new { p.Id, p.Category })
            .ToListAsync(cancellationToken);

        var totals = new Dictionary<string, (decimal Units, decimal Revenue, decimal Cost)>(StringComparer.Ordinal);
        foreach (var row in lines)
        {
            var key = row.Category ?? string.Empty;
            var current = totals.GetValueOrDefault(key);
            totals[key] = (current.Units + row.Units, current.Revenue + row.Revenue, current.Cost + row.Cost);
        }

        foreach (var take in staff.GroupBy(x => x.ProductId))
        {
            var key = staffCategories.FirstOrDefault(p => p.Id == take.Key)?.Category ?? string.Empty;
            var current = totals.GetValueOrDefault(key);
            totals[key] = (current.Units + take.Sum(x => x.Quantity), current.Revenue + take.Sum(x => x.Amount), current.Cost + take.Sum(x => x.Cost));
        }

        return totals
            .Where(x => x.Value.Units != 0m || x.Value.Revenue != 0m || x.Value.Cost != 0m)
            .Select(x => new ProductCategorySalesRow(x.Key, x.Value.Units, x.Value.Revenue, x.Value.Cost))
            .OrderByDescending(x => x.Revenue)
            .ThenBy(x => x.Category, StringComparer.Ordinal)
            .ToList();
    }

    public async Task<IReadOnlyList<ActivityProfitRow>> GetProfitByActivityAsync(
        DateTimeOffset from,
        DateTimeOffset to,
        CancellationToken cancellationToken = default)
    {
        // Same paid/refunded basis as the dashboard, so the activity rows reconcile with the figures beside them.
        var paidStatuses = new[] { SaleStatus.Paid, SaleStatus.Refunded };
        var sales = _db.Sales.AsNoTracking()
            .Where(s => s.PaidAt != null && s.PaidAt >= from && s.PaidAt < to && paidStatuses.Contains(s.Status));

        var paidAtBySale = (await sales
                .Select(s => new { s.Id, PaidAt = s.PaidAt!.Value })
                .ToListAsync(cancellationToken))
            .ToDictionary(x => x.Id, x => x.PaidAt);

        var productLines = (await _db.Set<SaleItem>().AsNoTracking()
                .Where(i => paidAtBySale.Keys.Contains(i.SaleId) && i.ItemType == SaleItemType.Product)
                .Select(i => new { i.SaleId, i.LineTotal, Cost = i.Quantity * i.UnitCostSnapshot })
                .ToListAsync(cancellationToken))
            .Select(i => new { PaidAt = paidAtBySale[i.SaleId], i.LineTotal, i.Cost })
            .ToList();

        var gamingSales = await _db.Sales.AsNoTracking()
            .Where(s => paidAtBySale.Keys.Contains(s.Id) && s.SessionId != null)
            .Select(s => new
            {
                SessionId = s.SessionId!.Value,
                PaidAt = s.PaidAt!.Value,
                LineTotal = s.Items.Where(i => i.ItemType == SaleItemType.Gaming).Sum(i => (decimal?)i.LineTotal) ?? 0m
            })
            .ToListAsync(cancellationToken);

        var sessionIds = gamingSales.Select(g => g.SessionId).Distinct().ToList();
        var segmentRows = await _db.SessionSegments.AsNoTracking()
            .Where(g => sessionIds.Contains(g.SessionId))
            .Select(g => new
            {
                g.Id,
                g.SessionId,
                PlayType = g.PlayType.ToString(),
                g.AppliedHourlyRate,
                g.StartedAt,
                g.EndedAt
            })
            .ToListAsync(cancellationToken);
        var segmentIds = segmentRows.Select(g => g.Id).ToList();
        var pauseRows = await _db.SessionPauses.AsNoTracking()
            .Where(p => segmentIds.Contains(p.SessionSegmentId))
            .Select(p => new { p.SessionSegmentId, p.StartedAt, p.EndedAt })
            .ToListAsync(cancellationToken);
        var segments = segmentRows
            .Select(g => new
            {
                g.SessionId,
                g.PlayType,
                g.AppliedHourlyRate,
                g.StartedAt,
                g.EndedAt,
                Pauses = pauseRows.Where(p => p.SessionSegmentId == g.Id).Select(p => new { p.StartedAt, p.EndedAt }).ToList()
            })
            .ToList();

        var totals = new Dictionary<(string Month, string Activity), (decimal Revenue, decimal Cost)>();
        void Add(DateTimeOffset paidAt, string activity, decimal revenue, decimal cost)
        {
            var month = TimeZoneInfo.ConvertTime(paidAt, GHOST.Application.Common.VenueClock.Zone).ToString("yyyy-MM");
            totals.TryGetValue((month, activity), out var current);
            totals[(month, activity)] = (current.Revenue + revenue, current.Cost + cost);
        }

        foreach (var line in productLines)
            Add(line.PaidAt, "Products", line.LineTotal, line.Cost);

        var segmentsBySession = segments.GroupBy(x => x.SessionId).ToDictionary(g => g.Key, g => g.ToList());
        foreach (var sale in gamingSales)
        {
            var slices = segmentsBySession.TryGetValue(sale.SessionId, out var segs)
                ? segs.Select(g => new ActivityProfitMath.GamingSlice(
                    g.PlayType,
                    BillableTicks(g.StartedAt, g.EndedAt, g.Pauses.Select(p => (p.StartedAt, p.EndedAt))),
                    g.AppliedHourlyRate)).ToList()
                : new List<ActivityProfitMath.GamingSlice>();
            foreach (var part in ActivityProfitMath.AllocateGamingLine(sale.LineTotal, slices))
                Add(sale.PaidAt, part.PlayType, part.Amount, 0m);
        }

        return totals
            .Select(kvp => new ActivityProfitRow(
                kvp.Key.Month,
                kvp.Key.Activity,
                kvp.Value.Revenue,
                kvp.Value.Cost,
                kvp.Value.Revenue - kvp.Value.Cost,
                ActivityProfitMath.MarginPercent(kvp.Value.Revenue, kvp.Value.Revenue - kvp.Value.Cost)))
            .OrderBy(r => r.Month)
            .ThenBy(r => r.Activity)
            .ToList();
    }

    private static long BillableTicks(
        DateTimeOffset start,
        DateTimeOffset? end,
        IEnumerable<(DateTimeOffset Start, DateTimeOffset? End)> pauses)
    {
        var segmentEnd = end ?? GhostClock.UtcNow;
        var ticks = (segmentEnd - start).Ticks;
        foreach (var pause in pauses)
            ticks -= ((pause.End ?? segmentEnd) - pause.Start).Ticks;
        return Math.Max(0, ticks);
    }

    public async Task<IReadOnlyList<MarginRow>> GetMarginsAsync(
        DateTimeOffset from,
        DateTimeOffset to,
        CancellationToken cancellationToken = default)
    {
        // One grouped query. A refunded invoice stays in it: its cost was spent and cannot be given back, so leaving the
        // line out hid that cost from every product line while the dashboard still carried it. The revenue it gave back
        // is netted off here, exactly as the profit statement nets the refund, so the product reads what the shop kept.
        var rows = await _db.Sales.AsNoTracking()
            .Where(s => s.PaidAt != null && s.PaidAt >= from && s.PaidAt < to
                        && (s.Status == SaleStatus.Paid || s.Status == SaleStatus.Refunded))
            .SelectMany(s => s.Items.Select(i => new { s.Status, i.ItemType, i.ProductId, i.Quantity, i.LineTotal, i.UnitCostSnapshot }),
                (s, i) => i)
            .Where(i => i.ItemType == SaleItemType.Product && i.ProductId != null)
            .Join(
                _db.Products.AsNoTracking(),
                i => i.ProductId,
                p => (Guid?)p.Id,
                (i, p) => new
                {
                    ProductId = p.Id,
                    p.Name,
                    p.Category,
                    i.Quantity,
                    Revenue = i.Status == SaleStatus.Refunded ? 0m : i.LineTotal,
                    Cost = i.Quantity * i.UnitCostSnapshot
                })
            .GroupBy(x => new { x.ProductId, x.Name, x.Category })
            .Select(g => new
            {
                g.Key.ProductId,
                g.Key.Name,
                g.Key.Category,
                Units = g.Sum(x => x.Quantity),
                Revenue = g.Sum(x => x.Revenue),
                Cost = g.Sum(x => x.Cost)
            })
            .ToListAsync(cancellationToken);

        // Staff consumption is a sale at the staff price (his decision), so its units belong in the same table, marked as
        // staff: an iced coffee sold once and taken once shows two units, not one.
        var staff = await _db.StaffConsumptions.AsNoTracking()
            .Where(c => c.TakenAt >= from && c.TakenAt < to)
            .Select(c => new
            {
                c.ProductId,
                Quantity = c.ReversalOfId == null ? c.Quantity : -c.Quantity,
                Amount = c.ReversalOfId == null ? c.Amount : -c.Amount,
                Cost = c.ReversalOfId == null ? c.Cost : -c.Cost
            })
            .GroupBy(c => c.ProductId)
            .Select(g => new { ProductId = g.Key, Units = g.Sum(x => x.Quantity), Revenue = g.Sum(x => x.Amount), Cost = g.Sum(x => x.Cost) })
            .ToListAsync(cancellationToken);
        // A refund that put the goods back on the shelf takes their cost off the product line too, otherwise the page
        // shows a loss on a sale the shop undid while the profit statement shows none. Only sales of this period are
        // adjusted: a refund of an older sale never put its cost in these lines, so it cannot take it off here.
        var returned = await _db.StockMovements.AsNoTracking()
            .Where(m => m.Type == StockMovementType.SaleReturn && m.CreatedAt >= from && m.CreatedAt < to
                        && m.SourceId != null)
            .Join(_db.Sales.AsNoTracking().Where(s => s.PaidAt != null && s.PaidAt >= from && s.PaidAt < to),
                m => m.SourceId,
                s => (Guid?)s.Id,
                (m, s) => new { m.ProductId, Cost = m.QtyDelta * m.UnitCost })
            .GroupBy(x => x.ProductId)
            .Select(g => new { ProductId = g.Key, Cost = g.Sum(x => x.Cost) })
            .ToListAsync(cancellationToken);

        var staffIds = staff.Select(x => x.ProductId).ToList();
        var staffProducts = await _db.Products.AsNoTracking()
            .Where(p => staffIds.Contains(p.Id))
            .Select(p => new { p.Id, p.Name, p.Category })
            .ToListAsync(cancellationToken);

        var merged = rows
            .Select(r => (r.ProductId, r.Name, r.Category, r.Units, r.Revenue, r.Cost, StaffUnits: 0m))
            .Concat(staff.Select(x =>
            {
                var known = rows.FirstOrDefault(r => r.ProductId == x.ProductId);
                var product = staffProducts.FirstOrDefault(p => p.Id == x.ProductId);
                return (x.ProductId,
                        Name: known?.Name ?? product?.Name ?? string.Empty,
                        Category: known?.Category ?? product?.Category ?? string.Empty,
                        Units: 0m,
                        Revenue: 0m,
                        Cost: 0m,
                        StaffUnits: x.Units);
            }))
            .GroupBy(r => new { r.ProductId, r.Name, r.Category })
            .Select(g =>
            {
                var units = g.Sum(x => x.Units) + g.Sum(x => x.StaffUnits);
                var revenue = g.Sum(x => x.Revenue) + staff.Where(x => x.ProductId == g.Key.ProductId).Sum(x => x.Revenue);
                var cost = g.Sum(x => x.Cost) + staff.Where(x => x.ProductId == g.Key.ProductId).Sum(x => x.Cost)
                           - returned.Where(x => x.ProductId == g.Key.ProductId).Sum(x => x.Cost);
                return new MarginRow(g.Key.ProductId, g.Key.Name, g.Key.Category, units, revenue, cost, revenue - cost,
                    ProfitMath.MarginPercent(revenue, revenue - cost), g.Sum(x => x.StaffUnits));
            });

        return merged
            .OrderByDescending(r => r.Profit)
            .ToList();
    }

    public async Task<IReadOnlyList<DailyRow>> GetDailySeriesAsync(
        DateTimeOffset from,
        DateTimeOffset to,
        TimeSpan utcOffset,
        CancellationToken cancellationToken = default,
        TimeZoneInfo? zone = null)
    {
        var rows = await _db.Sales.AsNoTracking()
            .Where(s => s.PaidAt != null && s.PaidAt >= from && s.PaidAt < to
                        && (s.Status == SaleStatus.Paid || s.Status == SaleStatus.Refunded))
            .Select(s => new
            {
                PaidAt = s.PaidAt!.Value,
                s.Total,
                s.DiscountAmount,
                Gaming = s.Items.Where(i => i.ItemType == SaleItemType.Gaming).Sum(i => (decimal?)i.LineTotal) ?? 0m,
                Products = s.Items.Where(i => i.ItemType == SaleItemType.Product).Sum(i => (decimal?)i.LineTotal) ?? 0m
            })
            .ToListAsync(cancellationToken);

        var refunds = await RefundsInPeriodAsync(from, to, cancellationToken);

        DateOnly LocalDay(DateTimeOffset at) => zone is not null
            ? GHOST.Application.Reports.ReportDays.LocalDay(at, zone)
            : DateOnly.FromDateTime(at.ToOffset(utcOffset).DateTime);

        // Group in memory by the local calendar day so the series matches the shop's clock.
        var salesByDay = rows.GroupBy(r => LocalDay(r.PaidAt)).ToDictionary(g => g.Key, g => g.ToList());
        var refundsByDay = refunds.GroupBy(r => LocalDay(r.RefundedAt)).ToDictionary(g => g.Key, g => g.Sum(x => x.InvoiceTotal));

        // A day whose only movement is a refund still gets a row: the money left the drawer that day, and a series that
        // skipped the day would hide it (DEF-2, register of 19 Dec 2026).
        return salesByDay.Keys.Union(refundsByDay.Keys)
            .OrderBy(day => day)
            .Select(day =>
            {
                var sales = salesByDay.TryGetValue(day, out var found) ? found : null;
                var revenue = sales?.Sum(r => r.Total) ?? 0m;
                var refunded = refundsByDay.GetValueOrDefault(day);
                return new DailyRow(
                    day,
                    sales?.Count ?? 0,
                    revenue,
                    sales?.Sum(r => r.Gaming) ?? 0m,
                    sales?.Sum(r => r.Products) ?? 0m,
                    sales?.Sum(r => r.DiscountAmount) ?? 0m,
                    refunded,
                    revenue - refunded);
            })
            .ToList();
    }

    public async Task<IReadOnlyList<ShiftReportRow>> GetShiftReportAsync(
        DateTimeOffset from,
        DateTimeOffset to,
        CancellationToken cancellationToken = default)
    {
        var shifts = await _db.Shifts.AsNoTracking()
            .Include(s => s.CashTransactions)
            .Where(s => s.OpenedAt >= from && s.OpenedAt < to)
            .OrderBy(s => s.OpenedAt)
            .ToListAsync(cancellationToken);

        var names = await StaffNamesAsync(shifts.Select(s => s.StaffUserId), cancellationToken);

        // Cash the owner collected, or a settlement paid, out of a closed drawer afterwards: it is no longer in that
        // drawer, so what it holds is the counted cash less this. A draw made while the shift was still open already
        // lowered what it was expected to hold, so it does not come off the count a second time - the same rule
        // TreasuryRepository.GetLatestClosedShiftCashAsync applies to the pool.
        var shiftIds = shifts.Select(s => s.Id).ToList();
        var drawnAfterClose = await _db.Set<TreasuryDrawPart>().AsNoTracking()
            .Where(part => part.ShiftId != null && shiftIds.Contains(part.ShiftId!.Value) && !part.ShiftWasOpen)
            .GroupBy(part => part.ShiftId!.Value)
            .Select(group => new { ShiftId = group.Key, Amount = group.Sum(part => part.Amount) })
            .ToListAsync(cancellationToken);
        var drawnByShift = drawnAfterClose.ToDictionary(x => x.ShiftId, x => x.Amount);

        static decimal Sum(IEnumerable<CashTransaction> tx, CashTransactionType type)
            => tx.Where(t => t.Type == type).Sum(t => t.Amount);

        // An expense reversal is an Adjustment-In row that names the expense entry it cancels (ExpensesHandler.ReverseAsync).
        // It belongs to the Expense column: left among the adjustments, the same money shows twice and the columns stop
        // adding up to the expected cash the drawer was counted against.
        // Owner, 8 Dec 2026: the reversal now goes into whichever drawer is open, which can be a later shift than the one
        // that paid the expense, so the pair is matched by the expense id and not by both rows sitting in one shift. The
        // reversed amount is money that came back, never money still out of the drawer (the reports' point 7).
        var reversedExpenseIds = (await _db.ExpenseEntries.AsNoTracking()
                .Where(e => e.ReversalOfId != null)
                .Select(e => e.ReversalOfId!.Value)
                .ToListAsync(cancellationToken))
            .ToHashSet();

        decimal ExpenseReversed(Shift s)
            => s.CashTransactions
                .Where(t => t.Type == CashTransactionType.Adjustment
                            && t.Direction == CashDirection.In
                            && t.SourceType == nameof(ExpenseEntry)
                            && t.SourceId is { } reversed
                            && reversedExpenseIds.Contains(reversed))
                .Sum(t => t.Amount);

        return shifts.Select(s => new ShiftReportRow(
            s.Id,
            s.StaffUserId,
            names.GetValueOrDefault(s.StaffUserId, string.Empty),
            s.OpenedAt,
            s.ClosedAt,
            s.Status.ToString(),
            Sum(s.CashTransactions, CashTransactionType.OpeningBalance),
            Sum(s.CashTransactions, CashTransactionType.SaleCash),
            Sum(s.CashTransactions, CashTransactionType.Expense) - ExpenseReversed(s),
            Sum(s.CashTransactions, CashTransactionType.Withdrawal),
            Sum(s.CashTransactions, CashTransactionType.StockPurchase)
                - Sum(s.CashTransactions, CashTransactionType.StockPurchaseReversal),
            Sum(s.CashTransactions, CashTransactionType.Refund),
            s.ExpectedCash,
            s.ActualCash,
            s.CashDifference,
            Sum(s.CashTransactions, CashTransactionType.SupplierPayment),
            Sum(s.CashTransactions, CashTransactionType.DebtPayment),
            Sum(s.CashTransactions, CashTransactionType.OwnerCollection),
            // Every other adjustment (a reversed supplier payment, a hand correction), plus the repayments of what the
            // venue owed the admin: the expense reversals already sit in the Expense column above, and a repayment of a
            // payable has no column of its own, so without it here the columns would no longer rebuild the expected cash.
            s.CashTransactions.Where(t => t.Type == CashTransactionType.Adjustment).Sum(t => t.SignedAmount)
                + s.CashTransactions.Where(t => t.Type == CashTransactionType.AdminPayableRepayment).Sum(t => t.SignedAmount)
                - ExpenseReversed(s),
            drawnByShift.GetValueOrDefault(s.Id))).ToList();
    }

    public async Task<IReadOnlyList<EmployeeReportRow>> GetEmployeeReportAsync(
        DateTimeOffset from,
        DateTimeOffset to,
        CancellationToken cancellationToken = default)
    {
        var shifts = await GetShiftReportAsync(from, to, cancellationToken);

        var invoices = await _db.Sales.AsNoTracking()
            .Where(s => s.PaidAt != null && s.PaidAt >= from && s.PaidAt < to
                        && (s.Status == SaleStatus.Paid || s.Status == SaleStatus.Refunded))
            .GroupBy(s => s.CreatedById)
            .Select(g => new { Staff = g.Key, Count = g.Count(), Revenue = g.Sum(s => s.Total) })
            .ToListAsync(cancellationToken);

        // A refund cancels the invoice of the person who sold it, so it comes off that person's revenue here too - by the
        // invoice's full value, on the day of the refund (DEF-2, register of 19 Dec 2026).
        var refundsByStaff = (await RefundsInPeriodAsync(from, to, cancellationToken))
            .GroupBy(r => r.SoldById)
            .ToDictionary(g => g.Key, g => g.Sum(x => x.InvoiceTotal));

        var staffIds = shifts.Select(s => s.StaffUserId)
            .Union(invoices.Select(i => i.Staff))
            .Union(refundsByStaff.Keys)
            .Distinct().ToList();
        var names = await StaffNamesAsync(staffIds, cancellationToken);

        return staffIds.Select(id =>
            {
                var revenue = invoices.FirstOrDefault(i => i.Staff == id)?.Revenue ?? 0m;
                var refunded = refundsByStaff.GetValueOrDefault(id);
                return new EmployeeReportRow(
                    id,
                    names.GetValueOrDefault(id, string.Empty),
                    shifts.Count(s => s.StaffUserId == id),
                    invoices.FirstOrDefault(i => i.Staff == id)?.Count ?? 0,
                    revenue,
                    shifts.Where(s => s.StaffUserId == id).Sum(s => s.Expenses),
                    shifts.Where(s => s.StaffUserId == id).Sum(s => s.Withdrawals),
                    shifts.Where(s => s.StaffUserId == id).Sum(s => s.Difference ?? 0m),
                    refunded,
                    revenue - refunded);
            })
            .OrderByDescending(r => r.Revenue)
            .ToList();
    }

    public async Task<IReadOnlyList<WithdrawalCategoryTotalRow>> GetWithdrawalsByCategoryAsync(
        DateTimeOffset from,
        DateTimeOffset to,
        CancellationToken cancellationToken = default)
    {
        // Grouped in memory: a month holds few withdrawals, and the label may be an admin-defined name rather than the
        // fixed "Advance"/"Other" pair, so the grouping key is whatever the row carries.
        var rows = await _db.CashTransactions.AsNoTracking()
            .Where(t => t.Type == CashTransactionType.Withdrawal && t.CreatedAt >= from && t.CreatedAt < to)
            .Select(t => new { t.Category, t.Amount })
            .ToListAsync(cancellationToken);

        return rows
            .GroupBy(r => string.IsNullOrWhiteSpace(r.Category) ? "Other" : r.Category!)
            .Select(g => new WithdrawalCategoryTotalRow(g.Key, g.Count(), g.Sum(x => x.Amount)))
            .OrderByDescending(r => r.Total)
            .ThenBy(r => r.Category, StringComparer.Ordinal)
            .ToList();
    }

    public async Task<IReadOnlyList<SessionCancellationRow>> GetSessionCancellationsAsync(
        DateTimeOffset from,
        DateTimeOffset to,
        CancellationToken cancellationToken = default)
    {
        // A cancelled session is never charged, so the amount column is zero by rule; the played time is kept so the
        // owner can see how much play time was given away, and the audit row says who did it and when.
        var sessions = await _db.Sessions.AsNoTracking()
            .Include(s => s.Segments).ThenInclude(g => g.Pauses)
            .Where(s => s.Status == SessionStatus.Cancelled && s.CancelledAt != null && s.CancelledAt >= from && s.CancelledAt < to)
            .OrderByDescending(s => s.CancelledAt)
            .Take(500)
            .ToListAsync(cancellationToken);

        if (sessions.Count == 0)
            return Array.Empty<SessionCancellationRow>();

        var sessionIds = sessions.Select(s => s.Id.ToString()).ToList();
        var audits = await _db.AuditLogs.AsNoTracking()
            .Where(a => a.EntityType == "Session" && a.EntityId != null && sessionIds.Contains(a.EntityId)
                        && (a.Action == "Session.Cancelled" || a.Action == "Session.Voided"))
            .Select(a => new { a.EntityId, a.UserId })
            .ToListAsync(cancellationToken);

        var actorIds = audits.Where(a => a.UserId != null).Select(a => a.UserId!.Value).Distinct().ToList();
        var actors = await _db.Users.AsNoTracking()
            .Where(u => actorIds.Contains(u.Id))
            .Select(u => new { u.Id, u.FullName, u.UserName })
            .ToListAsync(cancellationToken);

        var deviceIds = sessions.SelectMany(s => s.Segments).Select(g => g.DeviceId).Distinct().ToList();
        var devices = await _db.Devices.AsNoTracking()
            .Where(d => deviceIds.Contains(d.Id))
            .Select(d => new { d.Id, d.Name })
            .ToListAsync(cancellationToken);

        var shiftIds = sessions.Select(s => s.StartShiftId).Distinct().ToList();
        var shifts = await _db.Shifts.AsNoTracking()
            .Where(x => shiftIds.Contains(x.Id))
            .Select(x => new { x.Id, x.StaffUserId })
            .ToListAsync(cancellationToken);

        var staffIds = shifts.Select(x => x.StaffUserId).Distinct().ToList();
        var staff = await _db.Users.AsNoTracking()
            .Where(u => staffIds.Contains(u.Id))
            .Select(u => new { u.Id, u.FullName, u.UserName })
            .ToListAsync(cancellationToken);

        return sessions.Select(s =>
        {
            var cancelledAt = s.CancelledAt ?? s.CreatedAt;
            var lastSegment = s.Segments.OrderByDescending(g => g.StartedAt).FirstOrDefault();
            var deviceName = lastSegment is null ? null : devices.FirstOrDefault(d => d.Id == lastSegment.DeviceId)?.Name;
            var shift = shifts.FirstOrDefault(x => x.Id == s.StartShiftId);
            var staffUser = shift is null ? null : staff.FirstOrDefault(u => u.Id == shift.StaffUserId);
            var audit = audits.FirstOrDefault(a => a.EntityId == s.Id.ToString());
            var actor = audit?.UserId is { } actorId ? actors.FirstOrDefault(u => u.Id == actorId) : null;
            var playedSeconds = (long)s.Segments.Sum(g => g.GetBillableDuration(cancelledAt).TotalSeconds);

            return new SessionCancellationRow(
                s.Id,
                deviceName,
                staffUser?.FullName ?? staffUser?.UserName,
                s.CreatedAt,
                cancelledAt,
                s.CancellationReason,
                s.IsVoided,
                playedSeconds,
                0m,
                actor?.FullName ?? actor?.UserName);
        }).ToList();
    }

    public async Task<IReadOnlyList<DeviceReportRow>> GetDeviceReportAsync(
        DateTimeOffset from,
        DateTimeOffset to,
        CancellationToken cancellationToken = default)
    {
        var devices = await _db.Devices.AsNoTracking().ToListAsync(cancellationToken);
        var sessions = await _db.Sessions.AsNoTracking()
            .Include(s => s.Segments).ThenInclude(g => g.Pauses)
            .Where(s => s.CreatedAt >= from && s.CreatedAt < to && s.Status != SessionStatus.Cancelled)
            .ToListAsync(cancellationToken);

        var now = GhostClock.UtcNow;
        var perDevice = new Dictionary<Guid, DeviceAccumulator>();

        foreach (var session in sessions)
        {
            foreach (var segment in session.Segments)
            {
                if (!perDevice.TryGetValue(segment.DeviceId, out var entry))
                {
                    entry = new DeviceAccumulator();
                    perDevice[segment.DeviceId] = entry;
                }

                var duration = segment.GetBillableDuration(now);
                entry.Sessions.Add(session.Id);
                entry.Ticks += duration.Ticks;
                // Revenue is attributed by time share at the segment's hourly rate (before the final round-up).
                entry.Revenue += (decimal)duration.TotalHours * segment.AppliedHourlyRate;
            }
        }

        return devices.Select(d =>
            {
                var has = perDevice.TryGetValue(d.Id, out var v);
                return new DeviceReportRow(
                    d.Id,
                    d.Name,
                    d.Category,
                    has ? v.Sessions.Count : 0,
                    has ? decimal.Round((decimal)TimeSpan.FromTicks(v.Ticks).TotalHours, 2) : 0m,
                    has ? decimal.Round(v.Revenue, 2) : 0m);
            })
            .OrderByDescending(r => r.Hours)
            .ToList();
    }

    private async Task<Dictionary<Guid, string>> StaffNamesAsync(
        IEnumerable<Guid> ids,
        CancellationToken cancellationToken)
    {
        var list = ids.Distinct().ToList();
        return await _db.Set<ApplicationUser>().AsNoTracking()
            .Where(u => list.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id, u => u.FullName, cancellationToken);
    }

    /// <summary>Played hours of sessions that started in the range, from billable segment time.</summary>
    private async Task<decimal> ComputeGamingHoursAsync(
        DateTimeOffset from,
        DateTimeOffset to,
        CancellationToken cancellationToken)
    {
        var sessions = await _db.Sessions.AsNoTracking()
            .Include(s => s.Segments).ThenInclude(g => g.Pauses)
            .Where(s => s.CreatedAt >= from && s.CreatedAt < to && s.Status != SessionStatus.Cancelled)
            .ToListAsync(cancellationToken);

        var now = GhostClock.UtcNow;
        var ticks = sessions.Sum(s => s.GetTotalBillableDuration(now).Ticks);
        return decimal.Round((decimal)TimeSpan.FromTicks(ticks).TotalHours, 2);
    }

    private sealed class DeviceAccumulator
    {
        public HashSet<Guid> Sessions { get; } = new();
        public long Ticks { get; set; }
        public decimal Revenue { get; set; }
    }
}
