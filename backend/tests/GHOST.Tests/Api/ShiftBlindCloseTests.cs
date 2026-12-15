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

/// <summary>
/// The blind-close rule (owner, 29 Nov 2026) over the real HTTP API: a staff token must not receive the expected cash,
/// the counted cash or the difference on any shift read, and a shortage is answered with a reason request that carries
/// no figure. The owner's worked example is the acceptance case: expected 1,000, counted 1,100, the next opening is
/// 1,100, and the opener's screen never sees the 1,000.
/// </summary>
public sealed class ShiftBlindCloseFactory : WebApplicationFactory<Program>
{
    private readonly string _dbName = "blind-close-api-" + Guid.NewGuid().ToString("N");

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

public sealed class ShiftBlindCloseTests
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

    private static HttpClient Client(ShiftBlindCloseFactory factory, string? token)
    {
        var client = factory.CreateClient();
        if (token is not null) client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    [Fact]
    public async Task Surplus_of_100_carries_1100_forward_and_the_staff_reads_carry_no_expected_figure()
    {
        using var factory = new ShiftBlindCloseFactory();
        string staffToken, adminToken;
        Guid secondDayId, openShiftId;

        using (var scope = factory.Services.CreateScope())
        {
            var sp = scope.ServiceProvider;
            var db = sp.GetRequiredService<GHOSTDbContext>();
            var admin = MakeActor(sp, "adm", "Admin");
            var staff = MakeActor(sp, "stf", "Staff");
            staffToken = staff.Token;
            adminToken = admin.Token;

            // The owner's example: a shift expected to hold 1,000 closes with 1,100 counted, a 100 surplus.
            var firstDay = new BusinessDay(new DateOnly(2200, 3, 1));
            var first = firstDay.OpenShift(staff.User.Id, 1000m);
            first.Close(1100m, null);
            Assert.Equal(100m, first.CashDifference);

            // The next opener: the drawer holds the counted 1,100, and a 100 sale moves the expected to 1,200.
            var secondDay = new BusinessDay(new DateOnly(2200, 3, 2));
            var second = secondDay.OpenShift(staff.User.Id, 1100m);
            second.RecordCash(CashTransactionType.SaleCash, CashDirection.In, 100m, admin.User.Id, reason: "seed");
            Assert.Equal(1200m, second.ExpectedCash);
            openShiftId = second.Id;
            secondDayId = secondDay.Id;

            db.BusinessDays.AddRange(firstDay, secondDay);
            await db.SaveChangesAsync();
        }

        // 1. The staff read of the open shift: no expected cash, no counted cash, no difference. The opening amount stays,
        //    because it is the one figure the rule allows.
        using (var client = Client(factory, staffToken))
        {
            var response = await client.GetAsync("/api/shifts/current");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var raw = await response.Content.ReadAsStringAsync();
            using var json = JsonDocument.Parse(raw);
            var root = json.RootElement;
            // Null, not zero (owner, 15 Dec 2026: "الموظف ميقدرش يشوف فلوس كام معاه"). A zero is a figure the screen can
            // print and a reader can believe, and the opening amount was the last money figure a staff token still got.
            // The rule this test used to assert - the expected cash zeroed, the opening left in - was the older one.
            Assert.Equal(JsonValueKind.Null, root.GetProperty("expectedCash").ValueKind);
            Assert.Equal(JsonValueKind.Null, root.GetProperty("actualCash").ValueKind);
            Assert.Equal(JsonValueKind.Null, root.GetProperty("cashDifference").ValueKind);
            Assert.Equal(JsonValueKind.Null, root.GetProperty("openingCash").ValueKind);
            // Not just zeroed in a field: the expected figure is nowhere in the payload as a value. Checked on the parsed
            // numbers rather than the raw text, because an identifier is a random GUID and a GUID can contain the digits
            // 1200 by chance - a CI run on 7 Dec 2026 failed on exactly that, inside a staffUserId.
            var numbers = new List<decimal>();
            void Collect(JsonElement element)
            {
                switch (element.ValueKind)
                {
                    case JsonValueKind.Number: numbers.Add(element.GetDecimal()); break;
                    case JsonValueKind.Object: foreach (var member in element.EnumerateObject()) Collect(member.Value); break;
                    case JsonValueKind.Array: foreach (var item in element.EnumerateArray()) Collect(item); break;
                }
            }
            Collect(root);
            Assert.DoesNotContain(1200m, numbers);
            Assert.DoesNotContain("1,200", raw);
        }

        // 2. The Admin keeps the whole picture.
        using (var client = Client(factory, adminToken))
        {
            var response = await client.GetAsync($"/api/shifts/{openShiftId}");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            Assert.Equal(1200m, json.RootElement.GetProperty("expectedCash").GetDecimal());
        }

        // 3. A shortage asks for a reason without telling the cashier by how much: no figure, only the code.
        using (var client = Client(factory, staffToken))
        {
            var shortCount = await client.PostAsJsonAsync($"/api/business-days/{secondDayId}/shifts/{openShiftId}/close",
                new { actualCash = 1100m, closingReason = (string?)null });
            Assert.Equal(HttpStatusCode.BadRequest, shortCount.StatusCode);
            var raw = await shortCount.Content.ReadAsStringAsync();
            using var json = JsonDocument.Parse(raw);
            Assert.Equal("ReasonRequired", json.RootElement.GetProperty("code").GetString());
            Assert.DoesNotContain("1200", raw);

            // 4. With the reason the shift closes, and the staff response still carries no figure.
            var closed = await client.PostAsJsonAsync($"/api/business-days/{secondDayId}/shifts/{openShiftId}/close",
                new { actualCash = 1100m, closingReason = "عجز في الدرج" });
            Assert.Equal(HttpStatusCode.OK, closed.StatusCode);
            var closedRaw = await closed.Content.ReadAsStringAsync();
            using var closedJson = JsonDocument.Parse(closedRaw);
            var fields = closedJson.RootElement.EnumerateObject().Select(p => p.Name).ToHashSet();
            Assert.DoesNotContain("expectedCash", fields);
            Assert.DoesNotContain("actualCash", fields);
            Assert.DoesNotContain("cashDifference", fields);
            Assert.True(closedJson.RootElement.GetProperty("belowRequired").GetBoolean());
            Assert.DoesNotContain("1200", closedRaw);
        }

        // 5. Nothing is open now, so the next opener is told the carried-forward amount: the counted 1,100, never the 1,000
        //    the surplus shift was expected to hold, and never a difference.
        using (var client = Client(factory, staffToken))
        {
            var response = await client.GetAsync("/api/shifts/expected-opening");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var raw = await response.Content.ReadAsStringAsync();
            using var json = JsonDocument.Parse(raw);
            Assert.Equal(1100m, json.RootElement.GetProperty("amount").GetDecimal());
            Assert.DoesNotContain("1000", raw);
            Assert.DoesNotContain("1,000", raw);
        }
    }

    [Fact]
    public async Task The_drawer_summary_is_closed_to_a_staff_token_even_on_his_own_shift()
    {
        using var factory = new ShiftBlindCloseFactory();
        string staffToken, adminToken;
        Guid shiftId;

        using (var scope = factory.Services.CreateScope())
        {
            var sp = scope.ServiceProvider;
            var db = sp.GetRequiredService<GHOSTDbContext>();
            var admin = MakeActor(sp, "adm", "Admin");
            var staff = MakeActor(sp, "stf", "Staff");
            staffToken = staff.Token;
            adminToken = admin.Token;

            var day = new BusinessDay(new DateOnly(2200, 4, 1));
            var shift = day.OpenShift(staff.User.Id, 1000m);
            shift.RecordCash(CashTransactionType.SaleCash, CashDirection.In, 200m, staff.User.Id, reason: "seed");
            Assert.Equal(1200m, shift.ExpectedCash);
            shiftId = shift.Id;
            db.BusinessDays.Add(day);
            await db.SaveChangesAsync();
        }

        // The drawer ledger with its expected cash is the Admin's. A staff token gets a refusal, not a blanked payload:
        // this endpoint is the one place the whole ledger leaves the server, so nothing else may open it.
        using (var client = Client(factory, staffToken))
        {
            var response = await client.GetAsync($"/api/shifts/{shiftId}/cash");
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            Assert.DoesNotContain("1200", await response.Content.ReadAsStringAsync());
        }

        using (var client = Client(factory, adminToken))
        {
            var response = await client.GetAsync($"/api/shifts/{shiftId}/cash");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            Assert.Equal(1200m, json.RootElement.GetProperty("expectedCash").GetDecimal());
        }
    }

    [Fact]
    public async Task A_staff_token_reads_his_own_drawer_withdrawals_and_not_another_persons()
    {
        using var factory = new ShiftBlindCloseFactory();
        string tokenA;
        Guid shiftA, shiftB;

        using (var scope = factory.Services.CreateScope())
        {
            var sp = scope.ServiceProvider;
            var db = sp.GetRequiredService<GHOSTDbContext>();
            var a = MakeActor(sp, "sta", "Staff");
            var b = MakeActor(sp, "stb", "Staff");
            tokenA = a.Token;

            var day = new BusinessDay(new DateOnly(2200, 4, 2));
            var first = day.OpenShift(a.User.Id, 500m);
            var second = day.OpenShift(b.User.Id, 500m);
            shiftA = first.Id;
            shiftB = second.Id;
            db.BusinessDays.Add(day);
            await db.SaveChangesAsync();
        }

        using (var client = Client(factory, tokenA))
        {
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/api/shifts/{shiftA}/cash/withdrawals")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync($"/api/shifts/{shiftB}/cash/withdrawals")).StatusCode);
        }
    }

    /// <summary>
    /// A staff token may read its own shift and not another person's, and the admin keeps reading any shift. The route
    /// was StaffOrAdmin with no ownership test, so a staff token could read any shift by its id (15 Dec 2026).
    /// </summary>
    [Fact]
    public async Task Staff_reads_their_own_shift_and_not_another_persons()
    {
        using var factory = new ShiftBlindCloseFactory();
        string tokenA, tokenAdmin;
        Guid shiftA, shiftB;

        using (var scope = factory.Services.CreateScope())
        {
            var sp = scope.ServiceProvider;
            var db = sp.GetRequiredService<GHOSTDbContext>();
            var admin = MakeActor(sp, "adr", "Admin");
            var a = MakeActor(sp, "sra", "Staff");
            var b = MakeActor(sp, "srb", "Staff");
            tokenA = a.Token;
            tokenAdmin = admin.Token;

            var day = new BusinessDay(new DateOnly(2200, 5, 1));
            var first = day.OpenShift(a.User.Id, 500m);
            var second = day.OpenShift(b.User.Id, 500m);
            shiftA = first.Id;
            shiftB = second.Id;
            db.BusinessDays.Add(day);
            await db.SaveChangesAsync();
        }

        using (var client = Client(factory, tokenA))
        {
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/api/shifts/{shiftA}")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync($"/api/shifts/{shiftB}")).StatusCode);
        }

        using (var client = Client(factory, tokenAdmin))
        {
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/api/shifts/{shiftB}")).StatusCode);
        }
    }
}
