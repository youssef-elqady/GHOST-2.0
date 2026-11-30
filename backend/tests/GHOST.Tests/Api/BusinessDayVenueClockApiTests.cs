using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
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
/// F5: the business day follows the one Cairo venue clock end to end. Boots the real API in memory
/// (EF in-memory provider), moves the process-wide test clock to just before and just after Cairo
/// midnight, and proves which business date the server opens and reports - including a shift that
/// runs past midnight, which must keep its own business day.
/// Runs in the "clock" collection: no other test collection sees the moved clock.
/// </summary>
[Collection("clock")]
public sealed class BusinessDayVenueClockApiTests : IClassFixture<RefundApiFactory>, IDisposable
{
    private readonly RefundApiFactory _factory;

    public BusinessDayVenueClockApiTests(RefundApiFactory factory)
    {
        _factory = factory;
        GhostClock.SetOffset(TimeSpan.Zero);
    }

    public void Dispose() => GhostClock.SetOffset(TimeSpan.Zero);

    private sealed record Actor(ApplicationUser User, string Token);

    private static void SetClock(DateTimeOffset utcNow) => GhostClock.SetOffset(utcNow - DateTimeOffset.UtcNow);

    private async Task<(Actor Admin, Actor Staff)> SeedActorsAsync()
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

        var actors = (MakeActor("bd_adm", "Admin"), MakeActor("bd_stf", "Staff"));

        // This test database is shared by the tests of the class: close what an earlier test left open.
        foreach (var leftOpen in await db.Shifts.Where(x => x.Status == ShiftStatus.Open).ToListAsync())
            leftOpen.Close(leftOpen.ExpectedCash, null);
        foreach (var openDay in await db.BusinessDays.Where(x => !x.IsClosed).ToListAsync())
            openDay.Close();
        await db.SaveChangesAsync();
        return actors;
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string url, string token, object? body = null)
    {
        using var client = _factory.CreateClient();
        using var request = new HttpRequestMessage(method, url);
        if (body is not null) request.Content = JsonContent.Create(body);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await client.SendAsync(request);
    }

    private static async Task<JsonElement> Json(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        return JsonDocument.Parse(text).RootElement.Clone();
    }

    [Fact]
    public async Task EnsureOpen_just_after_Cairo_midnight_opens_the_new_Cairo_date()
    {
        var (_, staff) = await SeedActorsAsync();
        // 22:30 UTC in winter = 00:30 in Cairo on the NEXT day.
        SetClock(new DateTimeOffset(2026, 1, 15, 22, 30, 0, TimeSpan.Zero));
        try
        {
            var today = await SendAsync(HttpMethod.Get, "/api/business-days/venue-today", staff.Token);
            Assert.Equal(HttpStatusCode.OK, today.StatusCode);
            Assert.Equal("2026-01-16", (await Json(today)).GetProperty("date").GetString());

            var ensured = await SendAsync(HttpMethod.Post, "/api/business-days/ensure-open", staff.Token);
            Assert.Equal(HttpStatusCode.OK, ensured.StatusCode);

            var current = await SendAsync(HttpMethod.Get, "/api/business-days/current", staff.Token);
            Assert.Equal(HttpStatusCode.OK, current.StatusCode);
            Assert.Equal("2026-01-16", (await Json(current)).GetProperty("businessDate").GetString());
        }
        finally
        {
            GhostClock.SetOffset(TimeSpan.Zero);
        }
    }

    [Fact]
    public async Task A_shift_running_past_Cairo_midnight_keeps_its_own_business_day()
    {
        var (_, staff) = await SeedActorsAsync();
        try
        {
            // 23:30 Cairo on March 10.
            SetClock(new DateTimeOffset(2026, 3, 10, 21, 30, 0, TimeSpan.Zero));
            var ensured = await SendAsync(HttpMethod.Post, "/api/business-days/ensure-open", staff.Token);
            Assert.Equal(HttpStatusCode.OK, ensured.StatusCode);
            var dayId = (await Json(ensured)).GetProperty("businessDayId").GetGuid();

            var opened = await SendAsync(HttpMethod.Post, $"/api/business-days/{dayId}/shifts", staff.Token,
                new { staffUserId = staff.User.Id, openingCash = 100m });
            Assert.Equal(HttpStatusCode.Created, opened.StatusCode);

            // Half an hour later: 00:30 Cairo on March 11. The day must NOT roll over while its shift is open.
            SetClock(new DateTimeOffset(2026, 3, 10, 22, 30, 0, TimeSpan.Zero));
            var today = await SendAsync(HttpMethod.Get, "/api/business-days/venue-today", staff.Token);
            Assert.Equal("2026-03-11", (await Json(today)).GetProperty("date").GetString());

            var ensuredAgain = await SendAsync(HttpMethod.Post, "/api/business-days/ensure-open", staff.Token);
            Assert.Equal(HttpStatusCode.OK, ensuredAgain.StatusCode);
            Assert.Equal(dayId, (await Json(ensuredAgain)).GetProperty("businessDayId").GetGuid());

            var current = await SendAsync(HttpMethod.Get, "/api/business-days/current", staff.Token);
            Assert.Equal("2026-03-10", (await Json(current)).GetProperty("businessDate").GetString());
        }
        finally
        {
            GhostClock.SetOffset(TimeSpan.Zero);
        }
    }

    [Fact]
    public async Task EnsureOpen_just_before_Cairo_midnight_stays_on_the_same_Cairo_date()
    {
        var (_, staff) = await SeedActorsAsync();
        // 21:59:30 UTC in winter = 23:59:30 in Cairo, still the same day.
        SetClock(new DateTimeOffset(2026, 1, 20, 21, 59, 30, TimeSpan.Zero));
        try
        {
            var today = await SendAsync(HttpMethod.Get, "/api/business-days/venue-today", staff.Token);
            Assert.Equal("2026-01-20", (await Json(today)).GetProperty("date").GetString());

            var ensured = await SendAsync(HttpMethod.Post, "/api/business-days/ensure-open", staff.Token);
            Assert.Equal(HttpStatusCode.OK, ensured.StatusCode);

            var current = await SendAsync(HttpMethod.Get, "/api/business-days/current", staff.Token);
            Assert.Equal("2026-01-20", (await Json(current)).GetProperty("businessDate").GetString());
        }
        finally
        {
            GhostClock.SetOffset(TimeSpan.Zero);
        }
    }
}
