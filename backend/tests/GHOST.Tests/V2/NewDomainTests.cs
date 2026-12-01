using GHOST.Domain.Common;
using GHOST.Domain.Entities;
using GHOST.Domain.Exceptions;

namespace GHOST.Tests.V2;

public sealed class NewDomainTests
{
    [Theory]
    [InlineData("أحمد  علي", "احمد علي")]
    [InlineData("  فاطمة ", "فاطمه")]
    [InlineData("مصطفى", "مصطفي")]
    [InlineData("مُحَمَّد", "محمد")]
    [InlineData("ALI", "ali")]
    public void Fold_MergesVariants(string input, string expected) => Assert.Equal(expected, NameNormalizer.Fold(input));

    [Fact]
    public void Fold_SameNameDifferentSpelling_IsEqual() => Assert.Equal(NameNormalizer.Fold("احمد سمير"), NameNormalizer.Fold(" أحمد   سمير "));

    [Fact]
    public void Customer_KeepsDisplayNameAndRejectsBlank()
    {
        var c = Customer.Create("  أحمد   سمير ", " 010 ", Guid.NewGuid());
        Assert.Equal("أحمد سمير", c.Name);
        Assert.Equal("احمد سمير", c.NormalizedName);
        Assert.Equal("010", c.Phone);
        Assert.Throws<BusinessRuleValidationException>(() => Customer.Create("   ", null, null));
        Assert.Throws<BusinessRuleValidationException>(() => Customer.Create(new string('ا', 101), null, null));
    }

    [Fact]
    public void Withdrawal_RequiresPositiveTwoDecimalAmount()
    {
        var ok = WorkerWithdrawal.Record(Guid.NewGuid(), 30.5m, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), " ", " k ");
        Assert.Null(ok.Note);
        Assert.Equal("k", ok.IdempotencyKey);
        Assert.Throws<BusinessRuleValidationException>(() => WorkerWithdrawal.Record(Guid.NewGuid(), 0m, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), null, null));
        Assert.Throws<BusinessRuleValidationException>(() => WorkerWithdrawal.Record(Guid.NewGuid(), 1.234m, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), null, null));
        Assert.Throws<BusinessRuleValidationException>(() => WorkerWithdrawal.Record(Guid.Empty, 5m, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), null, null));
    }

    [Fact]
    public void Wage_AndDays_Validate()
    {
        var by = Guid.NewGuid();
        Assert.Throws<BusinessRuleValidationException>(() => WorkerWage.Set(Guid.NewGuid(), -1m, new DateOnly(2026, 12, 1), by));
        var d = WorkerMonthDays.Create(Guid.NewGuid(), new DateOnly(2026, 12, 17), 12.5m, by);
        Assert.Equal(new DateOnly(2026, 12, 1), d.Month);
        Assert.Throws<BusinessRuleValidationException>(() => d.Set(32m, by));
        Assert.Throws<BusinessRuleValidationException>(() => d.Set(10.25m, by));
    }

    [Fact]
    public void Product_SpecialPrice_RejectsNegative()
    {
        var p = Product.CreateActive("شاي", null, null, "مشروبات", "cup", 15m, Guid.NewGuid());
        p.SetSpecialPrice(10m);
        Assert.Equal(10m, p.SpecialPrice);
        p.SetSpecialPrice(null);
        Assert.Null(p.SpecialPrice);
        Assert.Throws<BusinessRuleValidationException>(() => p.SetSpecialPrice(-1m));
    }
}
