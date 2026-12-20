using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using GHOST.API.Authentication;
using GHOST.Application.Common;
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

public sealed class AttendanceWageScopeFactory : WebApplicationFactory<Program>
{
    private readonly string _dbName = "attendance-wage-scope-api-" + Guid.NewGuid().ToString("N");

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
/// The attendance card and the wages behind it (owner, 4 Dec 2026 and 20 Dec 2026). Attendance marks are staff answers;
/// pay figures are the Admin's, and the day rate is the monthly calculator, not a pay path. The card therefore carries no
/// wage at all - not for the cashier, not for anyone - and the rates stay readable and changeable only where they belong:
/// the Admin's worker money screen and its balance rows. The month's earned figure still comes from the same rate.
/// </summary>
public sealed class AttendanceWageScopeTests
{
    private sealed record Actor(ApplicationUser User, string Token);

    private sealed record Seeded(Actor Admin, Actor Cashier, Actor NoRole, Guid WorkerId, string WorkerName, DateOnly Day);

    private static Actor MakeActor(IServiceProvider sp, string prefix, string? role)
    {
        var db = sp.GetRequiredService<GHOSTDbContext>();
        var jwt = sp.GetRequiredService<JwtTokenService>();
        var name = prefix + "_" + Guid.NewGuid().ToString("N")[..8];
        var user = new ApplicationUser { UserName = name, NormalizedUserName = name.ToUpperInvariant(), FullName = name, IsActive = true };
        db.Users.Add(user);
        var family = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        db.RefreshTokens.Add(RefreshToken.Issue(user.Id, family, new string('a', 64), now, TimeSpan.FromDays(7), now.AddDays(30)));
        var token = jwt.CreateAccessToken(user, role is null ? [] : [role], family).Value;
        return new Actor(user, token);
    }

    private static HttpClient Client(AttendanceWageScopeFactory factory, string? token)
    {
        var client = factory.CreateClient();
        if (token is not null) client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    /// <summary>
    /// The venue's own day, an open drawer, and one helper paid by the day at 70. The day is the venue day the handlers
    /// compute for themselves, so the card, the answer and the month's balance all land on the same date.
    /// </summary>
    private static Seeded Seed(AttendanceWageScopeFactory factory)
    {
        using var scope = factory.Services.CreateScope();
        var sp = scope.ServiceProvider;
        var db = sp.GetRequiredService<GHOSTDbContext>();
        var admin = MakeActor(sp, "adm", "Admin");
        var cashier = MakeActor(sp, "csh", "Staff");
        var noRole = MakeActor(sp, "nor", null);

        var day = VenueClock.Today(DateTimeOffset.UtcNow);
        var businessDay = new BusinessDay(day);
        businessDay.OpenShift(cashier.User.Id, 0m);
        db.BusinessDays.Add(businessDay);

        var worker = Worker.Create("عامل يومية", admin.User.Id);
        db.Workers.Add(worker);
        // A rate already in force from the day before, so the Admin's own set below is a new rate, not a correction.
        db.WorkerDayRates.Add(WorkerDayRate.Set(worker.Id, 50m, day.AddDays(-1), admin.User.Id));

        db.SaveChanges();
        return new Seeded(admin, cashier, noRole, worker.Id, worker.Name, day);
    }

    [Fact]
    public async Task A_cashier_does_not_see_staff_wages_on_the_attendance_card()
    {
        using var factory = new AttendanceWageScopeFactory();
        var seeded = Seed(factory);
        using var client = Client(factory, seeded.Cashier.Token);

        var response = await client.GetAsync("/api/worker-attendance/day");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();

        // The card still answers the question it exists for.
        using var document = JsonDocument.Parse(body);
        var rows = document.RootElement.GetProperty("rows").EnumerateArray().ToList();
        var row = Assert.Single(rows);
        Assert.Equal(seeded.WorkerId, row.GetProperty("workerId").GetGuid());
        Assert.Equal(seeded.WorkerName, row.GetProperty("name").GetString());
        Assert.Equal("NotAnswered", row.GetProperty("status").GetString());

        // And it carries no wage: the field is not in the payload at all, for any caller, rather than blanked per role.
        Assert.DoesNotContain("dayRate", body, StringComparison.Ordinal);
        Assert.DoesNotContain(row.EnumerateObject(), p => p.Name == "dayRate");
    }

    [Fact]
    public async Task The_admin_still_sets_and_reads_the_day_rate_and_the_card_carries_it_for_nobody()
    {
        using var factory = new AttendanceWageScopeFactory();
        var seeded = Seed(factory);
        using var client = Client(factory, seeded.Admin.Token);

        // The Admin sets the rate where it belongs.
        var set = await client.PutAsJsonAsync($"/api/workers/{seeded.WorkerId}/day-rate",
            new { dailyRate = 70m, effectiveFrom = seeded.Day.ToString("yyyy-MM-dd") });
        Assert.Equal(HttpStatusCode.OK, set.StatusCode);

        // And reads it on the money screen's balance row, with the month it belongs to.
        var month = seeded.Day.ToString("yyyy-MM");
        var balances = await client.GetAsync($"/api/workers/balances?month={month}");
        Assert.Equal(HttpStatusCode.OK, balances.StatusCode);
        using (var document = JsonDocument.Parse(await balances.Content.ReadAsStringAsync()))
        {
            var row = document.RootElement.EnumerateArray().Single(w => w.GetProperty("workerId").GetGuid() == seeded.WorkerId);
            Assert.Equal(70m, row.GetProperty("dayRate").GetDecimal());
        }

        // The same card, read by the Admin, carries no wage either: one payload, one shape.
        var card = await client.GetAsync("/api/worker-attendance/day");
        Assert.Equal(HttpStatusCode.OK, card.StatusCode);
        Assert.DoesNotContain("dayRate", await card.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_card_and_the_wage_calculation_are_unaffected_by_removing_the_field()
    {
        using var factory = new AttendanceWageScopeFactory();
        var seeded = Seed(factory);
        var month = seeded.Day.ToString("yyyy-MM");

        using (var staff = Client(factory, seeded.Cashier.Token))
        {
            var answer = await staff.PostAsJsonAsync($"/api/worker-attendance/{seeded.WorkerId}", new { status = "Present" });
            Assert.Equal(HttpStatusCode.OK, answer.StatusCode);

            // The card drops an answered person, as it always did.
            using var document = JsonDocument.Parse(await (await staff.GetAsync("/api/worker-attendance/day")).Content.ReadAsStringAsync());
            Assert.Empty(document.RootElement.GetProperty("rows").EnumerateArray());
        }

        using var admin = Client(factory, seeded.Admin.Token);

        // The payroll path he settled on 12 Dec 2026: a monthly salary over the days the admin enters. The day rate is
        // the calculator beside it, not a second pay path, so it is set here and the money comes from the salary.
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync($"/api/workers/{seeded.WorkerId}/wage",
            new { monthlySalary = 3000m, effectiveFrom = seeded.Day.ToString("yyyy-MM-dd") })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync($"/api/workers/{seeded.WorkerId}/days",
            new { month, daysWorked = 10m })).StatusCode);

        using (var document = JsonDocument.Parse(await (await admin.GetAsync($"/api/workers/balances?month={month}")).Content.ReadAsStringAsync()))
        {
            var row = document.RootElement.EnumerateArray().Single(w => w.GetProperty("workerId").GetGuid() == seeded.WorkerId);
            // The answer is still counted as a present day, and the calculator still reads the rate in force.
            Assert.Equal(1m, row.GetProperty("daysPresent").GetDecimal());
            Assert.Equal(50m, row.GetProperty("dayRate").GetDecimal());
            // The month's money is the salary over the entered days: 3,000 / 30 x 10.
            Assert.Equal(1000m, row.GetProperty("earned").GetDecimal());
        }

        // The Admin's own day view still lists the person and the answer that was recorded.
        var adminDay = await admin.GetAsync($"/api/worker-attendance/day?day={seeded.Day:yyyy-MM-dd}");
        Assert.Equal(HttpStatusCode.OK, adminDay.StatusCode);
        using (var document = JsonDocument.Parse(await adminDay.Content.ReadAsStringAsync()))
        {
            var row = document.RootElement.GetProperty("rows").EnumerateArray().Single(r => r.GetProperty("workerId").GetGuid() == seeded.WorkerId);
            Assert.Equal("Present", row.GetProperty("status").GetString());
        }
    }

    [Fact]
    public async Task The_admin_reads_the_day_rates_apart_and_a_cashier_cannot()
    {
        using var factory = new AttendanceWageScopeFactory();
        var seeded = Seed(factory);
        var day = seeded.Day.ToString("yyyy-MM-dd");

        // His decision of 20 Dec 2026: the column comes back for the Admin, from its own Admin-only read, while the card
        // the cashier fetches still carries no wage.
        using (var admin = Client(factory, seeded.Admin.Token))
        {
            var forTheDay = await admin.GetAsync($"/api/worker-attendance/rates?day={day}");
            Assert.Equal(HttpStatusCode.OK, forTheDay.StatusCode);
            using (var document = JsonDocument.Parse(await forTheDay.Content.ReadAsStringAsync()))
            {
                var row = document.RootElement.EnumerateArray().Single(r => r.GetProperty("workerId").GetGuid() == seeded.WorkerId);
                Assert.Equal(50m, row.GetProperty("dailyRate").GetDecimal());
            }
            // With no day it answers for the venue day the card is on.
            Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync("/api/worker-attendance/rates")).StatusCode);
        }

        using (var cashier = Client(factory, seeded.Cashier.Token))
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await cashier.GetAsync($"/api/worker-attendance/rates?day={day}")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await cashier.GetAsync("/api/worker-attendance/rates")).StatusCode);
        }

        using (var anonymous = Client(factory, null))
            Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync($"/api/worker-attendance/rates?day={day}")).StatusCode);
    }

    [Fact]
    public async Task Every_wage_route_refuses_the_cashier_directly_without_a_screen()
    {
        using var factory = new AttendanceWageScopeFactory();
        var seeded = Seed(factory);
        var month = seeded.Day.ToString("yyyy-MM");

        using (var anonymous = Client(factory, null))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/worker-attendance/day")).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync($"/api/workers/balances?month={month}")).StatusCode);
        }

        using (var noRole = Client(factory, seeded.NoRole.Token))
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await noRole.GetAsync("/api/worker-attendance/day")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await noRole.GetAsync($"/api/workers/balances?month={month}")).StatusCode);
        }

        using (var cashier = Client(factory, seeded.Cashier.Token))
        {
            // The card is his; every figure about pay is not.
            Assert.Equal(HttpStatusCode.OK, (await cashier.GetAsync("/api/worker-attendance/day")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await cashier.GetAsync($"/api/workers/balances?month={month}")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await cashier.GetAsync($"/api/workers/{seeded.WorkerId}/entries?month={month}")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await cashier.PutAsJsonAsync($"/api/workers/{seeded.WorkerId}/day-rate", new { dailyRate = 1m, effectiveFrom = seeded.Day.ToString("yyyy-MM-dd") })).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await cashier.PutAsJsonAsync($"/api/workers/{seeded.WorkerId}/wage", new { monthlySalary = 1000m, effectiveFrom = seeded.Day.ToString("yyyy-MM-dd") })).StatusCode);
        }
    }
}
