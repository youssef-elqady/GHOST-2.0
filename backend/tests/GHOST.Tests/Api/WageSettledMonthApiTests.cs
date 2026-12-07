using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using GHOST.API.Authentication;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Infrastructure.Identity;
using GHOST.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace GHOST.Tests.Api;

/// <summary>
/// A wage change must not reach a month that has already been settled (owner, 7 Dec 2026). The hole was at the API: a wage
/// dated back into a month whose salary was paid recomputed what that month was worth after the owner had paid against it,
/// so a figure he had already closed moved under him.
///
/// Real API pipeline in memory (the same factory the refund and request-contract suites use); nothing here touches SQL Server.
/// </summary>
public sealed class WageSettledMonthApiTests : IClassFixture<RefundApiFactory>
{
    private readonly RefundApiFactory _factory;

    public WageSettledMonthApiTests(RefundApiFactory factory) => _factory = factory;

    private static (Guid AdminId, string Token, Guid StaffId, Guid WorkerId) World(IServiceProvider sp, bool salaryPaidInDecember)
    {
        var db = sp.GetRequiredService<GHOSTDbContext>();
        var jwt = sp.GetRequiredService<JwtTokenService>();

        var admin = NewUser(db, "wage_admin");
        var staff = NewUser(db, "wage_staff");
        db.UserRoles.Add(new IdentityUserRole<Guid> { UserId = admin.Id, RoleId = RoleId(db, "Admin") });
        db.UserRoles.Add(new IdentityUserRole<Guid> { UserId = staff.Id, RoleId = RoleId(db, "Staff") });
        var worker = Worker.Create("محمد روبي", admin.Id, staff.Id);
        db.Workers.Add(worker);
        if (salaryPaidInDecember)
            db.ExpenseEntries.Add(ExpenseEntry.Record("مرتبات", 3000m,
                new DateTimeOffset(2026, 12, 10, 12, 0, 0, TimeSpan.FromHours(2)), MoneySource.Treasury, admin.Id,
                staffUserId: staff.Id));
        db.SaveChanges();

        var family = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        db.RefreshTokens.Add(RefreshToken.Issue(admin.Id, family, new string('d', 64), now, TimeSpan.FromDays(7), now.AddDays(30)));
        db.SaveChanges();
        return (admin.Id, jwt.CreateAccessToken(admin, ["Admin"], family).Value, staff.Id, worker.Id);
    }

    private static ApplicationUser NewUser(GHOSTDbContext db, string prefix)
    {
        var name = prefix + "_" + Guid.NewGuid().ToString("N")[..8];
        var user = new ApplicationUser { UserName = name, NormalizedUserName = name.ToUpperInvariant(), FullName = name, IsActive = true };
        db.Users.Add(user);
        db.SaveChanges();
        return user;
    }

    private static Guid RoleId(GHOSTDbContext db, string name)
    {
        var role = db.Roles.FirstOrDefault(r => r.Name == name);
        if (role is not null) return role.Id;
        role = new IdentityRole<Guid>(name) { NormalizedName = name.ToUpperInvariant() };
        db.Roles.Add(role);
        db.SaveChanges();
        return role.Id;
    }

    private HttpClient Client(string token)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    private static async Task<(HttpStatusCode Status, string Error)> PutWageAsync(HttpClient client, Guid workerId, decimal salary, string effectiveFrom)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, $"/api/workers/{workerId}/wage")
        {
            Content = new StringContent(
                JsonSerializer.Serialize(new { monthlySalary = salary, effectiveFrom }),
                System.Text.Encoding.UTF8, "application/json")
        };
        using var response = await client.SendAsync(request);
        var raw = await response.Content.ReadAsStringAsync();
        var error = string.Empty;
        if (raw.Length > 0)
        {
            using var json = JsonDocument.Parse(raw);
            if (json.RootElement.ValueKind == JsonValueKind.Object
                && json.RootElement.TryGetProperty("error", out var member) && member.ValueKind == JsonValueKind.String)
                error = member.GetString() ?? string.Empty;
        }
        return (response.StatusCode, error);
    }

    [Fact]
    public async Task A_wage_dated_inside_a_paid_month_is_refused_with_a_reason()
    {
        using var scope = _factory.Services.CreateScope();
        var world = World(scope.ServiceProvider, salaryPaidInDecember: true);
        using var client = Client(world.Token);

        var (status, error) = await PutWageAsync(client, world.WorkerId, 5000m, "2026-12-01");

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Contains("already been paid", error);
    }

    [Fact]
    public async Task The_settled_month_keeps_the_wage_it_was_paid_on()
    {
        using var scope = _factory.Services.CreateScope();
        var world = World(scope.ServiceProvider, salaryPaidInDecember: true);
        using var client = Client(world.Token);

        await PutWageAsync(client, world.WorkerId, 5000m, "2026-12-01");

        var db = scope.ServiceProvider.GetRequiredService<GHOSTDbContext>();
        Assert.Empty(db.WorkerWages.Where(w => w.WorkerId == world.WorkerId));
    }

    [Fact]
    public async Task A_wage_dated_into_a_month_that_is_not_settled_is_accepted()
    {
        using var scope = _factory.Services.CreateScope();
        var world = World(scope.ServiceProvider, salaryPaidInDecember: false);
        using var client = Client(world.Token);

        var (status, error) = await PutWageAsync(client, world.WorkerId, 5000m, "2027-03-01");

        Assert.True(status == HttpStatusCode.OK, $"{status}: {error}");
        var db = scope.ServiceProvider.GetRequiredService<GHOSTDbContext>();
        var wage = Assert.Single(db.WorkerWages.Where(w => w.WorkerId == world.WorkerId));
        Assert.Equal(5000m, wage.MonthlySalary);
        Assert.Equal(new DateOnly(2027, 3, 1), wage.EffectiveFrom);
    }
}
