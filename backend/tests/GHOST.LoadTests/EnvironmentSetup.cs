using System.Text.Json;

namespace GHOST.LoadTests;

/// <summary>
/// Puts the throwaway database in the state the venue is in before its first sale: an open business day, an open shift,
/// the CI test users, priced products, an opening stock balance, and the devices the session scenario will use.
/// </summary>
public static class EnvironmentSetup
{
    public static async Task<LoadEnvironment> PrepareAsync(
        LoadSettings settings,
        GhostApi api,
        TokenProvider admin,
        TokenProvider staff,
        CancellationToken ct = default)
    {
        var notes = new List<string>();
        var adminToken = await admin.GetAsync(ct);
        await staff.GetAsync(ct); // fail here, not inside a scenario, if the staff user is missing

        var day = await api.PostAsync("/api/business-days/ensure-open", null, adminToken, ct);
        if (!day.IsSuccess || day.Guid("businessDayId") is not { } businessDayId)
            throw new InvalidOperationException("could not open a business day: " + day.Describe());
        notes.Add($"business day {businessDayId} open");

        var users = await api.GetAsync("/api/users?pageSize=50", adminToken, ct);
        var adminUserId = FindUserId(users, "e2e_admin")
                          ?? throw new InvalidOperationException("e2e_admin is not in /api/users: run GHOST.E2ESeed first. " + users.Describe());

        var shiftId = await EnsureOpenShiftAsync(api, adminToken, businessDayId, adminUserId, ct);
        notes.Add($"shift {shiftId} open for e2e_admin");

        var devices = await ReadDevicesAsync(api, adminToken, ct);
        if (devices.Count == 0)
            throw new InvalidOperationException("no active devices: the session scenario has nothing to start a session on.");
        notes.Add($"{devices.Count} active devices");

        // A session cannot start without an hourly rate for its play type, and the venue seed creates the rooms without
        // rates, so the whole session scenario would answer 400 and prove nothing (first CI run, 7 Dec 2026: 8,436
        // requests, every one "No rate is configured for play type 'Single'"). Give every device used a rate, then start
        // and end one session as a canary, so a broken session path fails here instead of after the load.
        const int sessionPlayType = 1; // Single
        foreach (var device in devices)
        {
            if (await HasRateAsync(api, adminToken, device.Id, ct)) continue;
            var set = await api.PutAsync($"/api/devices/{device.Id}/rates", new
            {
                rates = new[] { new { playType = sessionPlayType, hourlyRate = 60m } }
            }, adminToken, ct);
            if (!set.IsSuccess)
                throw new InvalidOperationException($"could not set a rate on '{device.Name}': {set.Describe()}");
            notes.Add($"set an hourly rate on '{device.Name}' (the seed creates rooms without one)");
        }

        var canary = await api.PostAsync("/api/sessions", new { shiftId, deviceId = devices[0].Id, playType = sessionPlayType }, adminToken, ct);
        if (!canary.IsSuccess || canary.Guid("sessionId") is not { } canarySession)
            throw new InvalidOperationException("a session cannot start on the first device, so the session scenario would prove nothing: " + canary.Describe());
        var canaryEnd = await api.PostAsync($"/api/sessions/{canarySession}/complete", new { endShiftId = shiftId }, adminToken, ct);
        if (!canaryEnd.IsSuccess)
            throw new InvalidOperationException("a session could start but not end: " + canaryEnd.Describe());
        notes.Add($"one session started and ended on '{devices[0].Name}' before the load, so the session path is proven");

        var catalog = await ReadCatalogAsync(api, adminToken, ct);
        var sellable = catalog.Values
            .Where(p => !p.IsIngredient && p.IsSellable)
            .OrderBy(p => p.Category, StringComparer.Ordinal)
            .ThenBy(p => p.Name, StringComparer.Ordinal)
            .ToList();
        notes.Add($"catalogue: {catalog.Count} rows, {sellable.Count} sellable");

        // The venue seed loads the catalogue unpriced, and an unpriced product waits for the admin (Status "Pending"), so a
        // fresh CI database has no sellable product at all. The load needs something to sell, and pricing a product is
        // exactly what approves it, so the candidates are the sellable rows when there are any and the unpriced ones when
        // there are not. Anything picked here gets a whole-EGP price below, which is what makes it sellable.
        var candidates = sellable.Count > 0
            ? sellable
            : catalog.Values
                .Where(p => !p.IsIngredient)
                .OrderBy(p => p.Category, StringComparer.Ordinal)
                .ThenBy(p => p.Name, StringComparer.Ordinal)
                .ToList();
        if (sellable.Count == 0)
            notes.Add($"no priced product in the catalogue yet: choosing among {candidates.Count} unpriced ones and pricing them");

        // Classify candidates by reading their recipe, the way the till does. Two ready products and two made drinks is
        // enough to exercise both deduction paths without turning setup into a second all-products run.
        var recipes = new Dictionary<Guid, IReadOnlyList<RecipeLineRow>>();
        var ready = new List<ProductRow>();
        var made = new List<ProductRow>();
        foreach (var product in candidates.Take(24))
        {
            var recipe = await ReadRecipeAsync(api, adminToken, product.Id, ct);
            recipes[product.Id] = recipe;
            // A draft recipe deducts nothing (the owner's rule, 6 Dec 2026), so a sale of a made drink would leave stock
            // untouched and every deduction check would fail while the sale itself behaved correctly. Approve it first,
            // the way the all-products run does, and say so in the report.
            if (recipe.Count > 0 && !await IsRecipeApprovedAsync(api, adminToken, product.Id, ct))
            {
                var approve = await api.PostAsync($"/api/products/{product.Id}/recipe/approve", null, adminToken, ct);
                if (!approve.IsSuccess)
                    throw new InvalidOperationException($"could not approve the draft recipe of {product.Name}: {approve.Describe()}");
                notes.Add($"approved the draft recipe of {product.Name} (a draft deducts nothing)");
            }
            if (recipe.Count > 0) made.Add(product);
            else if (product.TrackStock) ready.Add(product);
            if (ready.Count >= 2 && made.Count >= 2) break;
        }

        var loadProducts = new List<ProductRow>();
        loadProducts.AddRange(ready.Take(2));
        loadProducts.AddRange(made.Take(2));
        if (loadProducts.Count == 0)
            throw new InvalidOperationException("no sellable product could be used for the sale scenario.");
        notes.Add($"load products: {string.Join(", ", loadProducts.Select(p => $"{p.Name} ({(recipes[p.Id].Count > 0 ? "recipe" : "ready")})"))}");

        // A whole-EGP price keeps the oracle exact: the API refuses any invoice whose total is not a whole number.
        foreach (var product in loadProducts)
        {
            if (product.SalePrice > 0 && product.SalePrice == decimal.Floor(product.SalePrice)) continue;
            var priced = await api.PutAsync($"/api/products/{product.Id}/price", new { price = 10, reason = "load test pricing (throwaway CI database)" }, adminToken, ct);
            if (!priced.IsSuccess)
                throw new InvalidOperationException($"could not price {product.Name}: {priced.Describe()}");
        }

        // Re-read the catalogue so the oracle prices what the server now holds, not what it held before pricing.
        var repriced = await ReadCatalogAsync(api, adminToken, ct);
        loadProducts = loadProducts
            .Select(p => repriced.TryGetValue(p.Id, out var fresh) ? fresh : p)
            .ToList();

        // Pricing approves a pending product, so the sellable list the last-unit check reads is rebuilt from the server's
        // answer rather than from what the catalogue held before pricing.
        sellable = repriced.Values
            .Where(p => !p.IsIngredient && p.IsSellable)
            .OrderBy(p => p.Category, StringComparer.Ordinal)
            .ThenBy(p => p.Name, StringComparer.Ordinal)
            .ToList();

        // Stock: the product itself for a ready product, its raw materials for a made one.
        var stockItems = new Dictionary<Guid, decimal>();
        foreach (var product in loadProducts)
        {
            foreach (var leaf in Oracle.ExpectedDeduction(product, 1m, catalog, recipes).Keys)
                stockItems[leaf] = 100_000m;
        }

        await ReceiveOpeningStockAsync(api, adminToken, shiftId, stockItems, ct);
        var afterIntake = await ReadCatalogAsync(api, adminToken, ct);
        var empty = stockItems.Keys.Where(id => afterIntake.GetValueOrDefault(id)?.StockQuantity is not > 0).ToList();
        if (empty.Count > 0)
            throw new InvalidOperationException($"opening stock did not land for {empty.Count} products: {string.Join(", ", empty.Take(5))}");
        notes.Add($"opening stock for {stockItems.Count} products");

        // The last-unit check needs a tracked product sold as it is (never a bulk ingredient, which may go negative by
        // design), not used by the load, so its stock can be set to exactly one.
        var lastUnit = sellable
            .Where(p => p.TrackStock && !loadProducts.Any(l => l.Id == p.Id))
            .Where(p => !recipes.ContainsKey(p.Id) || recipes[p.Id].Count == 0)
            .OrderBy(p => p.Name, StringComparer.Ordinal)
            .FirstOrDefault();

        // The venue seed prices nothing, so after the load set is priced the sellable list holds those four products and
        // nothing else: the check reported itself not applicable on the first green run (7 Dec 2026). The candidate then
        // has to come out of the unpriced catalogue, priced here, which is what makes it sellable.
        if (lastUnit is null)
        {
            var unpriced = catalog.Values
                .Where(p => !p.IsIngredient && p.TrackStock && !loadProducts.Any(l => l.Id == p.Id))
                .OrderBy(p => p.Category, StringComparer.Ordinal)
                .ThenBy(p => p.Name, StringComparer.Ordinal)
                .ToList();
            foreach (var product in unpriced)
            {
                var recipe = await ReadRecipeAsync(api, adminToken, product.Id, ct);
                if (recipe.Count > 0) continue; // a made drink deducts its ingredients, so its own shelf would never move
                var priced = await api.PutAsync($"/api/products/{product.Id}/price", new { price = 10, reason = "load test pricing (throwaway CI database)" }, adminToken, ct);
                if (!priced.IsSuccess) continue;
                recipes[product.Id] = recipe;
                lastUnit = product;
                notes.Add($"priced {product.Name} to sell it as the last unit: the seed prices nothing, so no tracked ready product outside the load set was sellable");
                break;
            }
            if (lastUnit is null)
                notes.Add($"last-unit check skipped: none of the {unpriced.Count} unpriced tracked products outside the load set is ready (each has a recipe)");
        }
        if (lastUnit is not null && !recipes.ContainsKey(lastUnit.Id))
            recipes[lastUnit.Id] = Array.Empty<RecipeLineRow>();
        if (lastUnit is not null)
        {
            // C6 needs exactly one on the shelf, and a manual adjustment cannot invent it: ManualAdjustment is not
            // inbound (only Purchase, SaleReturn and StaffConsumptionReversal are), so the domain reads it as a deduction
            // and refuses it against an empty shelf (run 47898229347). Receive the unit here, in setup, so the check is
            // about the race alone, and exactly one of it so the check's own adjustment stays a no-op.
            await ReceiveOpeningStockAsync(api, adminToken, shiftId, new Dictionary<Guid, decimal> { [lastUnit.Id] = 1m }, ct);
            notes.Add($"received one unit of {lastUnit.Name} for the last-unit check");
        }

        var auditFrom = DateTimeOffset.UtcNow;
        var finalCatalog = await ReadCatalogAsync(api, adminToken, ct);

        return new LoadEnvironment
        {
            BusinessDayId = businessDayId,
            ShiftId = shiftId,
            AdminUserId = adminUserId,
            Admin = admin,
            Staff = staff,
            Devices = devices,
            LoadProducts = loadProducts,
            Catalog = finalCatalog,
            Recipes = recipes,
            LastUnitProductId = lastUnit?.Id,
            OpeningBalances = finalCatalog.ToDictionary(pair => pair.Key, pair => pair.Value.StockQuantity),
            StockAuditFrom = auditFrom,
            Notes = notes
        };
    }

    private static async Task<Guid> EnsureOpenShiftAsync(GhostApi api, string token, Guid businessDayId, Guid adminUserId, CancellationToken ct)
    {
        var current = await api.GetAsync("/api/shifts/current", token, ct);
        if (current.IsSuccess && current.Guid("id") is { } open) return open;

        // Opening cash has to equal what is actually in the drawer: the API refuses 5,000 against an empty drawer with
        // "The drawer holds less than that: 0.00 is in it now". This database is created empty for this run and nothing has
        // been sold in it, so the drawer holds nothing and the shift opens on 0.
        var opened = await api.PostAsync($"/api/business-days/{businessDayId}/shifts", new { staffUserId = adminUserId, openingCash = 0 }, token, ct);
        if (!opened.IsSuccess)
            throw new InvalidOperationException("could not open a shift: " + opened.Describe());

        var again = await api.GetAsync("/api/shifts/current", token, ct);
        return again.Guid("id") ?? throw new InvalidOperationException("the shift opened but /api/shifts/current still returns none: " + again.Describe());
    }

    private static async Task<List<DeviceRow>> ReadDevicesAsync(GhostApi api, string token, CancellationToken ct)
    {
        var response = await api.GetAsync("/api/devices", token, ct);
        var json = response.Json;
        if (json is not { ValueKind: JsonValueKind.Array } array) return new List<DeviceRow>();

        var devices = new List<DeviceRow>();
        foreach (var item in array.EnumerateArray())
        {
            var id = ReadGuid(item, "id");
            if (id is null) continue;
            var active = !TryReadBool(item, "isActive", out var isActive) || isActive;
            devices.Add(new DeviceRow(id.Value, ReadString(item, "name") ?? id.Value.ToString(), active));
        }
        return devices.Where(d => d.IsActive).ToList();
    }

    private static async Task<Dictionary<Guid, ProductRow>> ReadCatalogAsync(GhostApi api, string token, CancellationToken ct)
    {
        var response = await api.GetAsync("/api/products?includeIngredients=true", token, ct);
        var json = response.Json;
        if (json is not { ValueKind: JsonValueKind.Array } array)
            throw new InvalidOperationException("the catalogue did not return a list: " + response.Describe());

        var catalog = new Dictionary<Guid, ProductRow>();
        foreach (var item in array.EnumerateArray())
        {
            var id = ReadGuid(item, "id");
            if (id is null) continue;
            catalog[id.Value] = new ProductRow(
                id.Value,
                ReadString(item, "name") ?? id.Value.ToString(),
                ReadString(item, "category") ?? string.Empty,
                ReadString(item, "status") ?? string.Empty,
                TryReadBool(item, "trackStock", out var track) && track,
                TryReadBool(item, "isIngredient", out var ingredient) && ingredient,
                ReadDecimal(item, "stockQuantity"),
                ReadDecimal(item, "salePrice"),
                ReadString(item, "recipeStatus") ?? "None");
        }
        return catalog;
    }

    private static async Task<IReadOnlyList<RecipeLineRow>> ReadRecipeAsync(GhostApi api, string token, Guid productId, CancellationToken ct)
    {
        var response = await api.GetAsync($"/api/products/{productId}/recipe", token, ct);
        if (!response.IsSuccess) return Array.Empty<RecipeLineRow>();
        var json = response.Json;
        if (json is not { } root || root.ValueKind != JsonValueKind.Object) return Array.Empty<RecipeLineRow>();
        if (!root.TryGetProperty("lines", out var lines) || lines.ValueKind != JsonValueKind.Array) return Array.Empty<RecipeLineRow>();

        var result = new List<RecipeLineRow>();
        foreach (var line in lines.EnumerateArray())
        {
            var ingredientId = ReadGuid(line, "ingredientId");
            if (ingredientId is null) continue;
            result.Add(new RecipeLineRow(ingredientId.Value, ReadString(line, "ingredientName") ?? ingredientId.Value.ToString(), ReadDecimal(line, "quantity")));
        }
        return result;
    }

    private static async Task ReceiveOpeningStockAsync(GhostApi api, string token, Guid shiftId, Dictionary<Guid, decimal> items, CancellationToken ct)
    {
        var lines = items.Select(pair => new { productId = pair.Key, quantity = pair.Value, unitCost = 0.5m }).ToList();
        for (var offset = 0; offset < lines.Count; offset += 40)
        {
            var batch = lines.Skip(offset).Take(40).ToList();
            var receipt = await api.PostAsync("/api/stock-receipts", new
            {
                shiftId,
                isOpening = true,
                onCredit = false,
                invoiceReference = "LOAD-opening",
                notes = "opening balance for the load test (throwaway CI database)",
                idempotencyKey = $"load-open-{offset}-{Guid.NewGuid():N}",
                items = batch
            }, token, ct);

            if (!receipt.IsSuccess)
                throw new InvalidOperationException("opening stock receipt failed: " + receipt.Describe());

            if (!string.Equals(receipt.String("status"), "Approved", StringComparison.OrdinalIgnoreCase)
                && receipt.Guid("id") is { } receiptId)
            {
                var approved = await api.PostAsync($"/api/stock-receipts/{receiptId}/approve", null, token, ct);
                if (!approved.IsSuccess)
                    throw new InvalidOperationException("opening stock receipt could not be approved: " + approved.Describe());
            }
        }
    }

    private static async Task<bool> HasRateAsync(GhostApi api, string token, Guid deviceId, CancellationToken ct)
    {
        var response = await api.GetAsync("/api/devices", token, ct);
        var json = response.Json;
        if (json is not { ValueKind: JsonValueKind.Array } array) return false;
        foreach (var device in array.EnumerateArray())
        {
            if (ReadGuid(device, "id") != deviceId) continue;
            if (!device.TryGetProperty("rates", out var rates) || rates.ValueKind != JsonValueKind.Array) return false;
            foreach (var rate in rates.EnumerateArray())
                if (string.Equals(ReadString(rate, "playType"), "Single", StringComparison.OrdinalIgnoreCase))
                    return true;
            return false;
        }
        return false;
    }

    private static async Task<bool> IsRecipeApprovedAsync(GhostApi api, string token, Guid productId, CancellationToken ct)
    {
        var response = await api.GetAsync($"/api/products/{productId}/recipe", token, ct);
        var json = response.Json;
        if (json is not { ValueKind: JsonValueKind.Object } root) return false;
        var status = ReadString(root, "recipeStatus");
        return string.Equals(status, "Approved", StringComparison.OrdinalIgnoreCase);
    }

    private static Guid? FindUserId(ApiResult users, string userName)
    {
        var json = users.Json;
        if (json is not { } root) return null;
        if (!root.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array) return null;
        foreach (var item in items.EnumerateArray())
            if (string.Equals(ReadString(item, "userName"), userName, StringComparison.OrdinalIgnoreCase) && ReadGuid(item, "id") is { } id)
                return id;
        return null;
    }

    private static string? ReadString(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object) return null;
        foreach (var property in element.EnumerateObject())
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
                return property.Value.ValueKind == JsonValueKind.String ? property.Value.GetString() : property.Value.GetRawText();
        return null;
    }

    private static Guid? ReadGuid(JsonElement element, string name) =>
        Guid.TryParse(ReadString(element, name), out var id) ? id : null;

    private static decimal ReadDecimal(JsonElement element, string name) =>
        decimal.TryParse(ReadString(element, name), System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var value) ? value : 0m;

    private static bool TryReadBool(JsonElement element, string name, out bool value)
    {
        value = false;
        var raw = ReadString(element, name);
        return raw is not null && bool.TryParse(raw, out value);
    }
}
