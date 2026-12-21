using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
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

public sealed class CashierWithdrawalScopeFactory : WebApplicationFactory<Program>
{
    private readonly string _dbName = "cashier-withdrawal-scope-api-" + Guid.NewGuid().ToString("N");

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
/// The four cases the owner named for the cashier permission review, on the withdrawal and expense paths, over the real
/// HTTP API and never through a screen:
/// (2) a cashier cannot record a withdrawal in another person's name, nor attach cash to another person's shift;
/// (3) there is no route that edits or deletes a drawer entry - the only undo is a reversal, and that is the Admin's;
/// (4) each route refuses the cashier directly, with the status the policy gives, when it is called with no screen in front;
/// and the Admin's own reads and writes on the same routes are unchanged, proven by the same tests.
/// </summary>
public sealed class CashierWithdrawalScopeTests
{
    private sealed record Actor(ApplicationUser User, string Token);

    private sealed record Seeded(Actor Admin, Actor Cashier, Actor Other, Actor NoRole, Guid CashierShiftId, Guid OtherShiftId);

    private static Actor MakeActor(IServiceProvider sp, string prefix, string? role, bool active = true)
    {
        var db = sp.GetRequiredService<GHOSTDbContext>();
        var jwt = sp.GetRequiredService<JwtTokenService>();
        var name = prefix + "_" + Guid.NewGuid().ToString("N")[..8];
        var user = new ApplicationUser { UserName = name, NormalizedUserName = name.ToUpperInvariant(), FullName = name, IsActive = active };
        db.Users.Add(user);
        var family = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        db.RefreshTokens.Add(RefreshToken.Issue(user.Id, family, new string('a', 64), now, TimeSpan.FromDays(7), now.AddDays(30)));
        var token = jwt.CreateAccessToken(user, role is null ? [] : [role], family).Value;
        return new Actor(user, token);
    }

    private static HttpClient Client(CashierWithdrawalScopeFactory factory, string? token)
    {
        var client = factory.CreateClient();
        if (token is not null) client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    /// <summary>
    /// Two people: the cashier with an open drawer holding 500, and a second staff member whose shift is closed, so it is
    /// a real other person's shift and not a second open till. Plus an Admin and a user with no role at all.
    /// </summary>
    private static Seeded Seed(CashierWithdrawalScopeFactory factory)
    {
        using var scope = factory.Services.CreateScope();
        var sp = scope.ServiceProvider;
        var db = sp.GetRequiredService<GHOSTDbContext>();
        var admin = MakeActor(sp, "adm", "Admin");
        var cashier = MakeActor(sp, "csh", "Staff");
        var other = MakeActor(sp, "oth", "Staff");
        var noRole = MakeActor(sp, "nor", null);

        var day = new BusinessDay(new DateOnly(2200, 5, 1));
        var shift = day.OpenShift(cashier.User.Id, 500m);
        db.BusinessDays.Add(day);

        var otherDay = new BusinessDay(new DateOnly(2200, 5, 2));
        var otherShift = otherDay.OpenShift(other.User.Id, 0m);
        otherShift.Close(0m, null);
        db.BusinessDays.Add(otherDay);

        // An expense the Admin paid from the cashier's drawer, so the Admin's own read has something the cashier's must not.
        shift.RecordCash(CashTransactionType.Expense, CashDirection.Out, 300m, admin.User.Id, reason: "إيجار", category: "Rent");

        db.SaveChanges();
        return new Seeded(admin, cashier, other, noRole, shift.Id, otherShift.Id);
    }

    private static Task<HttpResponseMessage> Withdraw(HttpClient client, Guid shiftId, decimal amount, Guid? beneficiary, string key) =>
        WithdrawAs(client, shiftId, amount, 1, beneficiary, key);

    /// <summary>1 is Advance (the only kind that records a beneficiary), 2 is Other (where the handler discards it).</summary>
    private static Task<HttpResponseMessage> WithdrawAs(HttpClient client, Guid shiftId, decimal amount, int category, Guid? beneficiary, string key) =>
        client.PostAsJsonAsync($"/api/shifts/{shiftId}/cash/withdrawals", new
        {
            amount,
            category,
            reason = "سلفة",
            beneficiaryUserId = beneficiary,
            idempotencyKey = key
        });

    [Fact]
    public async Task A_cashier_cannot_record_a_withdrawal_in_another_persons_name()
    {
        using var factory = new CashierWithdrawalScopeFactory();
        var seeded = Seed(factory);
        using var client = Client(factory, seeded.Cashier.Token);

        // Owner, 20 Dec 2026: naming another employee is refused outright and nothing is written - it is not quietly
        // re-pointed at the cashier who asked.
        var named = await Withdraw(client, seeded.CashierShiftId, 50m, seeded.Other.User.Id, "case2-name");
        Assert.Equal(HttpStatusCode.Forbidden, named.StatusCode);

        using (var verify = factory.Services.CreateScope())
        {
            var db = verify.ServiceProvider.GetRequiredService<GHOSTDbContext>();
            Assert.False(await db.CashTransactions.AsNoTracking().AnyAsync(t => t.IdempotencyKey == "case2-name"));
            Assert.False(await db.CashTransactions.AsNoTracking()
                .AnyAsync(t => t.ShiftId == seeded.CashierShiftId && t.Type == CashTransactionType.Withdrawal));
        }

        // His own advance is still his to take, and it binds to him.
        var own = await Withdraw(client, seeded.CashierShiftId, 50m, seeded.Cashier.User.Id, "case2-own");
        Assert.Equal(HttpStatusCode.Created, own.StatusCode);
        using (var verify = factory.Services.CreateScope())
        {
            var db = verify.ServiceProvider.GetRequiredService<GHOSTDbContext>();
            var row = await db.CashTransactions.AsNoTracking().SingleAsync(t => t.IdempotencyKey == "case2-own");
            Assert.Equal(seeded.Cashier.User.Id, row.CreatedById);
            Assert.Equal(seeded.Cashier.User.Id, row.BeneficiaryUserId);
        }
    }

    [Fact]
    public async Task An_empty_beneficiary_is_the_cashiers_own_and_is_not_refused()
    {
        using var factory = new CashierWithdrawalScopeFactory();
        var seeded = Seed(factory);
        using var client = Client(factory, seeded.Cashier.Token);

        // Owner, 21 Dec 2026: an empty GUID is how "nobody named" arrives from a client that always sends the field. It is not
        // a person, so the withdrawal is the cashier's own and is recorded, with the system naming him as the beneficiary.
        var own = await Withdraw(client, seeded.CashierShiftId, 25m, Guid.Empty, "empty-guid-own");
        Assert.Equal(HttpStatusCode.Created, own.StatusCode);

        using var verify = factory.Services.CreateScope();
        var db = verify.ServiceProvider.GetRequiredService<GHOSTDbContext>();
        var row = await db.CashTransactions.AsNoTracking().SingleAsync(t => t.IdempotencyKey == "empty-guid-own");
        Assert.Equal(seeded.Cashier.User.Id, row.CreatedById);
        Assert.Equal(seeded.Cashier.User.Id, row.BeneficiaryUserId);
    }

    [Fact]
    public async Task A_withdrawal_naming_another_person_is_refused_in_every_category()
    {
        using var factory = new CashierWithdrawalScopeFactory();
        var seeded = Seed(factory);
        using var client = Client(factory, seeded.Cashier.Token);

        // Owner, 21 Dec 2026: the refusal is not narrowed to advances. An "other" withdrawal throws the beneficiary away, and
        // naming a person there is still refused outright, because a request that names another employee is not his to make.
        var other = await WithdrawAs(client, seeded.CashierShiftId, 30m, 2, seeded.Other.User.Id, "other-category-named");
        Assert.Equal(HttpStatusCode.Forbidden, other.StatusCode);

        using var verify = factory.Services.CreateScope();
        var db = verify.ServiceProvider.GetRequiredService<GHOSTDbContext>();
        Assert.False(await db.CashTransactions.AsNoTracking().AnyAsync(t => t.IdempotencyKey == "other-category-named"));
    }

    [Fact]
    public async Task A_cashier_cannot_attach_cash_to_another_persons_shift()
    {
        using var factory = new CashierWithdrawalScopeFactory();
        var seeded = Seed(factory);
        using var client = Client(factory, seeded.Cashier.Token);

        var withdrawal = await Withdraw(client, seeded.OtherShiftId, 40m, null, "case2-other-shift-w");
        Assert.Equal(HttpStatusCode.Forbidden, withdrawal.StatusCode);

        var expense = await client.PostAsJsonAsync($"/api/shifts/{seeded.OtherShiftId}/cash/expenses", new
        {
            amount = 25m,
            category = "مشتريات للمكان",
            reason = "أكياس",
            idempotencyKey = "case2-other-shift-e"
        });
        Assert.Equal(HttpStatusCode.Forbidden, expense.StatusCode);

        // Nothing was written on the other person's shift by either attempt (its own opening balance aside).
        using var verify = factory.Services.CreateScope();
        var db = verify.ServiceProvider.GetRequiredService<GHOSTDbContext>();
        var onOtherShift = await db.CashTransactions.AsNoTracking()
            .CountAsync(t => t.ShiftId == seeded.OtherShiftId && t.Type != CashTransactionType.OpeningBalance);
        Assert.Equal(0, onOtherShift);
        Assert.False(await db.CashTransactions.AsNoTracking().AnyAsync(t => t.IdempotencyKey == "case2-other-shift-w" || t.IdempotencyKey == "case2-other-shift-e"));
    }

    private static Task<HttpResponseMessage> Send(HttpClient client, (HttpMethod Method, string Path) probe)
    {
        var request = new HttpRequestMessage(probe.Method, probe.Path);
        if (probe.Method != HttpMethod.Delete) request.Content = JsonContent.Create(new { amount = 1m, reason = "x" });
        return client.SendAsync(request);
    }

    [Fact]
    public async Task No_route_edits_or_deletes_a_drawer_entry()
    {
        using var factory = new CashierWithdrawalScopeFactory();
        var seeded = Seed(factory);

        var entryId = Guid.NewGuid();
        var probes = new (HttpMethod Method, string Path)[]
        {
            (HttpMethod.Put, $"/api/shifts/{seeded.CashierShiftId}/cash/withdrawals"),
            (HttpMethod.Patch, $"/api/shifts/{seeded.CashierShiftId}/cash/withdrawals"),
            (HttpMethod.Delete, $"/api/shifts/{seeded.CashierShiftId}/cash/withdrawals"),
            (HttpMethod.Put, $"/api/shifts/{seeded.CashierShiftId}/cash/withdrawals/{entryId}"),
            (HttpMethod.Patch, $"/api/shifts/{seeded.CashierShiftId}/cash/withdrawals/{entryId}"),
            (HttpMethod.Delete, $"/api/shifts/{seeded.CashierShiftId}/cash/withdrawals/{entryId}"),
            (HttpMethod.Put, $"/api/shifts/{seeded.CashierShiftId}/cash/expenses"),
            (HttpMethod.Delete, $"/api/shifts/{seeded.CashierShiftId}/cash/expenses/{entryId}"),
            (HttpMethod.Put, $"/api/staff/debts/{entryId}"),
            (HttpMethod.Delete, $"/api/staff/debts/{entryId}")
        };

        // The Admin's probe is what proves no route exists: the framework answers 404 for an unknown path and 405 when
        // the path is real and the verb is not. A cashier token would get the fallback policy's 403 before that, which
        // is why the same probe is run with both tokens.
        using (var admin = Client(factory, seeded.Admin.Token))
        {
            foreach (var probe in probes)
            {
                var response = await Send(admin, probe);
                Assert.True(
                    response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed,
                    $"{probe.Method} {probe.Path} answered {(int)response.StatusCode} for the Admin; a route that edits or deletes a drawer entry must not exist.");
            }
        }

        // And the cashier cannot reach one either, whatever the answer is called.
        using (var client = Client(factory, seeded.Cashier.Token))
        {
            foreach (var probe in probes)
            {
                var response = await Send(client, probe);
                Assert.True(
                    response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized
                        or HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed,
                    $"{probe.Method} {probe.Path} answered {(int)response.StatusCode} for a cashier.");
            }
        }

        // The entry that was there is still there, untouched.
        using var verify = factory.Services.CreateScope();
        var db = verify.ServiceProvider.GetRequiredService<GHOSTDbContext>();
        var expense = await db.CashTransactions.AsNoTracking().SingleAsync(t => t.ShiftId == seeded.CashierShiftId && t.Type == CashTransactionType.Expense);
        Assert.Equal(300m, expense.Amount);
    }

    [Fact]
    public async Task The_only_undo_paths_are_the_admins()
    {
        using var factory = new CashierWithdrawalScopeFactory();
        var seeded = Seed(factory);
        var unknown = Guid.NewGuid();

        using (var staffClient = Client(factory, seeded.Cashier.Token))
        {
            Assert.Equal(HttpStatusCode.Forbidden,
                (await staffClient.PostAsJsonAsync($"/api/expenses/{unknown}/reverse", new { reason = "خطأ" })).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden,
                (await staffClient.PostAsJsonAsync($"/api/worker-withdrawals/{unknown}/reverse", new { reason = "خطأ" })).StatusCode);
        }

        // The Admin reaches both routes: he is not blocked by the rule, the record is simply not there.
        using (var adminClient = Client(factory, seeded.Admin.Token))
        {
            var expense = await adminClient.PostAsJsonAsync($"/api/expenses/{unknown}/reverse", new { reason = "خطأ" });
            var worker = await adminClient.PostAsJsonAsync($"/api/worker-withdrawals/{unknown}/reverse", new { reason = "خطأ" });
            Assert.NotEqual(HttpStatusCode.Forbidden, expense.StatusCode);
            Assert.NotEqual(HttpStatusCode.Unauthorized, expense.StatusCode);
            Assert.NotEqual(HttpStatusCode.Forbidden, worker.StatusCode);
            Assert.NotEqual(HttpStatusCode.Unauthorized, worker.StatusCode);
        }
    }

    [Fact]
    public async Task Every_route_refuses_the_cashier_directly_without_a_screen()
    {
        using var factory = new CashierWithdrawalScopeFactory();
        var seeded = Seed(factory);

        using (var anonymous = Client(factory, null))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/staff/debts?search=%D8%B1%D8%B6%D8%A7")).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync($"/api/shifts/{seeded.CashierShiftId}/cash/withdrawals")).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync($"/api/shifts/{seeded.CashierShiftId}/cash")).StatusCode);
        }

        using (var noRole = Client(factory, seeded.NoRole.Token))
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await noRole.GetAsync("/api/staff/debts?search=%D8%B1%D8%B6%D8%A7")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await noRole.GetAsync($"/api/shifts/{seeded.CashierShiftId}/cash/withdrawals")).StatusCode);
        }

        using (var cashier = Client(factory, seeded.Cashier.Token))
        {
            // The drawer summary, the other person's shift, and the debt read with no name: each refused on its own terms.
            Assert.Equal(HttpStatusCode.Forbidden, (await cashier.GetAsync($"/api/shifts/{seeded.CashierShiftId}/cash")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await cashier.GetAsync($"/api/shifts/{seeded.OtherShiftId}/cash/withdrawals")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await cashier.GetAsync("/api/shifts")).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await cashier.GetAsync("/api/staff/debts")).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await cashier.GetAsync("/api/staff/debts?search=%20")).StatusCode);
        }
    }

    [Fact]
    public async Task The_admin_keeps_every_read_and_can_still_name_someone_else()
    {
        using var factory = new CashierWithdrawalScopeFactory();
        var seeded = Seed(factory);
        using var client = Client(factory, seeded.Admin.Token);

        // The drawer summary the cashier was refused.
        var summary = await client.GetAsync($"/api/shifts/{seeded.CashierShiftId}/cash");
        Assert.Equal(HttpStatusCode.OK, summary.StatusCode);
        Assert.Contains("expectedCash", await summary.Content.ReadAsStringAsync());

        // Every entry on the drawer, including the Admin's own 300 expense.
        using (var document = JsonDocument.Parse(await (await client.GetAsync($"/api/shifts/{seeded.CashierShiftId}/cash/withdrawals")).Content.ReadAsStringAsync()))
            Assert.Contains(document.RootElement.EnumerateArray(), r => r.GetProperty("amount").GetDecimal() == 300m);

        // Naming someone else on a withdrawal, which only the Admin may do.
        var named = await Withdraw(client, seeded.CashierShiftId, 70m, seeded.Other.User.Id, "case2-admin-names");
        Assert.Equal(HttpStatusCode.Created, named.StatusCode);
        using (var verify = factory.Services.CreateScope())
        {
            var db = verify.ServiceProvider.GetRequiredService<GHOSTDbContext>();
            var row = await db.CashTransactions.AsNoTracking().SingleAsync(t => t.IdempotencyKey == "case2-admin-names");
            Assert.Equal(seeded.Other.User.Id, row.BeneficiaryUserId);
            Assert.Equal(seeded.Admin.User.Id, row.CreatedById);
        }

        // The debt read stays open to the Admin, who may ask about a name like anyone else.
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/staff/debts?search=%D8%B1%D8%B6%D8%A7")).StatusCode);
    }
}
