using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using GHOST.API.Authentication;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Infrastructure.Identity;
using GHOST.Infrastructure.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace GHOST.Tests.Api;

public sealed class CashierReadScopeFactory : WebApplicationFactory<Program>
{
    private readonly string _dbName = "cashier-read-scope-api-" + Guid.NewGuid().ToString("N");

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:DefaultConnection", "Server=localhost;Database=GHOST_IT_API_UNUSED;Trusted_Connection=True;TrustServerCertificate=True");
        builder.UseSetting("Authentication:Jwt:Issuer", "ghost-test");
        builder.UseSetting("Authentication:Jwt:Audience", "ghost-test");
        builder.UseSetting("Authentication:Jwt:SigningKey", new string('k', 48));
        builder.UseSetting("Authentication:Jwt:AccessTokenLifetimeMinutes", "30");
        builder.UseSetting("Logging:File:Directory", Path.Combine(Path.GetTempPath(), "ghost-api-test-logs"));

        builder.ConfigureServices(services =>
        {
            foreach (var d in services.Where(d => d.ServiceType == typeof(DbContextOptions<GHOSTDbContext>)
                                                  || d.ServiceType == typeof(DbContextOptions)
                                                  || (d.ServiceType.IsGenericType && d.ServiceType.GenericTypeArguments.Contains(typeof(GHOSTDbContext)))).ToList())
                services.Remove(d);
            foreach (var d in services.Where(d => d.ServiceType == typeof(IHostedService)).ToList())
                services.Remove(d);

            services.AddDbContext<GHOSTDbContext>(o => o
                .UseInMemoryDatabase(_dbName)
                .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.InMemoryEventId.TransactionIgnoredWarning)));
        });
    }
}

/// <summary>
/// What a cashier may read of other people's money, over the real HTTP API, against the owner's role rules of
/// 29 Nov - 15 Dec 2026:
/// (1) a debt is answered for the person the cashier names - "staff search a person's name and see only how much he
/// owes - no register, no list of all debtors" (4 Dec 2026) - so the register itself is not his to read;
/// (2) the drawer entries he reads are the ones he recorded himself (1 Dec 2026: "staff see their own withdrawals"),
/// while an expense the Admin paid from the same drawer is a drawer movement the blind rule keeps from him.
/// </summary>
public sealed class CashierReadScopeTests
{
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
        db.RefreshTokens.Add(RefreshToken.Issue(user.Id, family, new string('a', 64), now, TimeSpan.FromDays(7), now.AddDays(30)));
        var token = jwt.CreateAccessToken(user, [role], family).Value;
        db.SaveChanges();
        return new Actor(user, token);
    }

    private static HttpClient Client(CashierReadScopeFactory factory, string? token)
    {
        var client = factory.CreateClient();
        if (token is not null) client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    private sealed record Seeded(string StaffToken, string AdminToken, Guid ShiftId, Guid RidaId);

    /// <summary>
    /// One open drawer with two customers who owe (رضا 60 on a 100 invoice paid 40, سلمى 90 on a 100 invoice paid 10),
    /// the cashier's own 11 advance, and a 300 expense the Admin paid from the same drawer.
    /// </summary>
    private static Seeded Seed(CashierReadScopeFactory factory)
    {
        using var scope = factory.Services.CreateScope();
        var sp = scope.ServiceProvider;
        var db = sp.GetRequiredService<GHOSTDbContext>();
        var admin = MakeActor(sp, "adm", "Admin");
        var staff = MakeActor(sp, "stf", "Staff");

        var day = new BusinessDay(new DateOnly(2200, 4, 1));
        var shift = day.OpenShift(staff.User.Id, 500m);
        db.BusinessDays.Add(day);

        var cola = Product.CreateActive("كولا", null, null, "مشروبات", "علبة", 100m, admin.User.Id);
        cola.ApplyMovement(StockMovementType.Purchase, 20m, admin.User.Id, "رصيد", unitCost: 1m);
        db.Products.Add(cola);

        var rida = Customer.Create("رضا", null, admin.User.Id);
        var salma = Customer.Create("سلمى", null, admin.User.Id);
        db.Customers.AddRange(rida, salma);

        db.Sales.Add(Sale.CheckoutCash(shift, staff.User.Id, "GS-1", new[] { new Sale.ProductLine(cola, 1m) }, null, null, "k1",
            amountReceived: 40m, debtCustomerName: "رضا", customerId: rida.Id, allowDebt: true));
        db.Sales.Add(Sale.CheckoutCash(shift, staff.User.Id, "GS-2", new[] { new Sale.ProductLine(cola, 1m) }, null, null, "k2",
            amountReceived: 10m, debtCustomerName: "سلمى", customerId: salma.Id, allowDebt: true));

        // The cashier's own advance, and an expense the Admin recorded on the same drawer.
        shift.RecordCash(CashTransactionType.Withdrawal, CashDirection.Out, 11m, staff.User.Id, reason: "سلفة", category: "Advance");
        shift.RecordCash(CashTransactionType.Expense, CashDirection.Out, 300m, admin.User.Id, reason: "إيجار", category: "Rent");

        db.SaveChanges();
        return new Seeded(staff.Token, admin.Token, shift.Id, rida.Id);
    }

    [Fact]
    public async Task The_cashier_cannot_read_the_whole_debt_register()
    {
        using var factory = new CashierReadScopeFactory();
        var seeded = Seed(factory);
        using var client = Client(factory, seeded.StaffToken);

        // No name asked. The register is the list of everyone who owes, which is not what a cashier is allowed to read.
        var register = await client.GetAsync("/api/staff/debts");
        Assert.Equal(HttpStatusCode.BadRequest, register.StatusCode);
    }

    [Fact]
    public async Task The_cashier_reads_only_the_debt_of_the_person_he_names()
    {
        using var factory = new CashierReadScopeFactory();
        var seeded = Seed(factory);
        using var client = Client(factory, seeded.StaffToken);

        var asked = await client.GetAsync("/api/staff/debts?search=" + Uri.EscapeDataString("رضا"));
        Assert.Equal(HttpStatusCode.OK, asked.StatusCode);
        using var document = JsonDocument.Parse(await asked.Content.ReadAsStringAsync());
        var rows = document.RootElement.GetProperty("items").EnumerateArray().ToList();

        var row = Assert.Single(rows);
        Assert.Equal(seeded.RidaId, row.GetProperty("customerId").GetGuid());
        Assert.Equal(60m, row.GetProperty("remaining").GetDecimal());
        // The same three fields the staff view always had: who, and how much is left. No history, no invoice lines.
        Assert.Equal(new[] { "customerId", "customerName", "remaining" },
            row.EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray());
    }

    private sealed record Debtors(string StaffToken, string AdminToken, Guid ShiftId, Dictionary<string, Guid> People);

    /// <summary>
    /// One open drawer and the named people on it, each with one invoice that still owes the amount given (0 is a person who
    /// paid in full). The names are chosen by the test so a fragment can fit several of them.
    /// </summary>
    private static Debtors SeedDebtors(CashierReadScopeFactory factory, params (string Name, decimal Owes)[] people)
    {
        using var scope = factory.Services.CreateScope();
        var sp = scope.ServiceProvider;
        var db = sp.GetRequiredService<GHOSTDbContext>();
        var admin = MakeActor(sp, "adm", "Admin");
        var staff = MakeActor(sp, "stf", "Staff");

        var day = new BusinessDay(new DateOnly(2200, 6, 1));
        var shift = day.OpenShift(staff.User.Id, 500m);
        db.BusinessDays.Add(day);
        var cola = Product.CreateActive("كولا", null, null, "مشروبات", "علبة", 100m, admin.User.Id);
        cola.ApplyMovement(StockMovementType.Purchase, 200m, admin.User.Id, "رصيد", unitCost: 1m);
        db.Products.Add(cola);

        var ids = new Dictionary<string, Guid>();
        var n = 0;
        foreach (var (name, owes) in people)
        {
            var person = Customer.Create(name, null, admin.User.Id);
            db.Customers.Add(person);
            ids[name] = person.Id;
            db.Sales.Add(Sale.CheckoutCash(shift, staff.User.Id, $"GS-P{n:00}", new[] { new Sale.ProductLine(cola, 1m) },
                null, null, $"k-p{n:00}", amountReceived: 100m - owes, debtCustomerName: person.Name, customerId: person.Id, allowDebt: true));
            n++;
        }
        db.SaveChanges();
        return new Debtors(staff.Token, admin.Token, shift.Id, ids);
    }

    [Fact]
    public async Task Several_people_by_the_same_name_answer_with_their_names_and_no_balance()
    {
        using var factory = new CashierReadScopeFactory();
        var seeded = SeedDebtors(factory, ("رضا", 60m), ("رضوى", 40m));
        using var client = Client(factory, seeded.StaffToken);

        var answer = await client.GetAsync("/api/staff/debts?search=" + Uri.EscapeDataString("رض"));
        Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
        using var document = JsonDocument.Parse(await answer.Content.ReadAsStringAsync());

        // Owner, 20 Dec 2026: more than one person by that name is a list of names to pick from, with no figure in it.
        Assert.True(document.RootElement.GetProperty("needsChoice").GetBoolean());
        var rows = document.RootElement.GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(2, rows.Count);
        Assert.All(rows, r => Assert.False(r.TryGetProperty("remaining", out _), "no balance before a person is picked"));
        Assert.All(rows, r => Assert.False(string.IsNullOrWhiteSpace(r.GetProperty("customerName").GetString())));
    }

    [Fact]
    public async Task A_single_letter_that_fits_several_people_answers_names_only()
    {
        using var factory = new CashierReadScopeFactory();
        var seeded = SeedDebtors(factory, ("رضا", 60m), ("رضوى", 40m), ("سلمى", 10m));
        using var client = Client(factory, seeded.StaffToken);

        // One letter is how the register used to be read a page at a time. It still finds people, and it still answers with
        // nothing but their names.
        var answer = await client.GetAsync("/api/staff/debts?search=" + Uri.EscapeDataString("ر"));
        Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
        using var document = JsonDocument.Parse(await answer.Content.ReadAsStringAsync());
        Assert.True(document.RootElement.GetProperty("needsChoice").GetBoolean());
        var rows = document.RootElement.GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(2, rows.Count);
        Assert.All(rows, r => Assert.False(r.TryGetProperty("remaining", out _), "no balance before a person is picked"));
    }

    [Fact]
    public async Task One_person_answers_with_his_balance_and_no_choice()
    {
        using var factory = new CashierReadScopeFactory();
        var seeded = SeedDebtors(factory, ("رضا", 60m), ("سلمى", 90m));
        using var client = Client(factory, seeded.StaffToken);

        var answer = await client.GetAsync("/api/staff/debts?search=" + Uri.EscapeDataString("سلمى"));
        Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
        using var document = JsonDocument.Parse(await answer.Content.ReadAsStringAsync());
        Assert.False(document.RootElement.GetProperty("needsChoice").GetBoolean());
        var row = Assert.Single(document.RootElement.GetProperty("items").EnumerateArray());
        Assert.Equal(90m, row.GetProperty("remaining").GetDecimal());
    }

    [Fact]
    public async Task The_person_picked_is_read_alone_by_his_id()
    {
        using var factory = new CashierReadScopeFactory();
        var seeded = SeedDebtors(factory, ("رضا", 60m), ("سلمى", 90m), ("مسدد", 0m));
        using var client = Client(factory, seeded.StaffToken);

        // The second step of the chooser: the balance of the person the cashier picked, and the same three fields as before.
        var answer = await client.GetAsync($"/api/staff/debts/{seeded.People["رضا"]}");
        Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
        using var document = JsonDocument.Parse(await answer.Content.ReadAsStringAsync());
        Assert.Equal(60m, document.RootElement.GetProperty("remaining").GetDecimal());
        Assert.Equal(new[] { "customerId", "customerName", "remaining" },
            document.RootElement.EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray());

        // A person who paid in full has no open debt: not an error, an empty answer.
        var settled = await client.GetAsync($"/api/staff/debts/{seeded.People["مسدد"]}");
        Assert.Equal(HttpStatusCode.NotFound, settled.StatusCode);

        // The Admin's own read of the same person is unchanged.
        using var admin = Client(factory, seeded.AdminToken);
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync($"/api/staff/debts/{seeded.People["سلمى"]}")).StatusCode);
    }

    [Fact]
    public async Task A_search_made_only_of_marks_is_refused_the_same_way_as_no_name()
    {
        using var factory = new CashierReadScopeFactory();
        var seeded = Seed(factory);
        using var client = Client(factory, seeded.StaffToken);

        var blank = await client.GetAsync("/api/staff/debts");
        Assert.Equal(HttpStatusCode.BadRequest, blank.StatusCode);
        using var blankDocument = JsonDocument.Parse(await blank.Content.ReadAsStringAsync());
        var blankError = blankDocument.RootElement.GetProperty("error").GetString();

        // Tatweel and diacritics are what folding drops, so a search made only of them is no name at all: it is refused,
        // not answered with an empty list that reads as "this person owes nothing".
        // A LIKE wildcard is not a name either: "%" or "_" would otherwise be read by the query as "any name with two words".
        foreach (var marks in new[] { "\u0640\u0640\u0640", "\u064B\u064C\u064D", "\u200B\u200F", "%", "_", "%_" })
        {
            var answer = await client.GetAsync("/api/staff/debts?search=" + Uri.EscapeDataString(marks));
            Assert.Equal(HttpStatusCode.BadRequest, answer.StatusCode);
            using var document = JsonDocument.Parse(await answer.Content.ReadAsStringAsync());
            Assert.Equal(blankError, document.RootElement.GetProperty("error").GetString());
        }
    }

    [Fact]
    public async Task More_people_who_owe_than_one_answer_may_carry_is_refused_rather_than_cut_short()
    {
        using var factory = new CashierReadScopeFactory();
        string staffToken;
        using (var scope = factory.Services.CreateScope())
        {
            var sp = scope.ServiceProvider;
            var db = sp.GetRequiredService<GHOSTDbContext>();
            var admin = MakeActor(sp, "adm", "Admin");
            var staff = MakeActor(sp, "stf", "Staff");
            staffToken = staff.Token;

            var day = new BusinessDay(new DateOnly(2200, 4, 2));
            var shift = day.OpenShift(staff.User.Id, 500m);
            db.BusinessDays.Add(day);
            var cola = Product.CreateActive("كولا", null, null, "مشروبات", "علبة", 100m, admin.User.Id);
            cola.ApplyMovement(StockMovementType.Purchase, 200m, admin.User.Id, "رصيد", unitCost: 1m);
            db.Products.Add(cola);

            // One more person who owes than one answer may carry (fifty), all sharing the name word the cashier types.
            for (var i = 0; i <= 50; i++)
            {
                var person = Customer.Create($"مدين أ{i:00}", null, admin.User.Id);
                db.Customers.Add(person);
                db.Sales.Add(Sale.CheckoutCash(shift, staff.User.Id, $"GS-CAP-{i:00}", new[] { new Sale.ProductLine(cola, 1m) },
                    null, null, $"k-cap-{i:00}", amountReceived: 40m, debtCustomerName: person.Name, customerId: person.Id, allowDebt: true));
            }
            db.SaveChanges();
        }

        using var client = Client(factory, staffToken);
        var answer = await client.GetAsync("/api/staff/debts?search=" + Uri.EscapeDataString("مدين"));

        // A cut answer would hide debtors with nothing on the screen to say so. The cashier is asked for the full name instead.
        Assert.Equal(HttpStatusCode.BadRequest, answer.StatusCode);
        using var document = JsonDocument.Parse(await answer.Content.ReadAsStringAsync());
        Assert.Contains("Type the full name", document.RootElement.GetProperty("error").GetString());
    }

    [Fact]
    public async Task The_cashier_reads_the_drawer_entries_he_recorded_and_not_the_admin_expense_on_the_same_shift()
    {
        using var factory = new CashierReadScopeFactory();
        var seeded = Seed(factory);
        using var client = Client(factory, seeded.StaffToken);

        var response = await client.GetAsync($"/api/shifts/{seeded.ShiftId}/cash/withdrawals");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var rows = document.RootElement.EnumerateArray().ToList();

        var row = Assert.Single(rows);
        Assert.Equal("Withdrawal", row.GetProperty("type").GetString());
        Assert.Equal(11m, row.GetProperty("amount").GetDecimal());
    }

    [Fact]
    public async Task The_admin_still_reads_every_drawer_entry_of_the_same_shift()
    {
        using var factory = new CashierReadScopeFactory();
        var seeded = Seed(factory);
        using var client = Client(factory, seeded.AdminToken);

        var response = await client.GetAsync($"/api/shifts/{seeded.ShiftId}/cash/withdrawals");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var rows = document.RootElement.EnumerateArray().ToList();

        Assert.Equal(2, rows.Count);
        Assert.Contains(rows, r => r.GetProperty("amount").GetDecimal() == 11m);
        Assert.Contains(rows, r => r.GetProperty("amount").GetDecimal() == 300m);
    }
}
