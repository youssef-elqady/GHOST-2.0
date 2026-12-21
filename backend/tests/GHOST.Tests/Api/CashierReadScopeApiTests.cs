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

    [Fact]
    public async Task A_single_letter_or_a_name_fragment_answers_nobody()
    {
        using var factory = new CashierReadScopeFactory();
        var seeded = Seed(factory);
        using var client = Client(factory, seeded.StaffToken);

        // A letter on its own, and a piece of each name in the register. Both used to come back with up to fifty debtors,
        // which is the register read one keystroke at a time.
        foreach (var fragment in new[] { "ر", "رض", "سل", "لم" })
        {
            var answer = await client.GetAsync("/api/staff/debts?search=" + Uri.EscapeDataString(fragment));
            Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
            using var document = JsonDocument.Parse(await answer.Content.ReadAsStringAsync());
            Assert.Empty(document.RootElement.GetProperty("items").EnumerateArray());
        }

        // The whole name still answers: the rule is against fragments, not against the cashier reading the person he names.
        var named = await client.GetAsync("/api/staff/debts?search=" + Uri.EscapeDataString("سلمى"));
        Assert.Equal(HttpStatusCode.OK, named.StatusCode);
        using var namedDocument = JsonDocument.Parse(await named.Content.ReadAsStringAsync());
        Assert.Single(namedDocument.RootElement.GetProperty("items").EnumerateArray());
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
