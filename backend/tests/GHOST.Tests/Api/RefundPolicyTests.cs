using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using GHOST.API.Authentication;
using GHOST.Domain.Common;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Infrastructure.Identity;
using GHOST.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace GHOST.Tests.Api;

/// <summary>
/// His rule (3 Dec 2026, 22:13): a refund is for products only and only within five minutes of the sale, and that holds
/// for every role including the Admin. Play time is never refundable, and a refund with no open shift is refused.
/// These call the real endpoint over HTTP against the in-memory database.
/// </summary>
// One of these tests moves the process-wide clock forward six minutes. It joins the isolated clock collection, otherwise
// any refund test running in parallel sees a sale older than the five minute window and gets a BadRequest. That is a real
// flake that showed up in CI on 4 Dec 2026 (two different refund tests, two runs, same "Expected OK / Actual BadRequest").
[Collection("clock")]
public sealed class RefundPolicyTests : IClassFixture<RefundApiFactory>, IDisposable
{
    private readonly RefundApiFactory _factory;
    public RefundPolicyTests(RefundApiFactory factory) => _factory = factory;
    public void Dispose() => GhostClock.SetOffset(TimeSpan.Zero);

    private sealed record Seeded(Guid SaleId, Guid AdminShiftId, string AdminToken);

    private async Task<Seeded> SeedAsync(bool withPlayTime)
    {
        using var scope = _factory.Services.CreateScope();
        var sp = scope.ServiceProvider;
        var db = sp.GetRequiredService<GHOSTDbContext>();
        var jwt = sp.GetRequiredService<JwtTokenService>();

        foreach (var leftOpen in await db.Shifts.Where(x => x.Status == ShiftStatus.Open).ToListAsync())
            leftOpen.Close(leftOpen.ExpectedCash, null);
        await db.SaveChangesAsync();

        var adminName = "adm_" + Guid.NewGuid().ToString("N")[..8];
        var admin = new ApplicationUser { UserName = adminName, NormalizedUserName = adminName.ToUpperInvariant(), FullName = adminName, IsActive = true };
        db.Users.Add(admin);
        var family = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        db.RefreshTokens.Add(RefreshToken.Issue(admin.Id, family, new string('b', 64), now, TimeSpan.FromDays(7), now.AddDays(30)));
        var adminToken = jwt.CreateAccessToken(admin, ["Admin"], family).Value;

        var day = new BusinessDay(new DateOnly(2100, 1, 1).AddDays(Random.Shared.Next(1, 100000)));
        var shift = day.OpenShift(admin.Id, 100m);
        db.BusinessDays.Add(day);

        var product = Product.CreateActive("Cola policy", null, null, "Drinks", "can", 20m, admin.Id);
        product.ApplyMovement(StockMovementType.Purchase, 10, admin.Id, "seed", unitCost: 12m);
        db.Products.Add(product);
        await db.SaveChangesAsync();

        Sale sale;
        if (withPlayTime)
        {
            var session = new Session(shift.Id, Guid.NewGuid(), PlayType.Single, 60m);
            session.CompleteSession(shift.Id);
            db.Sessions.Add(session);
            sale = Sale.CheckoutCash(shift, admin.Id, "TEST-" + Guid.NewGuid().ToString("N")[..8],
                Array.Empty<Sale.ProductLine>(), new Sale.GamingLine(session, "Gaming session"), null, "pol-" + Guid.NewGuid());
        }
        else
        {
            sale = Sale.CheckoutCash(shift, admin.Id, "TEST-" + Guid.NewGuid().ToString("N")[..8],
                new[] { new Sale.ProductLine(product, 1) }, null, null, "pol-" + Guid.NewGuid());
        }
        db.Sales.Add(sale);
        await db.SaveChangesAsync();
        return new Seeded(sale.Id, shift.Id, adminToken);
    }

    private async Task<HttpResponseMessage> RefundAsync(Guid saleId, string token)
    {
        using var client = _factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/sales/{saleId}/refund")
        { Content = JsonContent.Create(new { reason = "customer changed mind", returnToStock = true }) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await client.SendAsync(request);
    }

    private async Task<SaleStatus> StatusAsync(Guid saleId)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GHOSTDbContext>();
        return await db.Sales.AsNoTracking().Where(x => x.Id == saleId).Select(x => x.Status).SingleAsync();
    }

    [Fact]
    public async Task A_play_time_invoice_cannot_be_refunded_even_by_the_admin()
    {
        var seeded = await SeedAsync(withPlayTime: true);
        var response = await RefundAsync(seeded.SaleId, seeded.AdminToken);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(body.Contains("Only product invoices", StringComparison.OrdinalIgnoreCase), body);
        Assert.Equal(SaleStatus.Paid, await StatusAsync(seeded.SaleId));
    }

    [Fact]
    public async Task A_refund_after_the_five_minute_window_is_refused_for_the_admin_too()
    {
        var seeded = await SeedAsync(withPlayTime: false);
        GhostClock.SetOffset(TimeSpan.FromMinutes(6));
        var response = await RefundAsync(seeded.SaleId, seeded.AdminToken);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("5 minute", await response.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(SaleStatus.Paid, await StatusAsync(seeded.SaleId));
    }

    [Fact]
    public async Task A_fresh_product_invoice_is_refundable_by_the_admin()
    {
        var seeded = await SeedAsync(withPlayTime: false);
        var response = await RefundAsync(seeded.SaleId, seeded.AdminToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(SaleStatus.Refunded, await StatusAsync(seeded.SaleId));
    }
}
