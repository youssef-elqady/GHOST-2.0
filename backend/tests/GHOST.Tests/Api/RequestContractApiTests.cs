using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using GHOST.API.Authentication;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Infrastructure.Identity;
using GHOST.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace GHOST.Tests.Api;

/// <summary>
/// The body contract of the endpoints that carry money, stock, sessions and debts. A member the endpoint cannot work
/// without is either sent or the caller gets a 400 whose message names it. Before this, a body that left one out bound
/// to 0 or false and the endpoint carried on: a zero pound payment, a stock movement of no known type, stock counting
/// switched off, a sale priced at nothing, a shift id of all zeros that the shift check answered with a 403 instead of
/// saying what was missing.
/// Presence is all these tests prove. A value that is present but wrong is still refused by the handler or the domain,
/// and zero stays legitimate where zero is a real answer (the opening cash of an empty drawer, a counted zero, the
/// minimum-stock threshold, a unit cost of an opening balance).
/// Real API pipeline in memory (same factory as the refund API tests); nothing here touches SQL Server.
/// </summary>
public sealed class RequestContractApiTests : IClassFixture<RefundApiFactory>
{
    private readonly RefundApiFactory _factory;

    public RequestContractApiTests(RefundApiFactory factory) => _factory = factory;

    private sealed record Actor(ApplicationUser User, string Token);

    private static Actor MakeActor(IServiceProvider sp, string prefix, string role)
    {
        var db = sp.GetRequiredService<GHOSTDbContext>();
        var jwt = sp.GetRequiredService<JwtTokenService>();
        var name = prefix + "_" + Guid.NewGuid().ToString("N")[..8];
        var user = new ApplicationUser { UserName = name, NormalizedUserName = name.ToUpperInvariant(), FullName = name, IsActive = true };
        db.Users.Add(user);
        var family = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        db.RefreshTokens.Add(RefreshToken.Issue(user.Id, family, new string('c', 64), now, TimeSpan.FromDays(7), now.AddDays(30)));
        db.SaveChanges();
        return new Actor(user, jwt.CreateAccessToken(user, [role], family).Value);
    }

    private Actor Admin()
    {
        using var scope = _factory.Services.CreateScope();
        return MakeActor(scope.ServiceProvider, "rc_adm", "Admin");
    }

    private Actor Staff()
    {
        using var scope = _factory.Services.CreateScope();
        return MakeActor(scope.ServiceProvider, "rc_stf", "Staff");
    }

    private static HttpClient Client(RefundApiFactory factory, string token)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    /// <summary>The status and the message the API put in its <c>error</c> member (empty when the body carries none).</summary>
    private static async Task<(HttpStatusCode Status, string Error)> SendAsync(
        HttpClient client, HttpMethod method, string path, string? body)
    {
        using var request = new HttpRequestMessage(method, path);
        if (body is not null)
            request.Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");
        using var response = await client.SendAsync(request);
        var raw = await response.Content.ReadAsStringAsync();
        var error = string.Empty;
        if (raw.Length > 0)
        {
            try
            {
                using var json = JsonDocument.Parse(raw);
                if (json.RootElement.ValueKind == JsonValueKind.Object
                    && json.RootElement.TryGetProperty("error", out var member)
                    && member.ValueKind == JsonValueKind.String)
                    error = member.GetString() ?? string.Empty;
            }
            catch (JsonException)
            {
                // A body that is not JSON tells us nothing about the field; the status still counts.
            }
        }

        return (response.StatusCode, error);
    }

    /// <summary>
    /// Every endpoint in this pass, with the member left out of an otherwise complete body. <c>{id}</c> and
    /// <c>{id2}</c> are replaced with fresh identifiers, so no request can be refused because of state.
    /// </summary>
    public static TheoryData<string, string, string, string> MissingMembers() => new()
    {
        // Inventory: products, categories, recipes, intake, receipts, stocktakes.
        { "POST", "/api/products/{id}/track-stock", "{}", "track" },
        { "POST", "/api/products/{id}/track-stock", "{\"track\":null}", "track" },
        { "PUT", "/api/products/{id}/price", "{\"reason\":\"غلطة\"}", "price" },
        { "POST", "/api/products/{id}/movements", "{\"quantity\":5}", "type" },
        { "POST", "/api/products/{id}/movements", "{\"type\":\"Purchase\"}", "quantity" },
        { "POST", "/api/products/{id}/stock-threshold", "{}", "minStock" },
        { "POST", "/api/categories/{id}/move-products", "{}", "toCategoryId" },
        { "PUT", "/api/ingredients/{id}/unit", "{\"packName\":\"كرتونة\"}", "kind" },
        { "PUT", "/api/products/{id}/recipe/{id2}", "{}", "quantity" },
        { "POST", "/api/stock-intake/movements/{id}/correct", "{\"reason\":\"غلطة في الكمية\"}", "quantity" },
        { "POST", "/api/stock-receipts", "{\"items\":[],\"idempotencyKey\":\"rc-key-1\"}", "shiftId" },
        { "POST", "/api/stock-receipts", "{\"shiftId\":\"{id}\",\"idempotencyKey\":\"rc-key-2\",\"items\":[{\"quantity\":1,\"unitCost\":10}]}", "items[0].productId" },
        { "POST", "/api/stock-receipts", "{\"shiftId\":\"{id}\",\"idempotencyKey\":\"rc-key-3\",\"items\":[{\"productId\":\"{id2}\",\"unitCost\":10}]}", "items[0].quantity" },
        { "POST", "/api/stock-receipts", "{\"shiftId\":\"{id}\",\"idempotencyKey\":\"rc-key-4\",\"items\":[{\"productId\":\"{id2}\",\"quantity\":1}]}", "items[0].unitCost" },
        { "POST", "/api/stock-receipts/{id}/reject", "{\"reason\":\"بضاعة ناقصة\"}", "outcome" },
        { "PUT", "/api/stocktakes/{id}/counts", "{\"counts\":[{\"quantity\":0}]}", "counts[0].productId" },
        { "PUT", "/api/stocktakes/{id}/counts", "{\"counts\":[{\"productId\":\"{id2}\"}]}", "counts[0].quantity" },

        // Sales.
        { "POST", "/api/sales/quote", "{\"items\":[]}", "shiftId" },
        { "POST", "/api/sales/checkout", "{\"items\":[],\"idempotencyKey\":\"rc-key-5\"}", "shiftId" },
        { "POST", "/api/sales/quote", "{\"shiftId\":\"{id}\",\"items\":[{\"quantity\":1}]}", "items[0].productId" },
        { "POST", "/api/sales/quote", "{\"shiftId\":\"{id}\",\"items\":[{\"productId\":\"{id2}\"}]}", "items[0].quantity" },
        { "POST", "/api/sales/quote", "{\"shiftId\":\"{id}\",\"items\":[],\"discount\":{\"value\":10,\"reason\":\"خصم\"}}", "discount.type" },
        { "POST", "/api/sales/quote", "{\"shiftId\":\"{id}\",\"items\":[],\"discount\":{\"type\":\"Fixed\",\"reason\":\"خصم\"}}", "discount.value" },

        // Payments: suppliers, the treasury, the drawer, the handover, the shift open and close.
        { "POST", "/api/supplier-payments", "{\"supplierName\":\"مورد\"}", "amount" },
        { "POST", "/api/supplier-payments", "{\"supplierName\":\"مورد\",\"amount\":250}", "source" },
        { "POST", "/api/treasury/collect", "{\"reason\":\"تحصيل\"}", "amount" },
        { "POST", "/api/shifts/{id}/cash/expenses", "{\"category\":\"مشتريات للمكان\",\"reason\":\"بضاعة\"}", "amount" },
        { "POST", "/api/shifts/{id}/cash/withdrawals", "{\"category\":\"Other\",\"reason\":\"سلفة\"}", "amount" },
        { "POST", "/api/shifts/{id}/cash/withdrawals", "{\"amount\":100,\"reason\":\"سلفة\"}", "category" },
        { "POST", "/api/shifts/{id}/cash/handover/acknowledge", "{\"receivedCash\":500}", "fromShiftId" },
        { "POST", "/api/shifts/{id}/cash/handover/acknowledge", "{\"fromShiftId\":\"{id2}\"}", "receivedCash" },
        { "POST", "/api/business-days", "{}", "businessDate" },
        { "POST", "/api/business-days/{id}/shifts", "{\"openingCash\":0}", "staffUserId" },
        { "POST", "/api/business-days/{id}/shifts", "{\"staffUserId\":\"{id2}\"}", "openingCash" },
        { "POST", "/api/business-days/{id}/shifts/{id2}/close", "{\"closingReason\":\"آخر اليوم\"}", "actualCash" },

        // Sessions.
        { "POST", "/api/sessions", "{\"deviceId\":\"{id}\",\"playType\":\"Single\"}", "shiftId" },
        { "POST", "/api/sessions", "{\"shiftId\":\"{id}\",\"playType\":\"Single\"}", "deviceId" },
        { "POST", "/api/sessions", "{\"shiftId\":\"{id}\",\"deviceId\":\"{id2}\"}", "playType" },
        { "POST", "/api/sessions/{id}/complete", "{}", "endShiftId" },
        { "POST", "/api/sessions/{id}/cancel", "{\"reason\":\"Other\"}", "endShiftId" },
        { "POST", "/api/sessions/{id}/cancel", "{\"endShiftId\":\"{id2}\"}", "reason" },
        { "POST", "/api/sessions/{id}/transfer", "{\"playType\":\"Multi\"}", "newDeviceId" },
        { "POST", "/api/sessions/{id}/transfer", "{\"newDeviceId\":\"{id2}\"}", "playType" },
        { "POST", "/api/sessions/{id}/play-type", "{}", "playType" },
        { "POST", "/api/sessions/{id}/items", "{\"quantity\":1}", "productId" },
        { "POST", "/api/sessions/{id}/items", "{\"productId\":\"{id2}\"}", "quantity" },

        // Debts.
        { "POST", "/api/debts/people/payments", "{\"key\":\"أحمد\",\"note\":\"دفعة\"}", "amount" },
        { "POST", "/api/debts/{id}/payments", "{\"note\":\"دفعة\"}", "amount" },
        { "POST", "/api/manual-debts", "{\"debtorName\":\"أحمد\"}", "amount" },
        { "POST", "/api/manual-debts/{id}/settle", "{\"note\":\"سداد\"}", "amount" },
        { "POST", "/api/staff/debts/{id}/payments", "{\"note\":\"دفعة\"}", "amount" },

        // Expenses.
        { "POST", "/api/expenses", "{\"category\":\"إيجار\"}", "amount" },
        { "POST", "/api/expenses", "{\"category\":\"إيجار\",\"amount\":3000}", "source" },

        // Salaries: the monthly amount is the one member a salary cannot be recorded without.
        { "PUT", "/api/salaries/{id}", "{}", "monthlyAmount" },
        { "PUT", "/api/salaries/{id}", "{\"monthlyAmount\":null}", "monthlyAmount" },

        // Workers and their money: a name, a person, an amount, a date. Each one used to bind to nothing and carry on.
        { "POST", "/api/workers", "{}", "name" },
        { "POST", "/api/worker-withdrawals", "{\"amount\":100}", "workerId" },
        { "POST", "/api/worker-withdrawals", "{\"workerId\":\"{id}\"}", "amount" },
        { "POST", "/api/worker-withdrawals/{id}/reverse", "{}", "reason" },
        { "PUT", "/api/workers/{id}/name", "{}", "name" },
        { "PUT", "/api/workers/{id}/wage", "{}", "monthlySalary" },
        { "PUT", "/api/workers/{id}/wage", "{\"monthlySalary\":3000}", "effectiveFrom" },
        { "PUT", "/api/workers/{id}/day-rate", "{\"effectiveFrom\":\"2026-12-01\"}", "dailyRate" },
        { "PUT", "/api/workers/{id}/day-rate/end", "{}", "endsOn" },
        { "PUT", "/api/workers/{id}/days", "{\"daysWorked\":5}", "month" },
        { "PUT", "/api/workers/{id}/days", "{\"month\":\"2026-12\"}", "daysWorked" },

        // Attendance answers and the device card.
        { "POST", "/api/worker-attendance/{id}", "{}", "status" },
        { "POST", "/api/worker-attendance/{id}/move", "{\"toDay\":\"2026-12-02\"}", "fromDay" },
        { "POST", "/api/worker-attendance/{id}/move", "{\"fromDay\":\"2026-12-01\"}", "toDay" },
        { "POST", "/api/devices", "{\"category\":\"بلايستيشن\"}", "name" },
        { "POST", "/api/devices", "{\"name\":\"جهاز\"}", "category" },
        { "PUT", "/api/devices/{id}/name", "{}", "name" },
    };

    [Theory]
    [MemberData(nameof(MissingMembers))]
    public async Task A_body_that_leaves_a_required_member_out_is_refused_with_a_400_naming_it(
        string method, string path, string body, string expectedField)
    {
        var admin = Admin();
        var id = Guid.NewGuid().ToString();
        var second = Guid.NewGuid().ToString();
        var resolvedPath = path.Replace("{id2}", second).Replace("{id}", id);
        var resolvedBody = body.Replace("{id2}", second).Replace("{id}", id);

        using var client = Client(_factory, admin.Token);
        var (status, error) = await SendAsync(client, new HttpMethod(method), resolvedPath, resolvedBody);

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal($"{expectedField} is required.", error);
    }

    /// <summary>
    /// A salary of zero is a real answer - a person kept on the books without pay - so it must reach the handler instead of
    /// being refused as a missing member. A user that does not exist is then the handler's own refusal, which is what proves
    /// the request got past the contract check.
    /// </summary>
    [Fact]
    public async Task A_salary_of_zero_is_present_and_reaches_the_handler()
    {
        var admin = Admin();
        using var client = Client(_factory, admin.Token);

        var (status, error) = await SendAsync(client, HttpMethod.Put, $"/api/salaries/{Guid.NewGuid()}", "{\"monthlyAmount\":0}");

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal("Staff member not found.", error);
    }

    /// <summary>A route id of all zeros is a contract mistake, not a person, and it says so.</summary>
    [Fact]
    public async Task An_empty_salary_id_is_refused_by_name()
    {
        var admin = Admin();
        using var client = Client(_factory, admin.Token);

        var (status, error) = await SendAsync(client, HttpMethod.Put, $"/api/salaries/{Guid.Empty}", "{\"monthlyAmount\":3000}");

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal("staffUserId is required.", error);
    }

    /// <summary>
    /// The same missing member sent by a Staff token. These endpoints used to check the shift first, so a body with no
    /// shift id came back 403 Forbidden: the caller was told they lacked permission instead of being told what was
    /// missing from the body. A 403 would also make a client bug look like an account problem.
    /// </summary>
    [Theory]
    [InlineData("POST", "/api/sales/checkout", "{\"items\":[],\"idempotencyKey\":\"rc-key-6\"}", "shiftId")]
    [InlineData("POST", "/api/sales/quote", "{\"items\":[]}", "shiftId")]
    [InlineData("POST", "/api/sessions", "{\"deviceId\":\"{id}\",\"playType\":\"Single\"}", "shiftId")]
    [InlineData("POST", "/api/sessions/{id}/complete", "{}", "endShiftId")]
    [InlineData("POST", "/api/stock-receipts", "{\"items\":[],\"idempotencyKey\":\"rc-key-7\"}", "shiftId")]
    public async Task A_missing_member_is_answered_before_the_shift_check_can_turn_it_into_a_403(
        string method, string path, string body, string expectedField)
    {
        var staff = Staff();
        var id = Guid.NewGuid().ToString();
        var resolvedPath = path.Replace("{id}", id);
        var resolvedBody = body.Replace("{id}", id);

        using var client = Client(_factory, staff.Token);
        var (status, error) = await SendAsync(client, new HttpMethod(method), resolvedPath, resolvedBody);

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal($"{expectedField} is required.", error);
    }

    /// <summary>
    /// The other half of the rule: presence is not range. A zero that is genuinely wrong is still refused, and the
    /// refusal comes from the domain rule that owns it, not from this contract check.
    /// </summary>
    [Fact]
    public async Task A_zero_that_is_wrong_is_still_refused_by_its_own_rule()
    {
        var admin = Admin();
        using var client = Client(_factory, admin.Token);

        var (status, error) = await SendAsync(client, HttpMethod.Post, "/api/treasury/collect", "{\"amount\":0,\"reason\":\"تحصيل\"}");

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal("Collected amount must be greater than zero.", error);
    }

    /// <summary>
    /// Zero is a real answer for the minimum-stock threshold: it says "warn me only when nothing is left".
    /// </summary>
    [Fact]
    public async Task A_threshold_of_zero_is_accepted()
    {
        using var factory = new RefundApiFactory();
        Actor admin;
        Guid productId;

        using (var scope = factory.Services.CreateScope())
        {
            admin = MakeActor(scope.ServiceProvider, "rc_thr", "Admin");
            var db = scope.ServiceProvider.GetRequiredService<GHOSTDbContext>();
            var product = Product.CreateActive("شاي", null, null, "مشروبات", "كوب", 15m, admin.User.Id);
            db.Products.Add(product);
            await db.SaveChangesAsync();
            productId = product.Id;
        }

        using var client = Client(factory, admin.Token);
        var (status, error) = await SendAsync(client, HttpMethod.Post, $"/api/products/{productId}/stock-threshold", "{\"minStock\":0}");

        Assert.True(status == HttpStatusCode.OK, $"Expected 200, got {(int)status}: {error}");
        using var scope2 = factory.Services.CreateScope();
        var db2 = scope2.ServiceProvider.GetRequiredService<GHOSTDbContext>();
        var stored = await db2.Products.AsNoTracking().FirstAsync(p => p.Id == productId);
        Assert.Equal(0m, stored.MinStock);
    }

    /// <summary>
    /// The shift opens on an empty drawer with zero, and closes with zero counted. Both used to work and must keep
    /// working: the first shift of a fresh till opens at nothing, and a day that took nothing closes at nothing.
    /// </summary>
    [Fact]
    public async Task Opening_cash_and_counted_cash_of_zero_still_open_and_close_a_shift()
    {
        using var factory = new RefundApiFactory();
        Actor admin;
        Guid businessDayId;

        using (var scope = factory.Services.CreateScope())
        {
            admin = MakeActor(scope.ServiceProvider, "rc_shift", "Admin");
            var db = scope.ServiceProvider.GetRequiredService<GHOSTDbContext>();
            var day = new BusinessDay(new DateOnly(2201, 5, 4));
            db.BusinessDays.Add(day);
            await db.SaveChangesAsync();
            businessDayId = day.Id;
        }

        using var client = Client(factory, admin.Token);
        var opened = await SendAsync(client, HttpMethod.Post, $"/api/business-days/{businessDayId}/shifts",
            $"{{\"staffUserId\":\"{admin.User.Id}\",\"openingCash\":0}}");
        Assert.True(opened.Status == HttpStatusCode.Created, $"Expected 201, got {(int)opened.Status}: {opened.Error}");

        Guid shiftId;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<GHOSTDbContext>();
            shiftId = (await db.Shifts.AsNoTracking().SingleAsync(s => s.BusinessDayId == businessDayId)).Id;
        }

        var closed = await SendAsync(client, HttpMethod.Post, $"/api/business-days/{businessDayId}/shifts/{shiftId}/close",
            "{\"actualCash\":0}");
        Assert.True(closed.Status == HttpStatusCode.OK, $"Expected 200, got {(int)closed.Status}: {closed.Error}");
    }

    /// <summary>
    /// A sale body that sends everything still prices the sale: the members this pass made nullable are read and reach
    /// the handler, and the optional ones (a special price, carried items, the amount received) stay optional. The quote
    /// endpoint is used because it writes nothing: a real checkout opens a SQL transaction the in-memory provider cannot
    /// take, so it is exercised on the scratch database, not here.
    /// </summary>
    [Fact]
    public async Task A_complete_sale_body_is_still_priced()
    {
        using var factory = new RefundApiFactory();
        Actor admin;
        Guid shiftId, productId;

        using (var scope = factory.Services.CreateScope())
        {
            admin = MakeActor(scope.ServiceProvider, "rc_sale", "Admin");
            var db = scope.ServiceProvider.GetRequiredService<GHOSTDbContext>();
            var day = new BusinessDay(new DateOnly(2201, 6, 1));
            var shift = day.OpenShift(admin.User.Id, 100m);
            db.BusinessDays.Add(day);
            var product = Product.CreateActive("كولا", null, null, "مشروبات", "علبة", 20m, admin.User.Id);
            product.ApplyMovement(StockMovementType.Purchase, 10, admin.User.Id, "seed", unitCost: 12m);
            db.Products.Add(product);
            await db.SaveChangesAsync();
            shiftId = shift.Id;
            productId = product.Id;
        }

        using var client = Client(factory, admin.Token);
        var body = $"{{\"shiftId\":\"{shiftId}\",\"items\":[{{\"productId\":\"{productId}\",\"quantity\":2}}]," +
                   "\"discount\":{\"type\":\"Fixed\",\"value\":4,\"reason\":\"خصم العميل\"}}";
        using var response = await client.PostAsync("/api/sales/quote", new StringContent(body, System.Text.Encoding.UTF8, "application/json"));
        var raw = await response.Content.ReadAsStringAsync();

        Assert.True(response.StatusCode == HttpStatusCode.OK, $"Expected 200, got {(int)response.StatusCode}: {raw}");
        using var json = JsonDocument.Parse(raw);
        Assert.Equal(40m, json.RootElement.GetProperty("subtotal").GetDecimal());
        Assert.Equal(4m, json.RootElement.GetProperty("discountAmount").GetDecimal());
        Assert.Equal(36m, json.RootElement.GetProperty("total").GetDecimal());
    }

    /// <summary>
    /// A counted zero is a real answer on a stocktake: the shelf is empty. Only a missing number is refused.
    /// </summary>
    [Fact]
    public async Task A_counted_zero_is_accepted_on_a_stocktake()
    {
        using var factory = new RefundApiFactory();
        Actor admin;
        Guid productId;

        using (var scope = factory.Services.CreateScope())
        {
            admin = MakeActor(scope.ServiceProvider, "rc_cnt", "Admin");
            var db = scope.ServiceProvider.GetRequiredService<GHOSTDbContext>();
            var product = Product.CreateActive("شيبسي", null, null, "سناكس", "كيس", 10m, admin.User.Id);
            product.ApplyMovement(StockMovementType.Purchase, 6, admin.User.Id, "seed", unitCost: 7m);
            db.Products.Add(product);
            await db.SaveChangesAsync();
            productId = product.Id;
        }

        using var client = Client(factory, admin.Token);
        var started = await SendAsync(client, HttpMethod.Post, "/api/stocktakes", null);
        Assert.True(started.Status == HttpStatusCode.Created, $"Expected 201, got {(int)started.Status}: {started.Error}");

        Guid stocktakeId;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<GHOSTDbContext>();
            stocktakeId = (await db.Stocktakes.AsNoTracking().SingleAsync()).Id;
        }

        using var response = await client.PutAsync($"/api/stocktakes/{stocktakeId}/counts",
            new StringContent($"{{\"counts\":[{{\"productId\":\"{productId}\",\"quantity\":0}}]}}",
                System.Text.Encoding.UTF8, "application/json"));
        var raw = await response.Content.ReadAsStringAsync();

        Assert.True(response.StatusCode == HttpStatusCode.OK, $"Expected 200, got {(int)response.StatusCode}: {raw}");
        using var json = JsonDocument.Parse(raw);
        var counted = json.RootElement.GetProperty("items").EnumerateArray()
            .Single(i => i.GetProperty("productId").GetGuid() == productId)
            .GetProperty("countedQuantity");
        Assert.Equal(0m, counted.GetDecimal());
    }

    /// <summary>
    /// An expense body without covered months still covers one month. This records what the API does today so a later
    /// change to the default is caught here instead of on the owner's monthly view.
    /// </summary>
    [Fact]
    public async Task An_expense_without_covered_months_covers_one_month()
    {
        using var factory = new RefundApiFactory();
        Actor admin;

        using (var scope = factory.Services.CreateScope())
            admin = MakeActor(scope.ServiceProvider, "rc_exp", "Admin");

        using var client = Client(factory, admin.Token);
        var (status, error) = await SendAsync(client, HttpMethod.Post, "/api/expenses",
            "{\"category\":\"إيجار\",\"amount\":3000,\"source\":\"Outside\",\"note\":\"إيجار الشهر\"}");

        Assert.True(status == HttpStatusCode.Created, $"Expected 201, got {(int)status}: {error}");

        using var scope2 = factory.Services.CreateScope();
        var db = scope2.ServiceProvider.GetRequiredService<GHOSTDbContext>();
        var stored = await db.ExpenseEntries.AsNoTracking().OrderByDescending(e => e.CreatedAt).FirstAsync();
        Assert.Equal(1, stored.CoveredMonths);
    }
    /// <summary>
    /// The two read-only controllers in this pass take no body, so their contract is the query string: a range that is
    /// backwards or wider than the cap, and a kind outside the four the timeline serves, are refused with a 400 that
    /// says which one, instead of an empty page that reads like "there was nothing that day".
    /// </summary>
    [Theory]
    [InlineData("/api/attendance/timeline?from=2026-12-05T00:00:00Z&to=2026-12-01T00:00:00Z", "'from' must be before 'to'.")]
    [InlineData("/api/attendance/timeline?from=2026-01-01T00:00:00Z&to=2026-12-01T00:00:00Z", "The range cannot exceed 62 days.")]
    [InlineData("/api/attendance/timeline?kind=everything", "kind must be one of: all, auth, shift, sale, change.")]
    [InlineData("/api/attendance/staff?from=2026-12-05T00:00:00Z&to=2026-12-01T00:00:00Z", "'from' must be before 'to'.")]
    [InlineData("/api/attendance/shifts?from=2026-01-01T00:00:00Z&to=2026-12-01T00:00:00Z", "The range cannot exceed 62 days.")]
    public async Task An_attendance_query_that_cannot_be_served_says_which_part_is_wrong(string path, string expectedError)
    {
        var admin = Admin();
        using var client = Client(_factory, admin.Token);

        var (status, error) = await SendAsync(client, HttpMethod.Get, path, null);

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal(expectedError, error);
    }

    /// <summary>No query at all is a real request: the last day, every kind. It answers 200, not a refusal.</summary>
    [Fact]
    public async Task An_attendance_timeline_with_no_query_answers_the_last_day()
    {
        var admin = Admin();
        using var client = Client(_factory, admin.Token);

        var (status, error) = await SendAsync(client, HttpMethod.Get, "/api/attendance/timeline", null);

        Assert.True(status == HttpStatusCode.OK, $"Expected 200, got {(int)status}: {error}");
    }

    /// <summary>
    /// A shift id that names nothing is a 404 with a plain message, never a 500 and never somebody else's shift. The
    /// all-zero id is the case a client sends when it forgot to fill the field in.
    /// </summary>
    [Fact]
    public async Task A_shift_id_that_names_nothing_is_a_404_and_not_a_server_error()
    {
        var admin = Admin();
        using var client = Client(_factory, admin.Token);

        var (emptyStatus, emptyError) = await SendAsync(client, HttpMethod.Get, $"/api/shifts/{Guid.Empty}", null);
        var (randomStatus, randomError) = await SendAsync(client, HttpMethod.Get, $"/api/shifts/{Guid.NewGuid()}", null);

        Assert.Equal(HttpStatusCode.NotFound, emptyStatus);
        Assert.Equal("Not found.", emptyError);
        Assert.Equal(HttpStatusCode.NotFound, randomStatus);
        Assert.Equal("Not found.", randomError);
    }

    /// <summary>A status outside the enum is a request mistake, and the model binder refuses it as one.</summary>
    [Fact]
    public async Task A_shift_status_outside_the_enum_is_refused()
    {
        var admin = Admin();
        using var client = Client(_factory, admin.Token);

        var (status, _) = await SendAsync(client, HttpMethod.Get, "/api/shifts?status=AlmostOpen", null);

        Assert.Equal(HttpStatusCode.BadRequest, status);
    }
}
