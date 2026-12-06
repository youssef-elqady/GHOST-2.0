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
}
