using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace GHOST.Tests.Reports;

/// <summary>
/// What the drawer holds once cash has been taken out of a closed shift (map D2). The collections card shows the counted
/// cash less what left it after the close - an owner collection or a settlement paid from the pool - which is the figure
/// the treasury pool reports. A draw made while the shift was still open already lowered what the shift was expected to
/// hold, so it must not come off the count a second time.
/// </summary>
public sealed class ShiftReportDrawnAfterCloseTests
{
    private static readonly Guid Staff = Guid.NewGuid();
    private static readonly Guid Owner = Guid.NewGuid();

    private static DbContextOptions<GHOSTDbContext> NewDatabase()
        => new DbContextOptionsBuilder<GHOSTDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString("N")).Options;

    [Fact]
    public async Task Only_cash_collected_after_the_close_comes_off_the_counted_figure()
    {
        var options = NewDatabase();
        await using (var setup = new GHOSTDbContext(options))
        {
            var day = new BusinessDay(new DateOnly(2026, 12, 3));
            var shift = day.OpenShift(Staff, 500m);
            shift.RecordCash(CashTransactionType.SaleCash, CashDirection.In, 300m, Staff, "بيع", null);
            shift.Close(800m, null);

            var afterClose = TreasuryDraw.Create(Owner, 250m, "سحب المالك", null);
            afterClose.AddPart(shift.Id, 250m, shiftWasOpen: false);

            var duringShift = TreasuryDraw.Create(Owner, 100m, "سحب أثناء الشيفت", null);
            duringShift.AddPart(shift.Id, 100m, shiftWasOpen: true);

            await setup.BusinessDays.AddAsync(day);
            await setup.Set<TreasuryDraw>().AddAsync(afterClose);
            await setup.Set<TreasuryDraw>().AddAsync(duringShift);
            await setup.SaveChangesAsync();
        }

        await using (var read = new GHOSTDbContext(options))
        {
            var rows = await new ReportQueries(read).GetShiftReportAsync(
                new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero),
                new DateTimeOffset(2100, 1, 1, 0, 0, 0, TimeSpan.Zero));

            var row = Assert.Single(rows);
            Assert.Equal(800m, row.ActualCash);
            // The 100 taken while the shift was open is already inside the 800 the cashier counted.
            Assert.Equal(250m, row.DrawnAfterClose);
            Assert.Equal(550m, row.ActualCash!.Value - row.DrawnAfterClose);
        }
    }
}
