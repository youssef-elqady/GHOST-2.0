using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Domain.Exceptions;

namespace GHOST.Tests.Cash;

/// <summary>Cash counted at close is money: two decimals, like every other amount the system stores.</summary>
public sealed class ShiftCloseMoneyTests
{
    private static Shift Open() => new BusinessDay(new DateOnly(2026, 12, 3)).OpenShift(Guid.NewGuid(), 100m);

    [Fact]
    public void Actual_cash_with_more_than_two_decimals_is_refused()
    {
        var shift = Open();
        var error = Assert.Throws<BusinessRuleValidationException>(() => shift.Close(150.555m, null));
        Assert.Contains("two decimals", error.Message);
        Assert.Equal(ShiftStatus.Open, shift.Status);
    }

    [Fact]
    public void Two_decimals_are_accepted()
    {
        var shift = Open();
        shift.Close(150.55m, null);
        Assert.Equal(150.55m, shift.ActualCash);
        Assert.Equal(ShiftStatus.Closed, shift.Status);
    }
}
