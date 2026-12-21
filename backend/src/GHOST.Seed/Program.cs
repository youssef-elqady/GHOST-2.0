using System.Data.Common;
using System.Text.Json;
using GHOST.Application.Seeding;
using GHOST.Domain.Common;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Infrastructure.Persistence;
using GHOST.Infrastructure.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

// GHOST.Seed: loads the venue's starting data (devices and rates, menu, ingredients, recipes) from a reviewed JSON file.
// Usage: GHOST.Seed <seed-file.json> [--apply] [--confirm-database <name>] [--refresh-prep-steps]
// Default is a dry run that changes nothing. Needs the schema (migrations) and the first Admin (bootstrap) to exist already.

const int Ok = 0, Failed = 1, Unsafe = 2, Invalid = 3, NotReady = 4;
var forbidden = new[] { "GHOST2", "GHOST_AUTH02_IT" };

var file = args.FirstOrDefault(a => !a.StartsWith("--", StringComparison.Ordinal));
var apply = args.Contains("--apply");
// Preparation text only: refreshes the drink cards' steps for products that already exist. Never a price, stock or recipe.
var refreshPrep = args.Contains("--refresh-prep-steps");
var confirmIdx = Array.IndexOf(args, "--confirm-database");
var confirmArg = confirmIdx >= 0 && confirmIdx + 1 < args.Length ? args[confirmIdx + 1] : null;

if (string.IsNullOrWhiteSpace(file) || !File.Exists(file))
{
    Console.Error.WriteLine("Usage: GHOST.Seed <seed-file.json> [--apply] [--confirm-database <name>] [--refresh-prep-steps]. Seed file not found. No changes were made.");
    return Unsafe;
}
var connectionString = Environment.GetEnvironmentVariable("GHOST_CONNECTION_STRING");
if (string.IsNullOrWhiteSpace(connectionString))
{
    Console.Error.WriteLine("Set GHOST_CONNECTION_STRING to the intended SQL Server database. No changes were made.");
    return Unsafe;
}
SqlConnectionStringBuilder sql;
try { sql = new SqlConnectionStringBuilder(connectionString); }
catch { Console.Error.WriteLine("GHOST_CONNECTION_STRING is not valid. No changes were made."); return Unsafe; }
var database = sql.InitialCatalog;
if (string.IsNullOrWhiteSpace(database))
{
    Console.Error.WriteLine("The connection string must name its target database. No changes were made.");
    return Unsafe;
}
if (forbidden.Contains(database, StringComparer.OrdinalIgnoreCase))
{
    Console.Error.WriteLine($"Refusing to seed '{database}'. No changes were made.");
    return Unsafe;
}

VenueSeed seed;
try { seed = VenueSeedPlanner.Parse(await File.ReadAllTextAsync(file)); }
catch (Exception e) when (e is JsonException or InvalidOperationException)
{
    Console.Error.WriteLine($"The seed file could not be read: {e.Message}. No changes were made.");
    return Invalid;
}

try
{
Console.WriteLine($"GHOST seed. Target: {sql.DataSource} / {database}. File: {file}");
await using var db = new GHOSTDbContext(new DbContextOptionsBuilder<GHOSTDbContext>().UseSqlServer(connectionString).Options);

if ((await db.Database.GetPendingMigrationsAsync()).Any())
{
    Console.Error.WriteLine("The database schema is not up to date. Run the migrations first. No changes were made.");
    return NotReady;
}
var adminId = await (from u in db.Users
                     join ur in db.UserRoles on u.Id equals ur.UserId
                     join r in db.Roles on ur.RoleId equals r.Id
                     where r.Name == "Admin"
                     select (Guid?)u.Id).FirstOrDefaultAsync();
if (adminId is null)
{
    Console.Error.WriteLine("No Admin user exists. Run the bootstrap first. No changes were made.");
    return NotReady;
}

var devices = await db.Devices.ToListAsync();
var products = await db.Products.ToListAsync();

// One item, one row (DEF-1, 21 Dec 2026): a database that already holds the same name twice is reported and the run
// stops before anything is planned or written. The alternative was the duplicate-key exception this lookup used to throw.
var duplicateNames = VenueSeedPlanner.FindDuplicateNames(products.Select(p => p.Name));
if (duplicateNames.Count > 0)
{
    foreach (var duplicate in duplicateNames)
        Console.Error.WriteLine($"  duplicate name: '{duplicate.Name}' ({duplicate.Rows} rows)");
    Console.Error.WriteLine("The database already has product names that repeat. Two rows with the same name split one item's stock and price. Nothing was changed. Rename or disable the extra row in the products screen, then run the seed again.");
    return Invalid;
}

var categories = await db.ProductCategories.ToListAsync();
var lines = await db.RecipeLines.AsNoTracking().ToListAsync();
var byId = products.ToDictionary(p => p.Id);
var plan = VenueSeedPlanner.Plan(
    seed,
    devices.Select(d => NameNormalizer.Fold(d.Name)).ToHashSet(),
    products.Select(p => NameNormalizer.Fold(p.Name)).ToHashSet(),
    categories.Select(c => c.NormalizedName).ToHashSet(),
    lines.Where(l => byId.ContainsKey(l.ProductId) && byId.ContainsKey(l.IngredientId)).Select(l => (byId[l.ProductId].Name, byId[l.IngredientId].Name)).ToList(),
    await db.Users.AsNoTracking().Where(u => u.NormalizedUserName != null).ToDictionaryAsync(u => u.NormalizedUserName!, u => u.WelcomeName));

var prepRefresh = refreshPrep
    ? VenueSeedPlanner.PlanPrepStepRefresh(seed, products.ToDictionary(p => p.Name, p => (string?)p.PrepSteps))
    : [];
if (prepRefresh.Count > 0)
    Console.WriteLine($"Would refresh preparation steps: {prepRefresh.Count} products ({string.Join("، ", prepRefresh.Select(r => r.Name))}). Prices, stock and recipes are not touched.");

if (plan.NewCategories is { Count: > 0 })
    Console.WriteLine($"Would add categories: {string.Join("، ", plan.NewCategories)}");
Console.WriteLine($"Would add: {plan.NewDevices.Count} devices, {plan.NewIngredients.Count} ingredients, {plan.NewProducts.Count} products ({plan.NewProducts.Count(p => p.Price is null)} without a price: they wait for the admin to price them), {plan.NewRecipeLines.Count} recipe lines ({(seed.RecipesApproved == true ? "approved as loaded: they deduct from the first sale" : "as drafts: they deduct nothing until approved")}), {plan.NewStaff?.Count ?? 0} staff accounts, {plan.WelcomeNameFills?.Count ?? 0} empty welcome names to fill.");
foreach (var s in plan.Skipped) Console.WriteLine($"  skip: {s}");
if (plan.Errors.Count > 0)
{
    foreach (var e in plan.Errors) Console.Error.WriteLine($"  ERROR: {e}");
    Console.Error.WriteLine("The seed file has errors. Nothing was changed.");
    return Invalid;
}
if (!apply)
{
    Console.WriteLine("Dry run: nothing was changed. Add --apply to write.");
    return Ok;
}
if (plan.IsEmpty && prepRefresh.Count == 0)
{
    Console.WriteLine("Nothing to add. Nothing was changed.");
    return Ok;
}

if (confirmArg is not null)
{
    if (!string.Equals(confirmArg, database, StringComparison.OrdinalIgnoreCase))
    {
        Console.Error.WriteLine("--confirm-database does not match the target database. No changes were made.");
        return Unsafe;
    }
}
else
{
    if (Console.IsInputRedirected)
    {
        Console.Error.WriteLine("Applying needs an interactive terminal or --confirm-database <name>. No changes were made.");
        return Unsafe;
    }
    Console.Write($"Type exactly: SEED {database}  > ");
    if (!string.Equals((Console.ReadLine() ?? string.Empty).Trim(), $"SEED {database}", StringComparison.Ordinal))
    {
        Console.WriteLine("Confirmation not given. No changes were made.");
        return Unsafe;
    }
}

try
{
    await using var tx = await db.Database.BeginTransactionAsync();
    var admin = adminId.Value;

    foreach (var d in plan.NewDevices)
    {
        var device = new Device(d.Name, d.Category);
        if (d.SingleRate is { } s) device.SetRate(PlayType.Single, s);
        if (d.MultiRate is { } m) device.SetRate(PlayType.Multi, m);
        db.Devices.Add(device);
    }

    var created = new Dictionary<string, Product>();
    foreach (var i in plan.NewIngredients)
    {
        var p = Product.CreateIngredient(i.Name, i.Unit, admin);
        created[NameNormalizer.Fold(i.Name)] = p;
        db.Products.Add(p);
    }
    var tileNames = categories.ToDictionary(c => c.NormalizedName, c => c.Name);
    // Categories the file names but the database does not have yet: created here, before their products, so the
    // owner's new sections (الغازية، الطاقة، العصائر الجاهزة) arrive with their items in one run.
    var nextSort = categories.Count == 0 ? 1 : categories.Max(c => c.SortOrder) + 1;
    foreach (var name in plan.NewCategories ?? [])
    {
        var category = ProductCategory.Create(name, null, nextSort++);
        db.ProductCategories.Add(category);
        tileNames[NameNormalizer.Fold(name)] = category.Name;
    }
    foreach (var s in plan.NewProducts)
    {
        var category = tileNames[NameNormalizer.Fold(s.Category)];
        var unit = string.IsNullOrWhiteSpace(s.Unit) ? "piece" : s.Unit!;
        // Drinks are made on site: not stock-tracked unless the file says so, so a sale is never refused for an empty count.
        var track = s.TrackStock ?? false;
        var p = s.Price is { } price
            ? Product.CreateActive(s.Name, null, null, category, unit, price, admin, trackStock: track)
            : Product.CreatePendingPricing(s.Name, null, category, unit, admin, track);
        if (!string.IsNullOrWhiteSpace(s.PrepSteps)) p.SetPrepSteps(s.PrepSteps);
        created[NameNormalizer.Fold(s.Name)] = p;
        db.Products.Add(p);
    }
    var all = products.ToDictionary(p => NameNormalizer.Fold(p.Name));
    foreach (var (k, v) in created) all[k] = v;
    foreach (var r in plan.NewRecipeLines)
        db.RecipeLines.Add(RecipeLine.Create(all[NameNormalizer.Fold(r.Product)].Id, all[NameNormalizer.Fold(r.Ingredient)].Id, r.Quantity));
    // Owner, 6 Dec 2026 01:50: the recipes in the shipped file are the final operating guide's weighed quantities and
    // prep method, approved as loaded, so deduction starts from these numbers. A file that does not say so keeps the
    // earlier behaviour (6 Dec 2026 00:12): a recipe with lines loads as a draft and deducts nothing until approved.
    foreach (var name in plan.NewRecipeLines.Select(r => r.Product).DistinctBy(NameNormalizer.Fold))
    {
        var product = all[NameNormalizer.Fold(name)];
        product.MarkRecipeDraft();
        if (seed.RecipesApproved == true) product.ApproveRecipe(admin);
    }

    // Staff accounts: created with a random password nobody sees (it is not printed, logged or stored anywhere else). They cannot be
    // used until the admin sets a real password from the users screen, which also forces a change at first login.
    if ((plan.NewStaff?.Count ?? 0) > 0)
    {
        var staffRoleId = await db.Roles.Where(r => r.Name == "Staff").Select(r => (Guid?)r.Id).FirstOrDefaultAsync();
        if (staffRoleId is null) throw new InvalidOperationException("The Staff role does not exist. Run the bootstrap first.");
        var hasher = new PasswordHasher<ApplicationUser>();
        foreach (var s in plan.NewStaff!)
        {
            var user = new ApplicationUser
            {
                UserName = s.UserName,
                NormalizedUserName = s.UserName.ToUpperInvariant(),
                FullName = s.FullName,
                WelcomeName = s.WelcomeName,
                IsActive = true,
                MustChangePassword = true,
                CreatedByAdminId = admin,
            };
            user.PasswordHash = hasher.HashPassword(user, Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32)) + "aA1!");
            db.Users.Add(user);
            db.UserRoles.Add(new IdentityUserRole<Guid> { UserId = user.Id, RoleId = staffRoleId.Value });
            db.AuditLogs.Add(AuditLog.Create("System", null, "User.StaffCreated", "User", user.Id.ToString("D"), null,
                JsonSerializer.Serialize(new { user.UserName, user.FullName, Role = "Staff", user.MustChangePassword, source = "seed" })));
        }
    }
    foreach (var r in prepRefresh)
    {
        var key = NameNormalizer.Fold(r.Name);
        var product = products.FirstOrDefault(p => NameNormalizer.Fold(p.Name) == key);
        if (product is null) continue;
        product.SetPrepSteps(r.Text);
    }
    foreach (var f in plan.WelcomeNameFills ?? [])
    {
        var user = await db.Users.FirstAsync(u => u.NormalizedUserName == f.UserName.ToUpperInvariant());
        user.WelcomeName = f.WelcomeName;
    }

    db.AuditLogs.Add(AuditLog.Create("System", null, "System.Seeded", "Seed", null, null,
        JsonSerializer.Serialize(new { file = Path.GetFileName(file), devices = plan.NewDevices.Count, ingredients = plan.NewIngredients.Count, products = plan.NewProducts.Count, recipeLines = plan.NewRecipeLines.Count, staff = plan.NewStaff?.Count ?? 0, welcomeFills = plan.WelcomeNameFills?.Count ?? 0 })));
    await db.SaveChangesAsync();
    await tx.CommitAsync();
    Console.WriteLine("Seed applied in one transaction.");
    return Ok;
}
catch (Exception e)
{
    Console.Error.WriteLine($"Seed failed and was rolled back: {e.Message}");
    return Failed;
}
}
catch (DbException e)
{
    Console.Error.WriteLine($"Cannot use the database '{database}': {e.Message}. No changes were made.");
    return Failed;
}
catch (Exception e)
{
    Console.Error.WriteLine($"Seed stopped: {e.Message}. No changes were made.");
    return Failed;
}
