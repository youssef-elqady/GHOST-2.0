using GHOST.Application.Seeding;

namespace GHOST.Tests.Seeding;

/// <summary>
/// The owner's drink cards (3 Dec 2026) need the detailed preparation steps in his existing database, not only in a fresh
/// one. This refresh touches preparation text only: never a price, never stock, never a recipe.
/// </summary>
public sealed class PrepStepRefreshTests
{
    private static VenueSeed Seed(params (string Name, string? Prep)[] products)
        => new(1, null, null, products.Select(p => new SeedProduct(p.Name, "فريش", null, null, null, p.Prep)).ToList(), null, null);

    [Fact]
    public void A_product_whose_text_differs_is_refreshed()
    {
        var plan = VenueSeedPlanner.PlanPrepStepRefresh(
            Seed(("آيس كوفي", "الخطوات:\n1. ذوّب النسكافيه.")),
            new Dictionary<string, string?> { ["آيس كوفي"] = "نسكافيه ٣ جم يذوب في مياه، يخلط ويصب." });

        var one = Assert.Single(plan);
        Assert.Equal("آيس كوفي", one.Name);
        Assert.Contains("ذوّب النسكافيه", one.Text);
    }

    [Fact]
    public void A_product_that_already_has_the_same_text_is_left_alone()
    {
        var plan = VenueSeedPlanner.PlanPrepStepRefresh(
            Seed(("شاي", "الخطوات:\n1. حط الفتلة.")),
            new Dictionary<string, string?> { ["شاي"] = "الخطوات:\n1. حط الفتلة." });

        Assert.Empty(plan);
    }

    [Fact]
    public void A_product_that_does_not_exist_is_not_created_and_a_blank_text_is_ignored()
    {
        var plan = VenueSeedPlanner.PlanPrepStepRefresh(
            Seed(("منتج غير موجود", "الخطوات:\n1. خطوة."), ("شاي", "   ")),
            new Dictionary<string, string?> { ["شاي"] = null });

        Assert.Empty(plan);
    }
}
