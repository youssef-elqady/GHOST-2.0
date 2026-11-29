using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Domain.Exceptions;

namespace GHOST.Tests.Expenses;

public sealed class ExpenseEntryTests
{
    private static readonly Guid Admin = Guid.NewGuid();

    [Fact]
    public void Record_KeepsTheHeadingAndAmount()
    {
        var entry = ExpenseEntry.Record("إيجار", 3000m, DateTimeOffset.UtcNow, MoneySource.Outside, Admin);

        Assert.Equal("إيجار", entry.Category);
        Assert.Equal(3000m, entry.Amount);
        Assert.Null(entry.ReversalOfId);
        Assert.Null(entry.CashTransactionId);
    }

    [Fact]
    public void Record_RejectsAMissingHeading()
        => Assert.Throws<BusinessRuleValidationException>(() =>
            ExpenseEntry.Record(" ", 100m, DateTimeOffset.UtcNow, MoneySource.Outside, Admin));

    [Fact]
    public void Record_RejectsAZeroAmount()
        => Assert.Throws<BusinessRuleValidationException>(() =>
            ExpenseEntry.Record("إيجار", 0m, DateTimeOffset.UtcNow, MoneySource.Outside, Admin));

    [Fact]
    public void Record_RequiresAShiftWhenPaidFromTheDrawer()
        => Assert.Throws<BusinessRuleValidationException>(() =>
            ExpenseEntry.Record("صيانة", 50m, DateTimeOffset.UtcNow, MoneySource.Drawer, Admin));

    [Fact]
    public void Reverse_CancelsTheSameAmountUnderTheSameHeading()
    {
        var original = ExpenseEntry.Record("مرتبات", 4500m, DateTimeOffset.UtcNow, MoneySource.Outside, Admin);
        var reversal = ExpenseEntry.Reverse(original, Admin, "تكرار");

        Assert.Equal(original.Id, reversal.ReversalOfId);
        Assert.Equal(4500m, reversal.Amount);
        Assert.Equal("مرتبات", reversal.Category);
    }

    [Fact]
    public void SalaryTerm_RejectsANegativeSalary()
        => Assert.Throws<BusinessRuleValidationException>(() =>
            StaffSalaryTerm.Set(Guid.NewGuid(), -1m, new DateOnly(2026, 11, 1), Admin));

    [Fact]
    public void SalaryTerm_KeepsTheMonthlyAmount()
    {
        var staff = Guid.NewGuid();
        var term = StaffSalaryTerm.Set(staff, 5000m, new DateOnly(2026, 11, 1), Admin);

        Assert.Equal(staff, term.StaffUserId);
        Assert.Equal(5000m, term.MonthlyAmount);
        Assert.Equal(new DateOnly(2026, 11, 1), term.EffectiveFrom);
    }
}
