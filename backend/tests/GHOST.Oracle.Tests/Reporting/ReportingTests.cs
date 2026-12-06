using GHOST.Application.Reports;
using GHOST.Oracle;
using GHOST.Oracle.Tests.Support;

namespace GHOST.Oracle.Tests.Reporting;

/// <summary>
/// Reporting rules, category "Reporting": net revenue is sales plus staff sales minus refunds, gross profit takes the
/// cost of the goods that stayed sold, expenses come next, and the gaming line split always adds back to the line.
/// </summary>
public sealed class ReportingTests
{
    [Fact]
    public void The_profit_statement_matches_the_oracle_over_300_random_sets()
    {
        var random = new DeterministicRandom(246810);
        for (var i = 0; i < 300; i++)
        {
            var gross = random.Next(0, 5000);
            var staffRevenue = random.Next(0, 500);
            var refunds = random.Next(0, 500);
            var productCost = random.Next(0, 3000);
            var staffCost = random.Next(0, 300);
            var returned = random.Next(0, 200);
            var expenses = random.Next(0, 2000);
            var productRevenue = random.Next(0, 4000);

            var statement = ProfitMath.Compute(new ProfitInputs(
                gross, refunds, GamingRevenue: 0m, ProductRevenue: productRevenue, Discounts: 0m, ProductCost: productCost, Expenses: expenses,
                Withdrawals: 0m, StockPurchases: 0m, StaffRevenue: staffRevenue, StaffCost: staffCost, ReturnedToStockCost: returned));

            var oracle = ReportRules.Profit(gross, staffRevenue, refunds, productCost, staffCost, returned, expenses, productRevenue);

            Assert.Equal(oracle.NetRevenue, statement.NetRevenue);
            Assert.Equal(oracle.GrossProfit, statement.GrossProfit);
            Assert.Equal(oracle.NetProfit, statement.NetProfit);
            Assert.Equal(oracle.MarginPercent, statement.NetMarginPercent);
            Assert.Equal(oracle.ProductCost, statement.ProductCost);
            Assert.Equal(oracle.ProductCostKnown, statement.ProductCostKnown);
        }
    }

    [Fact]
    public void Withdrawals_and_stock_purchases_are_shown_but_are_not_period_costs()
    {
        var statement = ProfitMath.Compute(new ProfitInputs(
            1000m, 0m, 0m, 800m, 0m, 400m, 100m, Withdrawals: 700m, StockPurchases: 900m));

        Assert.Equal(1000m, statement.NetRevenue);
        Assert.Equal(600m, statement.GrossProfit);
        Assert.Equal(500m, statement.NetProfit);
        Assert.Equal(700m, statement.Withdrawals);
        Assert.Equal(900m, statement.StockPurchases);
    }

    [Fact]
    public void A_margin_with_no_revenue_is_zero_not_a_division_error()
    {
        var statement = ProfitMath.Compute(new ProfitInputs(0m, 0m, 0m, 0m, 0m, 0m, 0m, 0m, 0m));
        Assert.Equal(0m, statement.NetMarginPercent);
        Assert.Equal(0m, ReportRules.MarginPercent(0m, -100m));
    }

    [Fact]
    public void An_unknown_product_cost_is_flagged_instead_of_showing_a_100_percent_margin()
    {
        var unknown = ProfitMath.Compute(new ProfitInputs(0m, 0m, 0m, 500m, 0m, 0m, 0m, 0m, 0m));
        Assert.False(unknown.ProductCostKnown);

        var noSales = ProfitMath.Compute(new ProfitInputs(0m, 0m, 0m, 0m, 0m, 0m, 0m, 0m, 0m));
        Assert.True(noSales.ProductCostKnown);
    }

    [Fact]
    public void Goods_that_came_back_to_the_shelf_leave_the_cost_of_goods()
    {
        var statement = ProfitMath.Compute(new ProfitInputs(
            1000m, 0m, 0m, 600m, 0m, 400m, 0m, 0m, 0m, 0m, 0m, ReturnedToStockCost: 150m));

        Assert.Equal(1000m, statement.NetRevenue);      // no refunds on this one
        Assert.Equal(750m, statement.GrossProfit);      // 1000 - (400 - 150)
        Assert.Equal(150m, statement.ReturnedToStockCost);
    }

    [Fact]
    public void The_gaming_line_split_always_adds_back_to_the_line_over_200_random_splits()
    {
        var random = new DeterministicRandom(135791);
        var playTypes = new[] { "Single", "Multi", "Movie" };
        for (var i = 0; i < 200; i++)
        {
            var slices = new List<ActivityProfitMath.GamingSlice>();
            var oracleSlices = new List<(string PlayType, long BillableTicks, decimal HourlyRate)>();
            for (var s = 0; s < random.Next(1, 5); s++)
            {
                var playType = random.Pick(playTypes);
                var ticks = (long)random.Next(1, 4 * 3600) * TimeSpan.TicksPerSecond;
                var rate = random.Pick(new[] { 25m, 40m, 60m, 80m });
                slices.Add(new ActivityProfitMath.GamingSlice(playType, ticks, rate));
                oracleSlices.Add((playType, ticks, rate));
            }

            var lineTotal = (decimal)random.Next(0, 500);
            var application = ActivityProfitMath.AllocateGamingLine(lineTotal, slices);
            var oracle = ReportRules.AllocateGamingLine(lineTotal, oracleSlices);

            Assert.Equal(lineTotal, application.Sum(a => a.Amount));
            Assert.Equal(lineTotal, oracle.Sum(o => o.Amount));
            Assert.Equal(oracle.Select(o => o.PlayType), application.Select(a => a.PlayType));
            for (var index = 0; index < oracle.Count; index++)
                Assert.Equal(oracle[index].Amount, application[index].Amount);
        }
    }

    [Fact]
    public void A_single_play_type_gets_the_whole_line()
    {
        var allocated = ActivityProfitMath.AllocateGamingLine(73m,
            new[] { new ActivityProfitMath.GamingSlice("Multi", TimeSpan.FromMinutes(45).Ticks, 60m) });
        Assert.Equal(73m, allocated.Single().Amount);
        Assert.Equal("Multi", allocated.Single().PlayType);
    }

    [Fact]
    public void A_multi_month_bill_is_spread_over_its_months_and_only_the_months_inside_the_period()
    {
        var bills = new[]
        {
            new SpreadExpenseInput("كهرباء", 300m, new DateOnly(2026, 1, 1), 3),
            new SpreadExpenseInput("إنترنت", 120m, new DateOnly(2026, 2, 1), 2),
            new SpreadExpenseInput("إيجار", 900m, new DateOnly(2026, 1, 1), 1), // a single month is not a spread bill
        };

        var perCategory = ExpenseSpread.PerCategory(bills);
        Assert.DoesNotContain(perCategory, row => row.Category == "إيجار");
        Assert.Equal(100m, perCategory.Single(row => row.Category == "كهرباء").PerMonth);
        Assert.Equal(60m, perCategory.Single(row => row.Category == "إنترنت").PerMonth);

        // January only: the electricity bill's first month.
        Assert.Equal(100m, ExpenseSpread.AllocatedForPeriod(bills, new DateOnly(2026, 1, 5), new DateOnly(2026, 1, 20)));
        // January to February: two electricity months + one internet month.
        Assert.Equal(260m, ExpenseSpread.AllocatedForPeriod(bills, new DateOnly(2026, 1, 1), new DateOnly(2026, 2, 28)));
        // A period after the bills: nothing.
        Assert.Equal(0m, ExpenseSpread.AllocatedForPeriod(bills, new DateOnly(2026, 6, 1), new DateOnly(2026, 6, 30)));
    }

    [Fact]
    public void A_report_day_follows_the_venue_clock_in_winter_and_in_summer()
    {
        var cairo = ReportDays.Cairo();
        Assert.Equal(new DateOnly(2026, 1, 2), ReportDays.LocalDay(new DateTimeOffset(2026, 1, 1, 22, 30, 0, TimeSpan.Zero), cairo));
        Assert.Equal(new DateOnly(2026, 7, 2), ReportDays.LocalDay(new DateTimeOffset(2026, 7, 1, 21, 30, 0, TimeSpan.Zero), cairo));
        Assert.Equal(new DateOnly(2026, 7, 1), ReportDays.LocalDay(new DateTimeOffset(2026, 7, 1, 20, 30, 0, TimeSpan.Zero), cairo));
    }
}
