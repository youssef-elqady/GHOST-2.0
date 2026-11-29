using GHOST.Application.Alerts;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Domain.Exceptions;
using GHOST.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace GHOST.Tests.Cash;

/// <summary>
/// Closing rule agreed with the owner: only a shortage needs a reason. A surplus or an exact count closes without one,
/// and the Admin gets an information alert naming the staff member whose shift closed with a surplus.
/// </summary>
public sealed class ShiftSurplusTests
{
    private static readonly AlertThresholds Thresholds = new(500, 50, 20, 3, 200);

    private static Shift OpenShiftWith(Guid staff, decimal opening = 250m)
        => new BusinessDay(new DateOnly(2026, 11, 29)).OpenShift(staff, opening);

    [Fact]
    public void Surplus_ClosesWithoutReason_AndRecordsThePositiveDifference()
    {
        var shift = OpenShiftWith(Guid.NewGuid());

        shift.Close(300m, null);

        Assert.Equal(ShiftStatus.Closed, shift.Status);
        Assert.Equal(50m, shift.CashDifference);
    }

    [Fact]
    public void ExactCount_ClosesWithoutReason()
    {
        var shift = OpenShiftWith(Guid.NewGuid());

        shift.Close(250m, null);

        Assert.Equal(0m, shift.CashDifference);
    }

    [Fact]
    public void Shortage_StillRequiresAReason()
    {
        var shift = OpenShiftWith(Guid.NewGuid());

        Assert.Throws<BusinessRuleValidationException>(() => shift.Close(200m, "  "));
        Assert.Equal(ShiftStatus.Open, shift.Status);

        shift.Close(200m, "عجز في الدرج");
        Assert.Equal(-50m, shift.CashDifference);
    }

    [Fact]
    public async Task SurplusShift_IsListedForTheAdmin_WithTheStaffMember_AndShortageIsNotASurplus()
    {
        var staff = Guid.NewGuid();
        var other = Guid.NewGuid();
        var over = OpenShiftWith(staff);
        over.Close(260m, null);
        var under = OpenShiftWith(other);
        under.Close(240m, "عجز");
        var exact = OpenShiftWith(Guid.NewGuid());
        exact.Close(250m, null);

        var name = Guid.NewGuid().ToString("N");
        await using var db = new GHOSTDbContext(new DbContextOptionsBuilder<GHOSTDbContext>().UseInMemoryDatabase(name).Options);
        db.Shifts.AddRange(over, under, exact);
        await db.SaveChangesAsync();

        var alerts = (await new AlertQueries(db).GetAlertsAsync(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1), Thresholds))
            .Where(a => a.Type == AlertTypes.CashSurplus).ToList();

        var alert = Assert.Single(alerts);
        Assert.Equal(staff, alert.StaffUserId);
        Assert.Equal(over.Id, alert.EntityId);
        Assert.Equal(10m, alert.Amount);
        Assert.Equal("Info", alert.Severity);
    }
}
