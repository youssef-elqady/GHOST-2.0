using GHOST.Application.Alerts;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace GHOST.Tests.Operations;

/// <summary>Withdrawal alerts: at or above the threshold, or any withdrawal categorised as Other.</summary>
public sealed class WithdrawalAlertTests
{
    private static readonly AlertThresholds Thresholds = new(500, 50, 20, 3, 200);

    [Fact]
    public async Task OnlyLargeOrOtherWithdrawals_AreAlerted_WithTheRightSeverity()
    {
        var staff = Guid.NewGuid();
        var shift = new BusinessDay(new DateOnly(2026, 11, 29)).OpenShift(staff, 5000m);
        var small = shift.RecordCash(CashTransactionType.Withdrawal, CashDirection.Out, 100m, staff, "شراء", "Supplies");
        var edge = shift.RecordCash(CashTransactionType.Withdrawal, CashDirection.Out, 500m, staff, "شراء", "Supplies");
        var huge = shift.RecordCash(CashTransactionType.Withdrawal, CashDirection.Out, 1500m, staff, "شراء", "Supplies");
        var other = shift.RecordCash(CashTransactionType.Withdrawal, CashDirection.Out, 50m, staff, "أخرى", "Other");

        await using var db = new GHOSTDbContext(new DbContextOptionsBuilder<GHOSTDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString("N")).Options);
        db.Shifts.Add(shift);
        await db.SaveChangesAsync();

        var alerts = (await new AlertQueries(db).GetAlertsAsync(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1), Thresholds))
            .Where(a => a.Type == AlertTypes.LargeWithdrawal).ToList();

        Assert.Equal(3, alerts.Count);
        Assert.DoesNotContain(alerts, a => a.EntityId == small.Id);
        Assert.Equal("Warning", alerts.Single(a => a.EntityId == edge.Id).Severity);
        Assert.Equal("Critical", alerts.Single(a => a.EntityId == huge.Id).Severity);
        Assert.Equal("Info", alerts.Single(a => a.EntityId == other.Id).Severity);
    }
}
