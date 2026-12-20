using GHOST.Domain.Common;
using GHOST.API.Security;
using GHOST.API.Reports;
using GHOST.Application.Reports;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GHOST.API.Controllers;

/// <summary>Admin-only dashboards and reports.</summary>
[ApiController]
[Authorize(Policy = AuthorizationPolicies.AdminOnly)]
[Route("api/reports")]
public sealed class ReportsController : ControllerBase
{
    private readonly IReportQueries _queries;

    public ReportsController(IReportQueries queries) => _queries = queries;

    /// <summary>Dashboard for a half-open range [from, to). Defaults to the last 24 hours.</summary>
    [HttpGet("dashboard")]
    public async Task<IActionResult> Dashboard(
        [FromQuery] DateTimeOffset? from,
        [FromQuery] DateTimeOffset? to,
        CancellationToken cancellationToken)
    {
        var end = to ?? GhostClock.UtcNow;
        // Default to the venue's own day on the Cairo clock, not a rolling 24 hours (audit finding A4).
        var start = from ?? GHOST.Application.Common.VenueClock.DayStart(end);

        if (start >= end)
            return BadRequest(new { error = "'from' must be before 'to'." });

        if (end - start > TimeSpan.FromDays(366))
            return BadRequest(new { error = "The range cannot exceed one year." });

        return Ok(await _queries.GetDashboardAsync(start, end, cancellationToken));
    }

    /// <summary>Revenue per local calendar day. Without utcOffsetMinutes the day follows the real Cairo clock (UTC+2 winter, UTC+3 summer).</summary>
    [HttpGet("daily")]
    public async Task<IActionResult> Daily(
        [FromQuery] DateTimeOffset? from,
        [FromQuery] DateTimeOffset? to,
        [FromQuery] int? utcOffsetMinutes = null,
        [FromQuery] string? format = null,
        CancellationToken cancellationToken = default)
    {
        if (!TryRange(from, to, out var start, out var end, out var error))
            return BadRequest(new { error });

        if (utcOffsetMinutes is { } o && (o < -720 || o > 840))
            return BadRequest(new { error = "utcOffsetMinutes is out of range." });

        var rows = await _queries.GetDailySeriesAsync(
            start, end, TimeSpan.FromMinutes(utcOffsetMinutes ?? 120), cancellationToken,
            utcOffsetMinutes is null ? GHOST.Application.Reports.ReportDays.Cairo() : null);
        return IsCsv(format)
            ? Csv("daily", new[] { "Date", "Invoices", "Revenue", "GamingRevenue", "ProductRevenue", "Refunds", "NetRevenue" },
                rows.Select(r => (IReadOnlyList<object?>)new object?[] { r.Date, r.Invoices, r.Revenue, r.GamingRevenue, r.ProductRevenue, r.Refunds, r.NetRevenue }))
            : Ok(rows);
    }

    /// <summary>
    /// Numbers below the highest invoice number that no invoice uses. They are not invoices and not sales.
    /// Gaps with a recorded reason are separated from gaps with no record.
    /// </summary>
    [HttpGet("invoice-number-gaps")]
    public async Task<IActionResult> InvoiceNumberGaps(
        [FromServices] GHOST.Application.Sales.IInvoiceNumberGapQuery query,
        CancellationToken cancellationToken)
        => Ok(await query.GetAsync(cancellationToken));

    [HttpGet("shifts")]
    public async Task<IActionResult> Shifts(
        [FromQuery] DateTimeOffset? from,
        [FromQuery] DateTimeOffset? to,
        [FromQuery] string? format = null,
        CancellationToken cancellationToken = default)
    {
        if (!TryRange(from, to, out var start, out var end, out var error))
            return BadRequest(new { error });

        var rows = await _queries.GetShiftReportAsync(start, end, cancellationToken);
        return IsCsv(format)
            ? Csv("shifts",
                new[] { "Staff", "OpenedAt", "ClosedAt", "Status", "Opening", "SalesCash", "Expenses", "Withdrawals", "StockPurchases", "Refunds", "SupplierPayments", "DebtPayments", "OwnerCollections", "Adjustments", "Expected", "Actual", "Difference" },
                rows.Select(r => (IReadOnlyList<object?>)new object?[] { r.StaffName, r.OpenedAt, r.ClosedAt, r.Status, r.OpeningCash, r.SalesCash, r.Expenses, r.Withdrawals, r.StockPurchases, r.Refunds, r.SupplierPayments, r.DebtPayments, r.OwnerCollections, r.Adjustments, r.ExpectedCash, r.ActualCash, r.Difference }))
            : Ok(rows);
    }

    [HttpGet("employees")]
    public async Task<IActionResult> Employees(
        [FromQuery] DateTimeOffset? from,
        [FromQuery] DateTimeOffset? to,
        [FromQuery] string? format = null,
        CancellationToken cancellationToken = default)
    {
        if (!TryRange(from, to, out var start, out var end, out var error))
            return BadRequest(new { error });

        var rows = await _queries.GetEmployeeReportAsync(start, end, cancellationToken);
        return IsCsv(format)
            ? Csv("employees",
                new[] { "Staff", "Shifts", "Invoices", "Revenue", "Refunds", "NetRevenue", "Expenses", "Withdrawals", "CashDifferences" },
                rows.Select(r => (IReadOnlyList<object?>)new object?[] { r.StaffName, r.Shifts, r.Invoices, r.Revenue, r.Refunds, r.NetRevenue, r.Expenses, r.Withdrawals, r.CashDifferences }))
            : Ok(rows);
    }

    [HttpGet("devices")]
    public async Task<IActionResult> Devices(
        [FromQuery] DateTimeOffset? from,
        [FromQuery] DateTimeOffset? to,
        [FromQuery] string? format = null,
        CancellationToken cancellationToken = default)
    {
        if (!TryRange(from, to, out var start, out var end, out var error))
            return BadRequest(new { error });

        var rows = await _queries.GetDeviceReportAsync(start, end, cancellationToken);
        return IsCsv(format)
            ? Csv("devices", new[] { "Device", "Category", "Sessions", "Hours", "Revenue" },
                rows.Select(r => (IReadOnlyList<object?>)new object?[] { r.Name, r.Category, r.Sessions, r.Hours, r.Revenue }))
            : Ok(rows);
    }

    /// <summary>Money taken out of the drawer, totalled per admin-defined label for the range (a month, usually).</summary>
    [HttpGet("withdrawals-by-category")]
    public async Task<IActionResult> WithdrawalsByCategory(
        [FromQuery] DateTimeOffset? from,
        [FromQuery] DateTimeOffset? to,
        CancellationToken cancellationToken = default)
    {
        if (!TryRange(from, to, out var start, out var end, out var error))
            return BadRequest(new { error });

        return Ok(await _queries.GetWithdrawalsByCategoryAsync(start, end, cancellationToken));
    }

    /// <summary>Cancelled and voided sessions: who cancelled, when, why, and the play time given away.</summary>
    [HttpGet("session-cancellations")]
    public async Task<IActionResult> SessionCancellations(
        [FromQuery] DateTimeOffset? from,
        [FromQuery] DateTimeOffset? to,
        CancellationToken cancellationToken = default)
    {
        if (!TryRange(from, to, out var start, out var end, out var error))
            return BadRequest(new { error });

        return Ok(await _queries.GetSessionCancellationsAsync(start, end, cancellationToken));
    }

    /// <summary>Profit statement: revenue, cost of the products sold, expenses by category, net profit.</summary>
    [HttpGet("profit")]
    public async Task<IActionResult> Profit(
        [FromQuery] DateTimeOffset? from,
        [FromQuery] DateTimeOffset? to,
        CancellationToken cancellationToken = default)
    {
        if (!TryRange(from, to, out var start, out var end, out var error))
            return BadRequest(new { error });

        return Ok(await _queries.GetProfitAsync(start, end, cancellationToken));
    }

    /// <summary>Profit per activity (games by play type, products) per month: revenue, direct cost, margin.</summary>
    [HttpGet("profit-by-activity")]
    public async Task<IActionResult> ProfitByActivity(
        [FromQuery] DateTimeOffset? from,
        [FromQuery] DateTimeOffset? to,
        CancellationToken cancellationToken = default)
    {
        if (!TryRange(from, to, out var start, out var end, out var error))
            return BadRequest(new { error });

        return Ok(await _queries.GetProfitByActivityAsync(start, end, cancellationToken));
    }

    /// <summary>Products sold per category for the period: units, revenue and frozen cost, on the profit statement's basis.</summary>
    [HttpGet("product-sales-by-category")]
    public async Task<IActionResult> ProductSalesByCategory(
        [FromQuery] DateTimeOffset? from,
        [FromQuery] DateTimeOffset? to,
        CancellationToken cancellationToken = default)
    {
        if (!TryRange(from, to, out var start, out var end, out var error))
            return BadRequest(new { error });

        return Ok(await _queries.GetProductSalesByCategoryAsync(start, end, cancellationToken));
    }

    /// <summary>What each product sold, its frozen cost and its profit, for the period.</summary>
    [HttpGet("margins")]
    public async Task<IActionResult> Margins(
        [FromQuery] DateTimeOffset? from,
        [FromQuery] DateTimeOffset? to,
        CancellationToken cancellationToken = default)
    {
        if (!TryRange(from, to, out var start, out var end, out var error))
            return BadRequest(new { error });

        return Ok(await _queries.GetMarginsAsync(start, end, cancellationToken));
    }

    private static bool IsCsv(string? format) => string.Equals(format, "csv", StringComparison.OrdinalIgnoreCase);

    private FileContentResult Csv(string name, IReadOnlyList<string> headers, IEnumerable<IReadOnlyList<object?>> rows)
        => File(CsvWriter.Build(headers, rows), "text/csv; charset=utf-8", $"ghost-{name}-{GhostClock.UtcNow:yyyyMMdd}.csv");

    private static bool TryRange(
        DateTimeOffset? from, DateTimeOffset? to, out DateTimeOffset start, out DateTimeOffset end, out string? error)
    {
        end = to ?? GhostClock.UtcNow;
        start = from ?? end.AddDays(-30);
        error = null;

        if (start >= end)
            error = "'from' must be before 'to'.";
        else if (end - start > TimeSpan.FromDays(366))
            error = "The range cannot exceed one year.";

        return error is null;
    }
}
