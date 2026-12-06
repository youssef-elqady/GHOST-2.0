using GHOST.Application.Cash;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Infrastructure.Persistence;
using GHOST.Infrastructure.Persistence.Repositories;
using Microsoft.EntityFrameworkCore;

namespace GHOST.Tests.Cash;

/// <summary>
/// The shift cash summary shows the opening cash, the money in, the money out and the expected cash side by side, so
/// the four have to add up. The opening balance is both its own field and a row on the ledger, and it was counted in
/// the money in as well, so opening + in - out came out exactly one opening balance above the expected cash.
///
/// Hand numbers: opening 170, cash in 330, cash out 135, expected 365.
/// </summary>
public sealed class ShiftCashSummaryTests
{
    private static readonly Guid Staff = Guid.NewGuid();

    private static GHOSTDbContext NewDb()
        => new(new DbContextOptionsBuilder<GHOSTDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString("N")).Options);

    private static ShiftCashHandler Handler(GHOSTDbContext db)
        => new(new ShiftRepository(db), new UnitOfWork(db));

    [Fact]
    public async Task The_summarys_own_arithmetic_adds_up_to_the_expected_cash()
    {
        await using var db = NewDb();
        var shift = new BusinessDay(new DateOnly(2026, 12, 3)).OpenShift(Staff, 170m);
        shift.RecordCash(CashTransactionType.SaleCash, CashDirection.In, 330m, Staff, reason: "مبيعات");
        shift.RecordCash(CashTransactionType.Expense, CashDirection.Out, 135m, Staff, reason: "مصروف", category: "أخرى");
        db.Shifts.Add(shift);
        await db.SaveChangesAsync();

        var summary = (await Handler(db).GetSummaryAsync(shift.Id)).Value!;

        Assert.Equal(365m, summary.ExpectedCash);
        // The opening balance is its own field, so it is not counted again among the money that came in.
        Assert.Equal(330m, summary.TotalIn);
        Assert.Equal(135m, summary.TotalOut);
        Assert.Equal(summary.ExpectedCash, summary.OpeningCash + summary.TotalIn - summary.TotalOut);
        // The ledger still shows the opening row: it is the summary's totals that exclude it, not the ledger.
        Assert.Contains(summary.Entries, e => e.Type == nameof(CashTransactionType.OpeningBalance));
    }

    /// <summary>
    /// Total out on the summary is every kind of money that left the drawer, while the shift report's Expenses column is
    /// expenses only, so the two read differently (135 against 75 in the run) with nothing naming the difference. The
    /// summary now carries the split, so each figure has a name and the lines add to the total.
    /// </summary>
    [Fact]
    public async Task The_money_out_is_named_by_type_and_the_expense_line_matches_the_shift_report()
    {
        await using var db = NewDb();
        var shift = new BusinessDay(new DateOnly(2026, 12, 3)).OpenShift(Staff, 500m);
        shift.RecordCash(CashTransactionType.Expense, CashDirection.Out, 75m, Staff, reason: "مصروف", category: "أخرى");
        shift.RecordCash(CashTransactionType.StockPurchase, CashDirection.Out, 60m, Staff, reason: "توريد بضاعة");
        db.Shifts.Add(shift);
        await db.SaveChangesAsync();

        var summary = (await Handler(db).GetSummaryAsync(shift.Id)).Value!;

        Assert.Equal(135m, summary.TotalOut);
        Assert.Equal(75m, Assert.Single(summary.OutByType, t => t.Type == nameof(CashTransactionType.Expense)).Amount);
        Assert.Equal(60m, Assert.Single(summary.OutByType, t => t.Type == nameof(CashTransactionType.StockPurchase)).Amount);
        // Nothing in the total is left unnamed.
        Assert.Equal(summary.TotalOut, summary.OutByType.Sum(t => t.Amount));

        var row = Assert.Single(await new GHOST.Infrastructure.Persistence.ReportQueries(db).GetShiftReportAsync(
            DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddHours(1)));
        Assert.Equal(row.Expenses, summary.OutByType.Single(t => t.Type == nameof(CashTransactionType.Expense)).Amount);
    }
}
