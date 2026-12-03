using GHOST.Application.Seeding;
using GHOST.Domain.Common;
using Xunit;

namespace GHOST.Tests.Seeding;

public sealed class VenueSeedPlannerTests
{
    private static readonly HashSet<string> Cats = new() { NameNormalizer.Fold("سناكس"), NameNormalizer.Fold("فريش") };
    private static HashSet<string> Names(params string[] n) => n.Select(NameNormalizer.Fold).ToHashSet();
    private static SeedPlan Run(VenueSeed s, HashSet<string>? devices = null, HashSet<string>? products = null, (string, string)[]? lines = null)
        => VenueSeedPlanner.Plan(s, devices ?? new(), products ?? new(), Cats, lines ?? []);

    private static VenueSeed Seed(List<SeedDevice>? d = null, List<SeedIngredient>? i = null, List<SeedProduct>? p = null, List<SeedRecipeLine>? r = null) => new(1, d, i, p, r);

    [Fact]
    public void An_empty_seed_plans_nothing()
    {
        var plan = Run(Seed());
        Assert.True(plan.IsEmpty);
        Assert.Empty(plan.Errors);
    }

    [Fact]
    public void A_category_listed_on_its_own_exists_before_any_product_uses_it()
    {
        // ميكسات: the owner's plan of 3 Dec 23:26 wants the category ready for the mixes he builds himself.
        var seed = new VenueSeed(1, null, null, null, null, null, ["ميكسات"]);

        var plan = Run(seed);

        Assert.Equal(["ميكسات"], plan.NewCategories!);
        Assert.Empty(plan.Errors);
    }

    [Fact]
    public void A_listed_category_the_database_already_has_is_not_added_again()
    {
        var seed = new VenueSeed(1, null, null, null, null, null, ["سناكس", "  "]);

        var plan = Run(seed);

        Assert.Empty(plan.NewCategories!);
        Assert.Single(plan.Errors);
    }

    [Fact]
    public void Parses_json_case_insensitively_with_comments()
    {
        var json = "{ \"version\": 1, // c\n  \"devices\": [ { \"name\": \"PS5\", \"category\": \"عادي\", \"singleRate\": 40 } ] }";
        var seed = VenueSeedPlanner.Parse(json);
        var plan = Run(seed);
        Assert.Single(plan.NewDevices);
        Assert.Equal(40m, plan.NewDevices[0].SingleRate);
    }

    [Fact]
    public void Running_again_adds_nothing_and_matches_arabic_letter_variants()
    {
        var seed = Seed(d: [new("PS 5", "عادي", 40, 60)], p: [new("اوريو", "سناكس", null, 10, null)]);
        var first = Run(seed);
        Assert.Single(first.NewDevices);
        Assert.Single(first.NewProducts);
        var second = Run(seed, Names("ps 5"), Names("أوريو"));
        Assert.True(second.IsEmpty);
        Assert.Equal(2, second.Skipped.Count);
    }

    [Fact]
    public void A_product_without_a_price_is_planned_unpriced_and_a_zero_or_odd_price_is_an_error()
    {
        Assert.Null(Run(Seed(p: [new("مانجو", "فريش", "كوب", null, null)])).NewProducts[0].Price);
        Assert.NotEmpty(Run(Seed(p: [new("مانجو", "فريش", null, 0m, null)])).Errors);
        Assert.NotEmpty(Run(Seed(p: [new("مانجو", "فريش", null, 10.555m, null)])).Errors);
    }

    [Fact]
    public void Unknown_category_duplicates_and_bad_recipe_quantities_stop_the_run()
    {
        // An unknown category is no longer an error: the seed creates it (3 Dec 2026). A missing one still is.
        var unknownCategory = Run(Seed(p: [new("x", "غير موجود", null, 5, null)]));
        Assert.Empty(unknownCategory.Errors);
        Assert.Equal(["غير موجود"], unknownCategory.NewCategories);
        Assert.NotEmpty(Run(Seed(p: [new("x", " ", null, 5, null)])).Errors);
        Assert.NotEmpty(Run(Seed(p: [new("x", "فريش", null, 5, null), new("X", "فريش", null, 6, null)])).Errors);
        var recipe = Seed(i: [new("سكر", "kg")], p: [new("شاي", "فريش", null, 5, null)]);
        Assert.Empty(Run(recipe with { Recipes = [new("شاي", "سكر", 0.015m)] }).Errors);
        Assert.NotEmpty(Run(recipe with { Recipes = [new("شاي", "سكر", 0m)] }).Errors);
        Assert.NotEmpty(Run(recipe with { Recipes = [new("شاي", "سكر", 0.0001m)] }).Errors);
        Assert.NotEmpty(Run(recipe with { Recipes = [new("شاي", "ملح", 1m)] }).Errors);
        Assert.NotEmpty(Run(recipe with { Recipes = [new("شاي", "سكر", 1m), new("شاي", "سكر", 2m)] }).Errors);
    }

    [Fact]
    public void A_recipe_is_never_added_to_a_product_that_already_exists()
    {
        var seed = Seed(i: [new("سكر", "kg")], p: [new("شاي", "فريش", null, 5, null)], r: [new("شاي", "سكر", 1m)]);
        var plan = Run(seed, products: Names("شاي"));
        Assert.Empty(plan.NewRecipeLines);
        Assert.Empty(plan.Errors);
    }

    [Fact]
    public void An_unsupported_version_is_an_error()
        => Assert.NotEmpty(Run(new VenueSeed(2, null, null, null, null)).Errors);

    [Fact]
    public void Negative_or_odd_device_rates_are_errors()
    {
        Assert.NotEmpty(Run(Seed(d: [new("PS5", "عادي", -1, null)])).Errors);
        Assert.NotEmpty(Run(Seed(d: [new("PS5", "عادي", 10.001m, null)])).Errors);
    }
}
