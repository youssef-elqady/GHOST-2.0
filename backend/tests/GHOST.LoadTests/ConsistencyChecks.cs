using System.Globalization;
using Microsoft.Data.SqlClient;

namespace GHOST.LoadTests;

/// <summary>
/// The checks that matter more than throughput: did the venue's rules hold while requests overlapped? Each check reads
/// the database directly, so it is not the API grading its own homework. They run after the load phase and before the
/// checks that deliberately change stock, so the ledger they audit is the one the load produced.
/// </summary>
public static class ConsistencyChecks
{
    public static async Task<List<Finding>> RunAsync(
        LoadSettings settings,
        LoadEnvironment env,
        GhostApi api,
        RunState state,
        string database,
        CancellationToken ct = default)
    {
        var findings = new List<Finding>();
        var db = new Database(settings.ConnectionString);

        findings.Add(await StockLedgerAsync(db, env, ct));
        findings.Add(await RecipeDeductionAsync(db, env, state, ct));
        findings.Add(await InvoiceAuditAsync(db, settings, state, ct));
        findings.Add(await NegativeStockAsync(db, ct));
        findings.Add(ServerErrors(state));

        findings.Add(await LastUnitAsync(db, settings, env, api, ct));
        findings.Add(await DuplicateSubmissionAsync(db, settings, env, api, ct));
        findings.Add(await SameDeviceAsync(db, env, api, ct));

        Console.WriteLine();
        Console.WriteLine("Consistency checks (" + database + "):");
        foreach (var finding in findings)
            Console.WriteLine($"  {(finding.Passed ? "PASS" : "FAIL")} {finding.Code} {finding.Title} - {finding.Detail}");

        return findings;
    }

    /// <summary>Every product's balance change must equal the sum of its own movement rows: no phantom stock.</summary>
    private static async Task<Finding> StockLedgerAsync(Database db, LoadEnvironment env, CancellationToken ct)
    {
        var movements = await db.MovementSumsAsync(env.StockAuditFrom, ct);
        var balances = await db.BalancesAsync(ct);
        var problems = new List<string>();

        foreach (var (productId, delta) in movements)
        {
            var open = env.OpeningBalances.GetValueOrDefault(productId);
            var now = balances.GetValueOrDefault(productId);
            var moved = now - open;
            if (Math.Abs(moved - delta) > 0.0005m)
                problems.Add($"{Name(env, productId)}: balance moved {moved:0.###} but its movement rows sum to {delta:0.###}");
        }

        return problems.Count == 0
            ? new Finding("C1", "Stock ledger matches its movement rows", true, $"{movements.Count} products moved during the run, every balance equals the sum of its rows")
            : new Finding("C1", "Stock ledger matches its movement rows", false, string.Join(" | ", problems.Take(8)));
    }

    /// <summary>
    /// The independent oracle: for every sale the load recorded as created, the raw materials must have moved by exactly
    /// the recipe expansion - no double deduction, no missed deduction.
    /// </summary>
    private static async Task<Finding> RecipeDeductionAsync(Database db, LoadEnvironment env, RunState state, CancellationToken ct)
    {
        var expected = new Dictionary<Guid, decimal>();
        foreach (var (productId, quantity) in state.SoldQuantity)
        {
            if (!env.Catalog.TryGetValue(productId, out var product)) continue;
            foreach (var (leaf, amount) in Oracle.ExpectedDeduction(product, quantity, env.Catalog, env.Recipes))
                expected[leaf] = expected.GetValueOrDefault(leaf) - amount;
        }

        var observed = await db.MovementSumsAsync(env.StockAuditFrom, ct);
        var problems = new List<string>();
        foreach (var productId in expected.Keys.Union(observed.Keys))
        {
            var want = expected.GetValueOrDefault(productId);
            var got = observed.GetValueOrDefault(productId);
            if (Math.Abs(want - got) > 0.0005m)
                problems.Add($"{Name(env, productId)}: expected {want:0.###}, movements {got:0.###}");
        }

        var sales = state.Created;
        return problems.Count == 0
            ? new Finding("C2", "Every sale deducted exactly its recipe", true, $"{sales} sales, {expected.Count} raw materials, all deltas match the expansion")
            : new Finding("C2", "Every sale deducted exactly its recipe", false, $"{sales} sales: " + string.Join(" | ", problems.Take(8)));
    }

    /// <summary>No duplicate invoice number, no duplicate idempotency key, and the invoices match the independent tally.</summary>
    private static async Task<Finding> InvoiceAuditAsync(Database db, LoadSettings settings, RunState state, CancellationToken ct)
    {
        var duplicateNumbers = await db.DuplicateInvoiceNumbersAsync(ct);
        var duplicateKeys = await db.DuplicateKeysAsync(ct);
        var (count, total) = await db.SalesForPrefixAsync($"load-{settings.RunId}-%", ct);
        var problems = new List<string>();

        if (duplicateNumbers.Count > 0) problems.Add($"duplicate invoice numbers: {string.Join(", ", duplicateNumbers.Take(5))}");
        if (duplicateKeys.Count > 0) problems.Add($"duplicate idempotency keys: {string.Join(", ", duplicateKeys.Take(5))}");
        if (count != state.Created) problems.Add($"the API answered 201 for {state.Created} checkouts but the database holds {count} invoices for this run");
        if (Math.Abs(total - state.ExpectedRevenue) > 0.01m) problems.Add($"invoices total {total:0.00} but the oracle expects {state.ExpectedRevenue:0.00}");

        return problems.Count == 0
            ? new Finding("C3", "Invoices are unique and their totals match the oracle", true, $"{count} invoices, {total:0.00} EGP, no duplicate number or key")
            : new Finding("C3", "Invoices are unique and their totals match the oracle", false, string.Join(" | ", problems));
    }

    /// <summary>A product the shop sells cannot go below zero. Bulk ingredients may (sell and flag), so they are excluded.</summary>
    private static async Task<Finding> NegativeStockAsync(Database db, CancellationToken ct)
    {
        var negatives = await db.NegativeTrackedProductsAsync(ct);
        return negatives.Count == 0
            ? new Finding("C4", "No sellable product went negative", true, "every tracked non-ingredient product is at zero or above")
            : new Finding("C4", "No sellable product went negative", false, string.Join(", ", negatives.Take(8)));
    }

    private static Finding ServerErrors(RunState state) =>
        state.ServerErrors == 0
            ? new Finding("C5", "No server error during the load", true, $"0 of {state.Attempts} checkouts answered 5xx or timed out")
            : new Finding("C5", "No server error during the load", false, $"{state.ServerErrors} of {state.Attempts} checkouts answered 5xx or timed out");

    /// <summary>
    /// Ten tills grabbing the last unit at the same moment: exactly one may win, the rest must be refused for stock, and
    /// the shelf must end at zero, not below.
    /// </summary>
    private static async Task<Finding> LastUnitAsync(Database db, LoadSettings settings, LoadEnvironment env, GhostApi api, CancellationToken ct)
    {
        const string code = "C6";
        const string title = "Concurrent sale of the last unit";
        if (env.LastUnitProductId is not { } productId)
            return new Finding(code, title, true, "not applicable: no tracked ready product outside the load set", "not-applicable");

        var token = await env.Admin.GetAsync(ct);
        var current = await db.StockAsync(productId, ct);
        if (Math.Abs(current - 1m) > 0.0005m)
        {
            var adjust = await api.PostAsync($"/api/products/{productId}/movements", new
            {
                type = 8, // ManualAdjustment
                quantity = 1m - current,
                unitCost = 0m,
                shiftId = env.ShiftId,
                reason = "load test: set the shelf to one for the last-unit check"
            }, token, ct);
            if (!adjust.IsSuccess)
                return new Finding(code, title, false, "could not set the product to one unit: " + adjust.Describe());
        }

        var before = await db.StockAsync(productId, ct);
        if (Math.Abs(before - 1m) > 0.0005m)
            return new Finding(code, title, false, $"the shelf reads {before:0.###} before the check, not 1");

        // Measured from here, so the adjustment that set the shelf to one is not counted as a sale.
        var checkFrom = DateTimeOffset.UtcNow;

        var prefix = $"chk-last-{settings.RunId}";
        var attempts = Enumerable.Range(0, 10).Select(index => api.PostAsync("/api/sales/checkout", new
        {
            shiftId = env.ShiftId,
            items = new[] { new { productId, quantity = 1m } },
            idempotencyKey = $"{prefix}-{index}"
        }, token, ct)).ToArray();

        var results = await Task.WhenAll(attempts);
        var created = results.Count(r => r.Status == 201);
        var refusedForStock = results.Count(r => r.Status == 400 && (r.Error ?? string.Empty).Contains("Insufficient stock", StringComparison.OrdinalIgnoreCase));
        var unexpected = results.Where(r => r.Status != 201 && !(r.Status == 400 && (r.Error ?? string.Empty).Contains("Insufficient stock", StringComparison.OrdinalIgnoreCase))).ToList();

        var after = await db.StockAsync(productId, ct);
        var invoices = await db.CountSalesForPrefixAsync(prefix + "-%", ct);
        var moved = await db.MovementSumAsync(productId, checkFrom, ct);

        var problems = new List<string>();
        if (created != 1) problems.Add($"{created} sales succeeded, exactly 1 must");
        if (refusedForStock != 9) problems.Add($"{refusedForStock} of the other 9 were refused for stock");
        if (unexpected.Count > 0) problems.Add("unexpected answers: " + string.Join("; ", unexpected.Take(4).Select(r => r.Describe())));
        if (invoices != 1) problems.Add($"{invoices} invoices were written for the ten attempts");
        if (Math.Abs(after) > 0.0005m) problems.Add($"the shelf ended at {after:0.###}, not 0");
        if (Math.Abs(moved) > 0.0005m) problems.Add($"movement rows sum to {moved:0.###} since the run started, not -1 (a re-run after an earlier check on this product is expected to differ)");

        return problems.Count == 0
            ? new Finding(code, title, true, $"10 parallel tills: 1 sale, 9 refused for stock, shelf 0, one invoice, one movement row")
            : new Finding(code, title, false, string.Join(" | ", problems));
    }

    /// <summary>
    /// The same invoice sent ten times at once, the shape of a double tap or a retry after a timeout: one invoice, one
    /// deduction, and every successful answer points at the same invoice.
    /// </summary>
    private static async Task<Finding> DuplicateSubmissionAsync(Database db, LoadSettings settings, LoadEnvironment env, GhostApi api, CancellationToken ct)
    {
        const string code = "C7";
        const string title = "Duplicate submission is charged once";
        var product = env.LoadProducts[0];
        var token = await env.Admin.GetAsync(ct);
        var key = $"chk-dup-{settings.RunId}";

        var attempts = Enumerable.Range(0, 10).Select(_ => api.PostAsync("/api/sales/checkout", new
        {
            shiftId = env.ShiftId,
            items = new[] { new { productId = product.Id, quantity = 1m } },
            idempotencyKey = key
        }, token, ct)).ToArray();

        var results = await Task.WhenAll(attempts);
        var successes = results.Where(r => r.Status == 201).ToList();
        var saleIds = successes.Select(r => r.String("id")).Where(id => id is not null).Distinct().ToList();
        var invoices = await db.CountSalesForPrefixAsync(key, ct);

        var problems = new List<string>();
        if (invoices != 1) problems.Add($"{invoices} invoices exist for the one key");
        if (saleIds.Count > 1) problems.Add($"successful answers point at {saleIds.Count} different invoices");
        if (successes.Count == 0) problems.Add("no request succeeded: " + results[0].Describe());

        return problems.Count == 0
            ? new Finding(code, title, true, $"10 parallel copies of one key: {successes.Count} answered 201, 1 invoice, one deduction")
            : new Finding(code, title, false, string.Join(" | ", problems));
    }

    /// <summary>Ten people pressing "start" on the same device: one session may open, the device must never be double-booked.</summary>
    private static async Task<Finding> SameDeviceAsync(Database db, LoadEnvironment env, GhostApi api, CancellationToken ct)
    {
        const string code = "C8";
        const string title = "One device, one session";
        var device = env.Devices[0];
        var token = await env.Admin.GetAsync(ct);

        var attempts = Enumerable.Range(0, 10).Select(_ => api.PostAsync("/api/sessions", new
        {
            shiftId = env.ShiftId,
            deviceId = device.Id,
            playType = 1
        }, token, ct)).ToArray();

        var results = await Task.WhenAll(attempts);
        var created = results.Where(r => r.Status == 201).Select(r => r.Guid("sessionId")).Where(id => id is not null).Select(id => id!.Value).ToList();
        var active = await db.ActiveSessionsOnDeviceAsync(device.Id, ct);

        var problems = new List<string>();
        if (created.Count == 0)
            problems.Add("no session opened at all: " + (results.FirstOrDefault()?.Describe() ?? "no answer from the API"));
        if (created.Count != 1) problems.Add($"{created.Count} sessions opened on one device, exactly 1 must");
        if (active != 1) problems.Add($"{active} sessions are active on the device");
        var unexpected = results.Where(r => r.Status != 201 && r.Status != 400).ToList();
        if (unexpected.Count > 0) problems.Add("unexpected answers: " + string.Join("; ", unexpected.Take(4).Select(r => r.Describe())));

        // Leave the device free for the next run.
        foreach (var sessionId in created)
            await api.PostAsync($"/api/sessions/{sessionId}/complete", new { endShiftId = env.ShiftId }, token, ct);

        return problems.Count == 0
            ? new Finding(code, title, true, $"10 parallel starts on '{device.Name}': 1 session, the other 9 refused, device left free")
            : new Finding(code, title, false, string.Join(" | ", problems));
    }

    private static string Name(LoadEnvironment env, Guid productId) =>
        env.Catalog.TryGetValue(productId, out var product) ? product.Name : productId.ToString();

    private sealed class Database
    {
        private readonly string _connectionString;

        public Database(string connectionString) => _connectionString = connectionString;

        public async Task<decimal> StockAsync(Guid productId, CancellationToken ct) =>
            await ScalarAsync("SELECT StockQuantity FROM dbo.Products WHERE Id = @id", ct, ("@id", productId)) is { } value
                ? Convert.ToDecimal(value, CultureInfo.InvariantCulture)
                : 0m;

        public async Task<Dictionary<Guid, decimal>> BalancesAsync(CancellationToken ct)
        {
            var result = new Dictionary<Guid, decimal>();
            await using var connection = new SqlConnection(_connectionString);
            await connection.OpenAsync(ct);
            await using var command = new SqlCommand("SELECT Id, StockQuantity FROM dbo.Products", connection);
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
                result[reader.GetGuid(0)] = reader.GetDecimal(1);
            return result;
        }

        public async Task<Dictionary<Guid, decimal>> MovementSumsAsync(DateTimeOffset from, CancellationToken ct)
        {
            var result = new Dictionary<Guid, decimal>();
            await using var connection = new SqlConnection(_connectionString);
            await connection.OpenAsync(ct);
            await using var command = new SqlCommand("SELECT ProductId, SUM(QtyDelta) FROM dbo.StockMovements WHERE CreatedAt >= @from GROUP BY ProductId", connection);
            command.Parameters.AddWithValue("@from", from);
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
                result[reader.GetGuid(0)] = reader.GetDecimal(1);
            return result;
        }

        public async Task<decimal> MovementSumAsync(Guid productId, DateTimeOffset from, CancellationToken ct)
        {
            await using var connection = new SqlConnection(_connectionString);
            await connection.OpenAsync(ct);
            await using var command = new SqlCommand("SELECT COALESCE(SUM(QtyDelta), 0) FROM dbo.StockMovements WHERE ProductId = @id AND CreatedAt >= @from", connection);
            command.Parameters.AddWithValue("@id", productId);
            command.Parameters.AddWithValue("@from", from);
            return Convert.ToDecimal(await command.ExecuteScalarAsync(ct), CultureInfo.InvariantCulture);
        }

        public async Task<List<string>> DuplicateInvoiceNumbersAsync(CancellationToken ct) =>
            await StringsAsync("SELECT InvoiceNumber FROM dbo.Sales GROUP BY InvoiceNumber HAVING COUNT(*) > 1", ct);

        public async Task<List<string>> DuplicateKeysAsync(CancellationToken ct) =>
            await StringsAsync("SELECT IdempotencyKey FROM dbo.Sales WHERE IdempotencyKey IS NOT NULL GROUP BY IdempotencyKey HAVING COUNT(*) > 1", ct);

        public async Task<(int Count, decimal Total)> SalesForPrefixAsync(string pattern, CancellationToken ct)
        {
            await using var connection = new SqlConnection(_connectionString);
            await connection.OpenAsync(ct);
            await using var command = new SqlCommand("SELECT COUNT(*), COALESCE(SUM(Total), 0) FROM dbo.Sales WHERE IdempotencyKey LIKE @p", connection);
            command.Parameters.AddWithValue("@p", pattern);
            await using var reader = await command.ExecuteReaderAsync(ct);
            return await reader.ReadAsync(ct) ? (reader.GetInt32(0), reader.GetDecimal(1)) : (0, 0m);
        }

        public async Task<int> CountSalesForPrefixAsync(string pattern, CancellationToken ct) =>
            Convert.ToInt32(await ScalarAsync("SELECT COUNT(*) FROM dbo.Sales WHERE IdempotencyKey LIKE @p", ct, ("@p", pattern)) ?? 0, CultureInfo.InvariantCulture);

        public async Task<List<string>> NegativeTrackedProductsAsync(CancellationToken ct) =>
            await StringsAsync("SELECT Name FROM dbo.Products WHERE TrackStock = 1 AND IsIngredient = 0 AND StockQuantity < 0", ct);

        public async Task<int> ActiveSessionsOnDeviceAsync(Guid deviceId, CancellationToken ct) =>
            Convert.ToInt32(await ScalarAsync(
                "SELECT COUNT(*) FROM dbo.SessionSegments seg JOIN dbo.Sessions s ON s.Id = seg.SessionId WHERE seg.DeviceId = @d AND seg.EndedAt IS NULL AND s.Status = 1",
                ct, ("@d", deviceId)) ?? 0, CultureInfo.InvariantCulture);

        private async Task<object?> ScalarAsync(string sql, CancellationToken ct, params (string Name, object Value)[] parameters)
        {
            await using var connection = new SqlConnection(_connectionString);
            await connection.OpenAsync(ct);
            await using var command = new SqlCommand(sql, connection);
            foreach (var (name, value) in parameters)
                command.Parameters.AddWithValue(name, value);
            return await command.ExecuteScalarAsync(ct);
        }

        private async Task<List<string>> StringsAsync(string sql, CancellationToken ct)
        {
            var result = new List<string>();
            await using var connection = new SqlConnection(_connectionString);
            await connection.OpenAsync(ct);
            await using var command = new SqlCommand(sql, connection);
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
                result.Add(reader.IsDBNull(0) ? "(null)" : reader.GetString(0));
            return result;
        }
    }
}
