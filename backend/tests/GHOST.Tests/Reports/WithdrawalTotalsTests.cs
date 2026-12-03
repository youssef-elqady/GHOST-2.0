using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace GHOST.Tests.Reports;

/// <summary>
/// The monthly per-label withdrawal totals the user asked for on 2026-12-03 22:32: money taken out of the drawer grouped
/// by the label it was taken under, with an advance kept on its own label.
/// </summary>
public sealed class WithdrawalTotalsTests
{
    private static readonly Guid Staff = Guid.NewGuid();

    private static DbContextOptions<GHOSTDbContext> NewDatabase()
        => new DbContextOptionsBuilder<GHOSTDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString("N")).Options;

    [Fact]
    public async Task Withdrawals_are_totalled_per_label_largest_first_and_advances_stay_separate()
    {
        var options = NewDatabase();
        await using (var setup = new GHOSTDbContext(options))
        {
            var day = new BusinessDay(new DateOnly(2026, 12, 3));
            var shift = day.OpenShift(Staff, 5000m);
            shift.RecordCash(CashTransactionType.Withdrawal, CashDirection.Out, 120m, Staff, "نور", "كهربا");
            shift.RecordCash(CashTransactionType.Withdrawal, CashDirection.Out, 80m, Staff, "نور تاني", "كهربا");
            shift.RecordCash(CashTransactionType.Withdrawal, CashDirection.Out, 1000m, Staff, "إيجار", "إيجار");
            shift.RecordCash(CashTransactionType.Withdrawal, CashDirection.Out, 200m, Staff, "سلفة", "Advance", Staff);
            await setup.BusinessDays.AddAsync(day);
            await setup.SaveChangesAsync();
        }

        await using (var read = new GHOSTDbContext(options))
        {
            var rows = await new ReportQueries(read).GetWithdrawalsByCategoryAsync(
                new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero),
                new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero));

            Assert.Equal(3, rows.Count);

            // Largest first; a tie keeps a stable order, so the tie is read by label rather than by position.
            Assert.Equal("إيجار", rows[0].Category);
            Assert.Equal(1000m, rows[0].Total);
            Assert.Equal(1, rows[0].Count);

            var byLabel = rows.ToDictionary(r => r.Category);
            Assert.Equal(200m, byLabel["كهربا"].Total);
            Assert.Equal(2, byLabel["كهربا"].Count);
            Assert.Equal(200m, byLabel["Advance"].Total);
            Assert.Equal(1, byLabel["Advance"].Count);
            Assert.Equal(1400m, rows.Sum(r => r.Total));
        }
    }

    [Fact]
    public async Task A_window_that_holds_no_withdrawals_returns_nothing()
    {
        var options = NewDatabase();
        await using (var setup = new GHOSTDbContext(options))
        {
            var day = new BusinessDay(new DateOnly(2026, 12, 3));
            day.OpenShift(Staff, 1000m)
                .RecordCash(CashTransactionType.Withdrawal, CashDirection.Out, 50m, Staff, "جديد", "كهربا");
            await setup.BusinessDays.AddAsync(day);
            await setup.SaveChangesAsync();
        }

        await using (var read = new GHOSTDbContext(options))
        {
            var rows = await new ReportQueries(read).GetWithdrawalsByCategoryAsync(
                new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero),
                new DateTimeOffset(2020, 2, 1, 0, 0, 0, TimeSpan.Zero));

            Assert.Empty(rows);
        }
    }
}
