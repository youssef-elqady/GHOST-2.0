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
        // Sugar is a fixed 5 g a cup, on anything hot and on the iced tea and iced coffee (owner, 6 Dec 2026 01:50,
        // replacing his earlier tea-and-coffee boundary): no sweetness option, and nothing forced on sodas or syrups.
        var sugared = plan.NewRecipeLines.Where(l => l.Ingredient == "سكر أبيض").ToList();
        Assert.NotEmpty(sugared);
        Assert.All(sugared, l => Assert.Equal(5m, l.Quantity));
        Assert.All(sugared, l => Assert.True(IsHot(l.Product, plan.NewProducts) || IsIcedTeaOrCoffee(l.Product),
            $"{l.Product} carries sugar but is neither a hot drink nor an iced tea or iced coffee"));
        // Every hot drink carries it: 54 of them, the stopped espresso included.
        var hot = plan.NewProducts.Where(p => p.Category == "مشروبات ساخنة").Select(p => NameNormalizer.Fold(p.Name)).ToList();
        Assert.NotEmpty(hot);
        Assert.All(hot, h => Assert.Contains(sugared, l => NameNormalizer.Fold(l.Product) == h));
        // The file's recipes are the guide's weighed ones and load approved, so deduction starts from them.
        Assert.True(seed.RecipesApproved == true, "the shipped recipes load approved (owner, 6 Dec 2026 01:50)");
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
    /// The owner's sugar rule of 6 Dec 2026 01:50: 5 g on anything hot, plus the iced tea and the iced coffee he kept.
    /// Nothing on sodas, syrups or the cold fruit drinks.
    /// </summary>
    private static bool IsHot(string product, IReadOnlyList<SeedProduct> products)
        => products.Any(p => NameNormalizer.Fold(p.Name) == NameNormalizer.Fold(product) && p.Category == "مشروبات ساخنة");

    /// <summary>
    /// Desserts and snacks are bought ready (owner, 6 Dec 2026 02:14): cake and the like, sold by the piece, deducted
    /// through their own stock unit, with no recipe and no portion weight. اندومي is the one snack prepared at the
    /// counter, and it keeps its serving BOM (owner, 6 Dec 2026 01:50 and 02:13).
    /// </summary>
    private static bool IsReadyProduct(SeedProduct p)
        => p.Category is "حلويات" or "سناكس" && p.Name != "اندومي";

    private static bool IsIcedTeaOrCoffee(string product) =>
        product.Contains("آيس") &&
        (new[] { "كوفي", "نسكافيه", "موكا" }.Any(m => product.Contains(m)) || product.EndsWith("تي", StringComparison.Ordinal));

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

    /// <summary>
    /// Owner, 6 Dec 2026 01:50: no drink exists without a recipe, quantities and weight. A drink made on site carries
    /// its BOM; a packaged one (can or bottle) deducts one unit of its own SKU and must never carry a recipe line,
    /// because that would deduct the same unit twice.
    /// </summary>
    [Fact]
    public void Every_drink_carries_a_bom_or_is_a_packaged_product_that_deducts_itself_once()
    {
        var seed = VenueSeedPlanner.Parse(File.ReadAllText(SeedPath()));
        var plan = VenueSeedPlanner.Plan(seed, new HashSet<string>(), new HashSet<string>(),
            CategoryNames.Select(NameNormalizer.Fold).ToHashSet(), Array.Empty<(string, string)>());
        Assert.Empty(plan.Errors);
        var withLines = plan.NewRecipeLines.Select(l => NameNormalizer.Fold(l.Product)).ToHashSet();

        foreach (var p in plan.NewProducts)
        {
            var key = NameNormalizer.Fold(p.Name);
            if (p.Unit is "كانز" or "زجاجة" || IsReadyProduct(p))
            {
                Assert.True(p.TrackStock == true, $"{p.Name}: a ready product deducts its own unit, so it must be stock-tracked");
                Assert.DoesNotContain(key, withLines);
                continue;
            }
            Assert.True(withLines.Contains(key), $"{p.Name}: a drink with no recipe deducts nothing");
        }
    }

    /// <summary>
    /// Every item a drink consumes is in its BOM (owner, 6 Dec 2026 01:50: from packaging to serving). A hot drink
    /// served in the venue's own cup still takes a napkin; one served in a paper cup takes the cup, its lid and a
    /// spoon; a cold drink takes the cold cup, its lid and a straw; اندومي takes the noodle pack itself.
    /// </summary>
    [Fact]
    public void Every_drink_carries_the_serving_items_it_consumes()
    {
        var seed = VenueSeedPlanner.Parse(File.ReadAllText(SeedPath()));
        var plan = VenueSeedPlanner.Plan(seed, new HashSet<string>(), new HashSet<string>(),
            CategoryNames.Select(NameNormalizer.Fold).ToHashSet(), Array.Empty<(string, string)>());
        Assert.Empty(plan.Errors);
        var lines = plan.NewRecipeLines.GroupBy(l => NameNormalizer.Fold(l.Product))
            .ToDictionary(g => g.Key, g => g.Select(l => NameNormalizer.Fold(l.Ingredient)).ToHashSet());
        bool Has(string product, string material) => lines.TryGetValue(NameNormalizer.Fold(product), out var set) && set.Contains(NameNormalizer.Fold(material));

        var coldCategories = new[] { "فريش", "سموزي", "موهيتو", "ميلك شيك", "مشروبات باردة" };
        foreach (var p in plan.NewProducts.Where(p => p.Unit is not ("كانز" or "زجاجة") && !IsReadyProduct(p)))
        {
            Assert.True(Has(p.Name, "منديل"), $"{p.Name}: every drink is served with a napkin");
            // Espresso single/double stay stopped until the venue has a machine (owner, 6 Dec 2026): they are not
            // served at all, so they carry no serving item.
            var stopped = p.Name.StartsWith("إسبريسو", StringComparison.Ordinal);
            if (p.Category == "مشروبات ساخنة" && !stopped && !p.Name.StartsWith("قهوة", StringComparison.Ordinal))
            {
                Assert.True(Has(p.Name, "كوب كرتون وسط"), $"{p.Name}: a hot drink in a paper cup carries the cup");
                Assert.True(Has(p.Name, "غطاء كوب"), $"{p.Name}: a hot drink in a paper cup carries its lid");
                // The guide's serving line puts a spoon with tea, Nescafé, coffee mix, sahlab and hot cider; hot
                // chocolate and the "hot <flavour>" family are served with the lid and the napkin only.
                if (new[] { "شاي", "نسكافيه", "كوفي", "سحلب", "سيدر" }.Any(m => p.Name.Contains(m, StringComparison.Ordinal)))
                    Assert.True(Has(p.Name, "معلقة"), $"{p.Name}: a hot drink stirred at the counter carries a spoon");
            }
            if (coldCategories.Contains(p.Category))
            {
                Assert.True(Has(p.Name, "كوب بلاستيك بارد"), $"{p.Name}: a cold drink carries the cold cup");
                Assert.True(Has(p.Name, "غطاء كوب"), $"{p.Name}: a cold drink carries its lid");
                Assert.True(Has(p.Name, "شاليمو"), $"{p.Name}: a cold drink carries a straw");
            }
        }
        // اندومي: the pack is its own tracked unit, deducted once through stock; the BOM carries only what the counter
        // hands over with it, and no separate spice sachet (owner, 6 Dec 2026 02:13: the spices are inside the pack).
        Assert.True(Has("اندومي", "علبة بلاستيك اندومي") && Has("اندومي", "معلقة") && Has("اندومي", "منديل"));
        Assert.False(Has("اندومي", "توابل اندومي"), "the spice sachet is inside the pack: nothing extra is deducted");
    }

    /// <summary>
    /// Owner, 6 Dec 2026 02:21 and 03:10: every mojito pours one whole can of سفن أب, so the gas is the same in all of
    /// them and the flavour comes from the syrup. The two he named: تروبيكال موهيتو takes سيرب باشن 15 مل and
    /// GHOST موهيتو takes سيرب بلو 20 مل. كلاسيك موهيتو stays lemon and mint with no syrup.
    /// </summary>
    [Fact]
    public void Every_mojito_pours_one_can_and_its_flavour_comes_from_the_syrup()
    {
        var seed = VenueSeedPlanner.Parse(File.ReadAllText(SeedPath()));
        var plan = VenueSeedPlanner.Plan(seed, new HashSet<string>(), new HashSet<string>(),
            CategoryNames.Select(NameNormalizer.Fold).ToHashSet(), Array.Empty<(string, string)>());
        Assert.Empty(plan.Errors);

        var mojitos = plan.NewProducts.Where(p => p.Category == "موهيتو").ToList();
        Assert.Equal(18, mojitos.Count);

        var byProduct = plan.NewRecipeLines.GroupBy(l => NameNormalizer.Fold(l.Product))
            .ToDictionary(g => g.Key, g => g.ToList());
        List<SeedRecipeLine> LinesOf(string name) =>
            byProduct.TryGetValue(NameNormalizer.Fold(name), out var list) ? list : [];
        bool IsSyrup(string ingredient) =>
            ingredient.Contains("سيرب", StringComparison.Ordinal) || ingredient.Contains("شراب", StringComparison.Ordinal);

        foreach (var mojito in mojitos)
        {
            var lines = LinesOf(mojito.Name);
            var cans = lines.Where(l => NameNormalizer.Fold(l.Ingredient) == NameNormalizer.Fold("سفن أب")).ToList();
            Assert.True(cans.Count == 1, $"{mojito.Name}: one line of سفن أب, found {cans.Count}");
            Assert.Equal(1m, cans[0].Quantity);
            // صودا ووتر is a sellable product on its own; it is not what makes a mojito fizzy (owner, 6 Dec 2026 02:21).
            Assert.DoesNotContain(lines, l => NameNormalizer.Fold(l.Ingredient) == NameNormalizer.Fold("صودا ووتر"));

            if (mojito.Name == "كلاسيك موهيتو")
            {
                Assert.DoesNotContain(lines, l => IsSyrup(l.Ingredient));
                continue;
            }
            Assert.Contains(lines, l => IsSyrup(l.Ingredient));
        }

        // The two pours he chose himself, by name and by quantity.
        var tropical = LinesOf("تروبيكال موهيتو");
        Assert.Contains(tropical, l => NameNormalizer.Fold(l.Ingredient) == NameNormalizer.Fold("سيرب باشن") && l.Quantity == 15m);
        var ghost = LinesOf("GHOST موهيتو");
        Assert.Contains(ghost, l => NameNormalizer.Fold(l.Ingredient) == NameNormalizer.Fold("سيرب بلو") && l.Quantity == 20m);
    }

    [Fact]
    public void A_product_without_a_price_cannot_be_sold_until_the_admin_prices_it()
    {
        var pending = Product.CreatePendingPricing("قهوة تركي سادة", null, "مشروبات ساخنة", "كوب", Guid.NewGuid());
        Assert.False(pending.IsSellable);
    }
}
