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
/// Boots the real API in memory and calls POST /api/sales/quote over HTTP: the endpoint contract and the
/// authorization (staff quote their own open shift only), and proof the quote writes nothing.
/// </summary>
public sealed class SaleQuoteApiTests : IClassFixture<RefundApiFactory>
{
    private readonly RefundApiFactory _factory;

    public SaleQuoteApiTests(RefundApiFactory factory) => _factory = factory;

    private sealed record Actor(ApplicationUser User, string Token);
    private sealed record Scenario(Actor Admin, Actor Staff, Actor OtherStaff, Guid ShiftId, Guid ProductId);

    private async Task<Scenario> SeedAsync()
    {
        using var scope = _factory.Services.CreateScope();
        var sp = scope.ServiceProvider;
        var db = sp.GetRequiredService<GHOSTDbContext>();
        var jwt = sp.GetRequiredService<JwtTokenService>();

        Actor MakeActor(string prefix, string role)
        {
            var name = prefix + "_" + Guid.NewGuid().ToString("N")[..8];
            var user = new ApplicationUser { UserName = name, NormalizedUserName = name.ToUpperInvariant(), FullName = name, IsActive = true };
            db.Users.Add(user);
            var family = Guid.NewGuid();
            var now = DateTimeOffset.UtcNow;
            db.RefreshTokens.Add(RefreshToken.Issue(user.Id, family, new string('a', 64), now, TimeSpan.FromDays(7), now.AddDays(30)));
            return new Actor(user, jwt.CreateAccessToken(user, [role], family).Value);
        }

        var admin = MakeActor("q_adm", "Admin");
        var staff = MakeActor("q_stf", "Staff");
        var otherStaff = MakeActor("q_oth", "Staff");

        // Shared test database: close what an earlier test left open.
        foreach (var leftOpen in await db.Shifts.Where(x => x.Status == ShiftStatus.Open).ToListAsync())
            leftOpen.Close(leftOpen.ExpectedCash, null);
        await db.SaveChangesAsync();

        var day = new BusinessDay(new DateOnly(2100, 1, 1).AddDays(Random.Shared.Next(1, 500000)));
        var shift = day.OpenShift(staff.User.Id, 100m);
        db.BusinessDays.Add(day);

        var product = Product.CreateActive("Cola", null, null, "Drinks", "can", 20m, admin.User.Id);
        product.ApplyMovement(StockMovementType.Purchase, 10, admin.User.Id, "seed", unitCost: 12m);
        db.Products.Add(product);
        await db.SaveChangesAsync();

        return new Scenario(admin, staff, otherStaff, shift.Id, product.Id);
    }

    private async Task<HttpResponseMessage> QuoteAsync(string? token, object body)
    {
        using var client = _factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/sales/quote") { Content = JsonContent.Create(body) };
        if (token is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await client.SendAsync(request);
    }

    [Fact]
    public async Task Staff_quote_their_own_shift_and_nothing_is_written()
    {
        var s = await SeedAsync();

        var response = await QuoteAsync(s.Staff.Token, new
        {
            shiftId = s.ShiftId,
            items = new[] { new { productId = s.ProductId, quantity = 3m } }
        });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal(60m, json.GetProperty("subtotal").GetDecimal());
        Assert.Equal(60m, json.GetProperty("total").GetDecimal());
        Assert.Equal(0m, json.GetProperty("discountAmount").GetDecimal());

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GHOSTDbContext>();
        Assert.False(await db.Sales.AnyAsync());
        Assert.Equal(10m, await db.Products.Where(p => p.Id == s.ProductId).Select(p => p.StockQuantity).SingleAsync());
        Assert.False(await db.AuditLogs.AnyAsync());
    }

    [Fact]
    public async Task Anonymous_and_another_staffs_shift_are_refused()
    {
        var s = await SeedAsync();
        var body = new { shiftId = s.ShiftId, items = new[] { new { productId = s.ProductId, quantity = 1m } } };

        Assert.Equal(HttpStatusCode.Unauthorized, (await QuoteAsync(null, body)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await QuoteAsync(s.OtherStaff.Token, body)).StatusCode);

        // The Admin may quote any shift.
        Assert.Equal(HttpStatusCode.OK, (await QuoteAsync(s.Admin.Token, body)).StatusCode);
    }

    [Fact]
    public async Task A_staff_quote_with_a_discount_is_refused_like_checkout()
    {
        var s = await SeedAsync();

        var response = await QuoteAsync(s.Staff.Token, new
        {
            shiftId = s.ShiftId,
            items = new[] { new { productId = s.ProductId, quantity = 1m } },
            discount = new { type = "Fixed", value = 5m, reason = "no" }
        });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GHOSTDbContext>();
        Assert.False(await db.Sales.AnyAsync());
    }
}
