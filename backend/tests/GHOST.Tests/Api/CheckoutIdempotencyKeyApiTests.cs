using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Infrastructure.Identity;
using GHOST.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace GHOST.Tests.Api;

/// <summary>
/// Real API pipeline in memory (same factory as the refund API tests). Proves the server refuses a checkout that has no
/// idempotency key, before anything is written. Does NOT prove SQL Server behaviour.
/// </summary>
public sealed class CheckoutIdempotencyKeyApiTests : IClassFixture<RefundApiFactory>
{
    private readonly RefundApiFactory _factory;

    public CheckoutIdempotencyKeyApiTests(RefundApiFactory factory) => _factory = factory;

    private async Task<(string Token, Guid ShiftId, Guid ProductId)> SeedAsync()
    {
        using var scope = _factory.Services.CreateScope();
        var sp = scope.ServiceProvider;
        var db = sp.GetRequiredService<GHOSTDbContext>();
        var jwt = sp.GetRequiredService<GHOST.API.Authentication.JwtTokenService>();

        var name = "stf_" + Guid.NewGuid().ToString("N")[..8];
        var user = new ApplicationUser { UserName = name, NormalizedUserName = name.ToUpperInvariant(), FullName = name, IsActive = true };
        db.Users.Add(user);
        var family = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        db.RefreshTokens.Add(RefreshToken.Issue(user.Id, family, new string('b', 64), now, TimeSpan.FromDays(7), now.AddDays(30)));
        var token = jwt.CreateAccessToken(user, ["Staff"], family).Value;

        foreach (var leftOpen in await db.Shifts.Where(x => x.Status == ShiftStatus.Open).ToListAsync())
            leftOpen.Close(leftOpen.ExpectedCash, null);
        await db.SaveChangesAsync();

        var day = new BusinessDay(new DateOnly(2100, 1, 1).AddDays(Random.Shared.Next(300000, 400000)));
        var shift = day.OpenShift(user.Id, 100m);
        db.BusinessDays.Add(day);
        var product = Product.CreateActive("Cola", null, null, "Drinks", "can", 20m, user.Id);
        product.ApplyMovement(StockMovementType.Purchase, 10, user.Id, "seed", unitCost: 12m);
        db.Products.Add(product);
        await db.SaveChangesAsync();
        return (token, shift.Id, product.Id);
    }

    private async Task<HttpResponseMessage> PostAsync(string token, object body)
    {
        using var client = _factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/sales/checkout") { Content = JsonContent.Create(body) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await client.SendAsync(request);
    }

    private async Task<(int Sales, decimal Stock)> StateAsync(Guid productId)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GHOSTDbContext>();
        return (await db.Sales.CountAsync(), await db.Products.AsNoTracking().Where(p => p.Id == productId).Select(p => p.StockQuantity).SingleAsync());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Checkout_without_an_idempotency_key_is_refused_and_nothing_is_written(string? key)
    {
        var (token, shiftId, productId) = await SeedAsync();
        var before = await StateAsync(productId);

        var response = await PostAsync(token, new { shiftId, items = new[] { new { productId, quantity = 1 } }, idempotencyKey = key });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("idempotency key is required", await response.Content.ReadAsStringAsync());
        Assert.Equal(before, await StateAsync(productId));
    }

    [Fact]
    public async Task Checkout_with_the_key_field_missing_entirely_is_refused()
    {
        var (token, shiftId, productId) = await SeedAsync();
        var before = await StateAsync(productId);

        var response = await PostAsync(token, new { shiftId, items = new[] { new { productId, quantity = 1 } } });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(before, await StateAsync(productId));
    }
}
