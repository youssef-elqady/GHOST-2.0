using System.Text.Json;
using GHOST.Application.Seeding;
using GHOST.Domain.Common;
using GHOST.Domain.Entities;

namespace GHOST.Tests.Seeding;

/// <summary>
/// The file the installer ships (deploy/seed/venue-seed.json) is the venue's starting data. It must plan clean:
/// the owner's 197 products with no price, the default devices with no rates, and the two staff accounts.
/// Nothing here invents a price: an unpriced product is created "waiting for pricing" and cannot be sold.
/// Nothing here invents stock or cost either: every unit that enters stock comes through the intake flow with its
/// quantity and its real cost (owner, 6 Dec 2026: never assume stock, opening balances are his).
/// </summary>
public sealed class ShippedSeedFileTests
{
    private static string SeedPath()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "deploy", "seed")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return Path.Combine(dir!.FullName, "deploy", "seed", "venue-seed.json");
    }

    private static readonly string[] CategoryNames =
    [
        "فريش", "سموزي", "موهيتو", "ميلك شيك", "مشروبات باردة",
        "مشروبات ساخنة", "مشروبات جاهزة", "حلويات", "سناكس", "إضافات",
        "مشروبات غازية", "مشروبات الطاقة", "عصائر جاهزة"
    ];

    [Fact]
    public void The_shipped_file_plans_with_no_errors()
    {
        var path = SeedPath();
        Assert.True(File.Exists(path), $"missing seed file: {path}");

        var seed = VenueSeedPlanner.Parse(File.ReadAllText(path));
        var plan = VenueSeedPlanner.Plan(
            seed,
            new HashSet<string>(),
            new HashSet<string>(),
            CategoryNames.Select(NameNormalizer.Fold).ToHashSet(),
            Array.Empty<(string, string)>());

        Assert.Empty(plan.Errors);
        // 197 menu products from the owner's menu + اندومي + طاجن نوتيلا + the seven drinks his catalog had but the menu did not (3 Dec 2026).
        Assert.Equal(208, plan.NewProducts.Count);
        Assert.Equal(10, plan.NewDevices.Count);
        Assert.Equal(2, plan.NewStaff?.Count ?? 0);
        // No price and no hourly rate anywhere: the owner sets both himself.
        Assert.All(plan.NewProducts, p => Assert.Null(p.Price));
        Assert.All(plan.NewDevices, d => Assert.Null(d.SingleRate));
        Assert.All(plan.NewDevices, d => Assert.Null(d.MultiRate));
        Assert.Contains(plan.NewProducts, p => p.Name == "قهوة تركي سادة" && p.Category == "مشروبات ساخنة");
        Assert.Contains(plan.NewProducts, p => p.Name == "اندومي" && p.Category == "سناكس");
        Assert.Contains(plan.NewProducts, p => p.Name == "طاجن نوتيلا" && p.Category == "حلويات");
        // Recipes and ingredients ship as draft data: every line has a real quantity.
        Assert.True(plan.NewRecipeLines.Count > 1000, $"expected the full menu recipes, got {plan.NewRecipeLines.Count}");
        // Sugar is a fixed 5 g a cup and for tea and coffee only (owner, 6 Dec 2026). This replaces the older rule that
        // the seed carried no sugar at all: what is asserted now is the weight and the boundary, not the absence.
        var sugared = plan.NewRecipeLines.Where(l => l.Ingredient == "سكر أبيض").ToList();
        Assert.NotEmpty(sugared);
        Assert.All(sugared, l => Assert.Equal(5m, l.Quantity));
        Assert.All(sugared, l => Assert.True(IsTeaOrCoffee(l.Product), $"{l.Product} carries sugar but is neither tea nor coffee"));
        Assert.Contains(plan.NewProducts, p => !string.IsNullOrWhiteSpace(p.PrepSteps));
    }

    /// <summary>
    /// The seed never carries a stock balance or a cost. A number here would show as real stock value with no purchase
    /// behind it, and the owner's rule is that no stock is ever assumed: an opening balance is his to enter, with its
    /// cost, through the intake flow.
    /// </summary>
    [Fact]
    public void The_shipped_file_carries_no_stock_balance_and_no_cost()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(SeedPath()));
        string[] forbidden = ["stockQuantity", "stock", "openingStock", "avgCost", "cost", "unitCost", "minStock"];
        var offenders = new List<string>();
        foreach (var section in new[] { "products", "ingredients" })
        {
            if (!doc.RootElement.TryGetProperty(section, out var rows) || rows.ValueKind != JsonValueKind.Array) continue;
            foreach (var row in rows.EnumerateArray())
            {
                var name = row.TryGetProperty("name", out var n) ? n.GetString() : "?";
                foreach (var field in forbidden)
                    if (row.TryGetProperty(field, out _)) offenders.Add($"{section}/{name}: {field}");
            }
        }
        Assert.True(offenders.Count == 0, "the seed must not carry a stock balance or a cost: " + string.Join(", ", offenders));
    }

    /// <summary>
    /// Stock and cost cannot even be expressed by the shipped types, so a later edit cannot slip an illustrative
    /// balance back in without a decision.
    /// </summary>
    [Fact]
    public void The_seed_types_cannot_carry_a_stock_balance_or_a_cost()
    {
        foreach (var type in new[] { typeof(SeedProduct), typeof(SeedIngredient) })
        {
            // TrackStock is a yes/no flag, not a balance: it says a product is counted, never how much of it is there.
            var offenders = type.GetProperties()
                .Where(p => !p.Name.Equals("TrackStock", StringComparison.Ordinal))
                .Where(p => p.Name.Contains("Stock", StringComparison.OrdinalIgnoreCase)
                         || p.Name.Contains("Cost", StringComparison.OrdinalIgnoreCase)
                         || p.Name.Contains("Balance", StringComparison.OrdinalIgnoreCase))
                .Select(p => p.Name)
                .ToList();
            Assert.True(offenders.Count == 0, $"{type.Name} can express a stock balance or a cost: {string.Join(", ", offenders)}");
        }
    }

    /// <summary>
    /// The drinks the owner sugars (6 Dec 2026): tea, iced tea, coffee in its Turkish, French, Nescafé, espresso and
    /// mocha forms. Herbal infusions, hot lemon, hibiscus and hot cider are not tea or coffee and carry no sugar.
    /// </summary>
    private static bool IsTeaOrCoffee(string product) =>
        new[] { "شاي", "قهوة", "كوفي", "نسكافيه", "إسبريسو", "موكا" }.Any(m => product.Contains(m))
        || (product.Contains("آيس") && product.EndsWith("تي", StringComparison.Ordinal));

    /// <summary>
    /// The three bottle categories (غازية، طاقة، عصائر جاهزة) are new: the seed has to create them itself, otherwise
    /// every product in them is refused and every recipe pouring a can fails with it. This is the exact dry-run failure
    /// the owner hit on GHOST_DEV at 19:15.
    /// </summary>
    [Fact]
    public void Categories_that_do_not_exist_yet_are_created_by_the_seed_instead_of_failing()
    {
        var seed = VenueSeedPlanner.Parse(File.ReadAllText(SeedPath()));
        // Only the categories a database seeded before 3 Dec 2026 has.
        var existingOnly = new[] { "فريش", "سموزي", "موهيتو", "ميلك شيك", "مشروبات باردة", "مشروبات ساخنة", "مشروبات جاهزة", "حلويات", "سناكس", "إضافات" }
            .Select(NameNormalizer.Fold).ToHashSet();

        var plan = VenueSeedPlanner.Plan(seed, new HashSet<string>(), new HashSet<string>(), existingOnly, Array.Empty<(string, string)>());

        Assert.Empty(plan.Errors);
        Assert.Equal(208, plan.NewProducts.Count);
        Assert.Contains(plan.NewCategories, c => c == "مشروبات غازية");
        Assert.Contains(plan.NewCategories, c => c == "مشروبات الطاقة");
        Assert.Contains(plan.NewCategories, c => c == "عصائر جاهزة");
        // A can poured into a drink is a product in the same run, and its recipe line must resolve.
        Assert.Contains(plan.NewRecipeLines, l => l.Ingredient == "صودا ووتر");
        Assert.Contains(plan.NewRecipeLines, l => l.Ingredient == "سفن أب");
    }

    /// <summary>
    /// The owner's can rule (3 Dec 2026): a fizzy drink poured into a recipe is a whole can, never millilitres,
    /// and the can it pours is the same product row the shop sells on its own.
    /// </summary>
    [Fact]
    public void Every_fizzy_line_in_the_shipped_recipes_pours_exactly_one_whole_can()
    {
        var seed = VenueSeedPlanner.Parse(File.ReadAllText(SeedPath()));
        var plan = VenueSeedPlanner.Plan(
            seed, new HashSet<string>(), new HashSet<string>(),
            CategoryNames.Select(NameNormalizer.Fold).ToHashSet(), Array.Empty<(string, string)>());
        Assert.Empty(plan.Errors);

        var canNames = plan.NewProducts.Where(p => p.Unit == "كانز").Select(p => NameNormalizer.Fold(p.Name)).ToHashSet();
        var ingredientNames = plan.NewIngredients.Select(i => NameNormalizer.Fold(i.Name)).ToHashSet();
        var fizzyLines = plan.NewRecipeLines.Where(l => canNames.Contains(NameNormalizer.Fold(l.Ingredient))).ToList();

        Assert.NotEmpty(fizzyLines);
        Assert.All(fizzyLines, l => Assert.Equal(1m, l.Quantity));
        // The can a recipe pours is a sold product, never a separate ingredient row.
        Assert.All(fizzyLines, l => Assert.DoesNotContain(NameNormalizer.Fold(l.Ingredient), ingredientNames));
    }

    [Fact]
    public void A_product_without_a_price_cannot_be_sold_until_the_admin_prices_it()
    {
        var pending = Product.CreatePendingPricing("قهوة تركي سادة", null, "مشروبات ساخنة", "كوب", Guid.NewGuid());
        Assert.False(pending.IsSellable);
    }
}
