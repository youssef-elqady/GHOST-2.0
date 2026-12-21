using System.Text.Json;
using GHOST.Domain.Common;

namespace GHOST.Application.Seeding;

public sealed record SeedDevice(string Name, string Category, decimal? SingleRate, decimal? MultiRate);
public sealed record SeedIngredient(string Name, string Unit);
public sealed record SeedProduct(string Name, string Category, string? Unit, decimal? Price, bool? TrackStock, string? PrepSteps = null);
public sealed record SeedRecipeLine(string Product, string Ingredient, decimal Quantity);
/// <summary>A Staff account the venue starts with. No password is ever in the file: the account is created with a random password nobody knows, and the admin sets the real one from the users screen.</summary>
public sealed record SeedStaff(string UserName, string FullName, string? WelcomeName);

/// <summary>The venue's starting data. It is a reviewed data file, never code: every price in it was chosen by the owner.</summary>
public sealed record VenueSeed(
    int Version,
    List<SeedDevice>? Devices,
    List<SeedIngredient>? Ingredients,
    List<SeedProduct>? Products,
    List<SeedRecipeLine>? Recipes,
    List<SeedStaff>? Staff = null,
    /// <summary>
    /// Categories the venue starts with even when no product in this file uses them yet (ميكسات: the admin fills it
    /// himself with mixes he builds from the catalog, the owner's plan of 3 Dec 2026 23:26).
    /// </summary>
    List<string>? Categories = null,
    /// <summary>
    /// True when the recipes in this file are the venue's weighed, approved ones (owner, 6 Dec 2026 01:50: the final
    /// operating guide's quantities and prep method are approved as loaded, so deduction starts from them). False or
    /// absent keeps the older behaviour: a recipe with lines loads as a draft and deducts nothing until approved.
    /// </summary>
    bool? RecipesApproved = null);

/// <summary>One product whose stored preparation text differs from the file. Only the text changes.</summary>
public sealed record PrepStepRefresh(string Name, string Text);

public sealed record SeedPlan(
    IReadOnlyList<SeedDevice> NewDevices,
    IReadOnlyList<SeedIngredient> NewIngredients,
    IReadOnlyList<SeedProduct> NewProducts,
    IReadOnlyList<SeedRecipeLine> NewRecipeLines,
    IReadOnlyList<string> Skipped,
    IReadOnlyList<string> Errors,
    IReadOnlyList<string>? NewCategories = null,
    IReadOnlyList<SeedStaff>? NewStaff = null,
    IReadOnlyList<SeedStaff>? WelcomeNameFills = null)
{
    public bool IsEmpty => NewDevices.Count + NewIngredients.Count + NewProducts.Count + NewRecipeLines.Count + (NewStaff?.Count ?? 0) + (WelcomeNameFills?.Count ?? 0) == 0;
}

/// <summary>
/// Works out what a seed file would add to a database, without touching it. Matching is by folded name (spacing and Arabic letter
/// variants ignored), so running the seed twice adds nothing the second time and never overwrites an existing price or rate.
/// Any error in the file stops the whole run.
/// </summary>
public static class VenueSeedPlanner
{
    public const int SupportedVersion = 1;
    public const int MaxQuantityDecimals = 3;
    public const int MaxUserNameLength = 64;
    public const int MaxFullNameLength = 128;
    public const int MaxWelcomeNameLength = 60;

    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    public static VenueSeed Parse(string json)
        => JsonSerializer.Deserialize<VenueSeed>(json, Json) ?? throw new JsonException("The seed file is empty.");

    /// <summary>
    /// The preparation texts that differ from what the database holds. Used by --refresh-prep-steps so an existing venue
    /// gets the detailed drink-card steps without a fresh seed; a product that is not in the database is never created here.
    /// </summary>
    public static IReadOnlyList<PrepStepRefresh> PlanPrepStepRefresh(VenueSeed seed, IReadOnlyDictionary<string, string?> existingByName)
    {
        // Names are compared the same way the rest of the seed compares them (spacing and Arabic letter variants folded),
        // so a caller may pass the database's own spelling.
        var existing = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var (name, text) in existingByName) existing[NameNormalizer.Fold(name)] = text;
        var refresh = new List<PrepStepRefresh>();
        foreach (var p in seed.Products ?? [])
        {
            var text = p.PrepSteps?.Trim();
            if (string.IsNullOrEmpty(text)) continue;
            var key = NameNormalizer.Fold(p.Name);
            if (key.Length == 0) continue;
            // Assigned before it is tested, so removing the test below still compiles and the mutant can be judged.
            var present = existing.TryGetValue(key, out var current);
            if (!present) continue;
            if (string.Equals((current ?? string.Empty).Trim(), text, StringComparison.Ordinal)) continue;
            refresh.Add(new PrepStepRefresh(p.Name.Trim(), text));
        }
        return refresh;
    }

    /// <summary>A name the database holds more than once under the same folded name (DEF-1).</summary>
    public sealed record DuplicateName(string Name, int Rows);

    /// <summary>
    /// The names the database already holds twice under the same folded name. The seed refuses to run on such a database
    /// instead of throwing on its own lookup (DEF-1, 21 Dec 2026), and it never merges, renames or deletes anything: the
    /// report is the whole of its answer, and resolving the rows is the owner's decision.
    /// </summary>
    public static IReadOnlyList<DuplicateName> FindDuplicateNames(IEnumerable<string> names)
        => names
            .GroupBy(NameNormalizer.Fold)
            .Where(group => group.Key.Length > 0 && group.Count() > 1)
            .Select(group => new DuplicateName(group.First().Trim(), group.Count()))
            .OrderBy(duplicate => duplicate.Name, StringComparer.Ordinal)
            .ToList();

    public static SeedPlan Plan(
        VenueSeed seed,
        IReadOnlySet<string> existingDeviceNames,
        IReadOnlySet<string> existingProductNames,
        IReadOnlySet<string> categoryNames,
        IReadOnlyCollection<(string Product, string Ingredient)> existingRecipeLines,
        IReadOnlyDictionary<string, string?>? existingStaff = null)
    {
        var errors = new List<string>();
        var skipped = new List<string>();
        if (seed.Version != SupportedVersion)
            errors.Add($"Seed file version {seed.Version} is not supported (expected {SupportedVersion}).");

        static string F(string? s) => NameNormalizer.Fold(s);
        static bool Money(decimal v) => v >= 0 && decimal.Round(v, 2) == v;

        var devices = new List<SeedDevice>();
        var deviceKeys = new HashSet<string>(existingDeviceNames);
        foreach (var d in seed.Devices ?? [])
        {
            var key = F(d.Name);
            if (key.Length == 0 || F(d.Category).Length == 0) { errors.Add($"Device needs a name and a category: '{d.Name}'."); continue; }
            if (d.SingleRate is { } s && !Money(s)) errors.Add($"Device '{d.Name}': Single rate must be zero or more with at most two decimals.");
            if (d.MultiRate is { } m && !Money(m)) errors.Add($"Device '{d.Name}': Multi rate must be zero or more with at most two decimals.");
            if (existingDeviceNames.Contains(key)) { skipped.Add($"device exists: {d.Name}"); continue; }
            if (!deviceKeys.Add(key)) { errors.Add($"Device listed twice: '{d.Name}'."); continue; }
            devices.Add(d);
        }

        var ingredients = new List<SeedIngredient>();
        var ingredientKeys = new HashSet<string>();
        foreach (var i in seed.Ingredients ?? [])
        {
            var key = F(i.Name);
            if (key.Length == 0 || F(i.Unit).Length == 0) { errors.Add($"Ingredient needs a name and a unit: '{i.Name}'."); continue; }
            if (!ingredientKeys.Add(key)) { errors.Add($"Ingredient listed twice: '{i.Name}'."); continue; }
            if (existingProductNames.Contains(key)) { skipped.Add($"name already used by a product or ingredient: {i.Name}"); continue; }
            ingredients.Add(i);
        }

        // A product may name a category the database does not have yet: the seed creates it, in the order it first
        // appears, instead of refusing every product in it (the three bottle categories, 3 Dec 2026).
        var newCategories = new List<string>();
        var categoryKeys = new HashSet<string>(categoryNames);
        // A category listed on its own (ميكسات) exists before any product uses it.
        foreach (var c in seed.Categories ?? [])
        {
            var name = (c ?? string.Empty).Trim();
            if (name.Length == 0 || name.Length > 60) { errors.Add($"Category name is empty or too long: '{c}'."); continue; }
            if (categoryKeys.Add(F(name))) newCategories.Add(name);
        }
        var products = new List<SeedProduct>();
        var productKeys = new HashSet<string>();
        foreach (var p in seed.Products ?? [])
        {
            var key = F(p.Name);
            if (key.Length == 0) { errors.Add("A product has no name."); continue; }
            if (F(p.Category).Length == 0) { errors.Add($"Product '{p.Name}': category is required."); continue; }
            if (!categoryKeys.Contains(F(p.Category)))
            {
                categoryKeys.Add(F(p.Category));
                newCategories.Add(p.Category.Trim());
            }
            if (p.PrepSteps is { Length: > 4000 }) { errors.Add($"Product '{p.Name}': preparation steps are longer than 4000 characters."); continue; }
            if (p.Price is { } price && (price <= 0 || !Money(price))) errors.Add($"Product '{p.Name}': price must be above zero with at most two decimals, or left out (then it waits for pricing).");
            if (!productKeys.Add(key) || ingredientKeys.Contains(key)) { errors.Add($"Product name listed twice: '{p.Name}'."); continue; }
            if (existingProductNames.Contains(key)) { skipped.Add($"product exists: {p.Name}"); continue; }
            products.Add(p);
        }

        var recipeLines = new List<SeedRecipeLine>();
        var knownProducts = new HashSet<string>(existingProductNames);
        foreach (var p in products) knownProducts.Add(F(p.Name));
        // A recipe line may point at a plain ingredient, or at a product that is sold on its own (a can of soda
        // poured into a drink keeps one stock row), so products added in this same run count as known ingredients.
        var knownIngredients = new HashSet<string>(existingProductNames);
        foreach (var i in ingredients) knownIngredients.Add(F(i.Name));
        foreach (var p in products) knownIngredients.Add(F(p.Name));
        var existingLines = existingRecipeLines.Select(l => (F(l.Product), F(l.Ingredient))).ToHashSet();
        var lineKeys = new HashSet<(string, string)>();
        foreach (var r in seed.Recipes ?? [])
        {
            var pk = F(r.Product); var ik = F(r.Ingredient);
            if (!knownProducts.Contains(pk)) { errors.Add($"Recipe: product '{r.Product}' is not in the data or the database."); continue; }
            if (!knownIngredients.Contains(ik)) { errors.Add($"Recipe '{r.Product}': ingredient '{r.Ingredient}' is not in the data or the database."); continue; }
            if (r.Quantity <= 0 || decimal.Round(r.Quantity, MaxQuantityDecimals) != r.Quantity) { errors.Add($"Recipe '{r.Product}' / '{r.Ingredient}': quantity must be above zero with at most three decimals."); continue; }
            if (!lineKeys.Add((pk, ik))) { errors.Add($"Recipe line listed twice: '{r.Product}' / '{r.Ingredient}'."); continue; }
            if (existingLines.Contains((pk, ik))) { skipped.Add($"recipe line exists: {r.Product} / {r.Ingredient}"); continue; }
            // A recipe is only added for a product that is new in this run: an existing drink's recipe is the owner's, never overwritten.
            if (!products.Any(p => F(p.Name) == pk)) { skipped.Add($"recipe not added, product already exists: {r.Product}"); continue; }
            recipeLines.Add(r);
        }

        // Staff: a new user name is created. An existing one is never changed, except an EMPTY welcome name is filled in.
        var newStaff = new List<SeedStaff>();
        var fills = new List<SeedStaff>();
        var staffKeys = new HashSet<string>();
        foreach (var s in seed.Staff ?? [])
        {
            var userName = (s.UserName ?? string.Empty).Trim();
            var fullName = (s.FullName ?? string.Empty).Trim();
            var welcome = string.IsNullOrWhiteSpace(s.WelcomeName) ? null : s.WelcomeName.Trim();
            if (userName.Length == 0 || userName.Length > MaxUserNameLength || fullName.Length == 0 || fullName.Length > MaxFullNameLength) { errors.Add($"Staff needs a user name (up to {MaxUserNameLength}) and a full name (up to {MaxFullNameLength}): '{s.UserName}'."); continue; }
            if (welcome is { Length: > MaxWelcomeNameLength }) { errors.Add($"Staff '{userName}': welcome name is longer than {MaxWelcomeNameLength} characters."); continue; }
            var key = userName.ToUpperInvariant();
            if (!staffKeys.Add(key)) { errors.Add($"Staff user name listed twice: '{userName}'."); continue; }
            var clean = new SeedStaff(userName, fullName, welcome);
            if (existingStaff is not null && existingStaff.TryGetValue(key, out var currentWelcome))
            {
                if (string.IsNullOrWhiteSpace(currentWelcome) && welcome is not null) fills.Add(clean);
                else skipped.Add($"staff exists: {userName}");
                continue;
            }
            newStaff.Add(clean);
        }

        return new SeedPlan(devices, ingredients, products, recipeLines, skipped, errors, newCategories, newStaff, fills);
    }
}
