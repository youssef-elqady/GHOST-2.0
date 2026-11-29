using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using GHOST.API.Authentication;
using GHOST.Application.Reads;
using GHOST.Domain.Entities;
using GHOST.Domain.Enums;
using GHOST.Infrastructure.Identity;
using GHOST.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace GHOST.Tests.Api;

/// <summary>
/// Boots the real API and calls the attendance endpoints over HTTP. The database is the EF in-memory provider,
/// so this proves the endpoint contract, the authorization and the query/DTO mapping - not SQL Server behavior.
/// The rows are written the same way the handlers write them: AuditLog.Create for the trail, domain methods for shifts and sales.
/// </summary>
public sealed class AttendanceApiTests : IClassFixture<RefundApiFactory>
{
    private readonly RefundApiFactory _factory;

    public AttendanceApiTests(RefundApiFactory factory) => _factory = factory;

    private sealed record Seeded(
        Guid StaffId, string StaffName, Guid ShiftId, Guid SaleId, string InvoiceNumber,
        decimal SaleTotal, string AdminToken, string StaffToken, DateTimeOffset From, DateTimeOffset To);

    private async Task<Seeded> SeedAsync()
    {
        using var scope = _factory.Services.CreateScope();
        var sp = scope.ServiceProvider;
        var db = sp.GetRequiredService<GHOSTDbContext>();
        var jwt = sp.GetRequiredService<JwtTokenService>();

        string Token(ApplicationUser user, string role)
        {
            var family = Guid.NewGuid();
            var now = DateTimeOffset.UtcNow;
            db.RefreshTokens.Add(RefreshToken.Issue(user.Id, family, new string('a', 64), now, TimeSpan.FromDays(7), now.AddDays(30)));
            return jwt.CreateAccessToken(user, [role], family).Value;
        }

        var suffix = Guid.NewGuid().ToString("N")[..8];
        var admin = new ApplicationUser { UserName = "att_adm_" + suffix, NormalizedUserName = ("att_adm_" + suffix).ToUpperInvariant(), FullName = "مدير الحضور", IsActive = true };
        var staff = new ApplicationUser { UserName = "att_stf_" + suffix, NormalizedUserName = ("att_stf_" + suffix).ToUpperInvariant(), FullName = "موظف الحضور", IsActive = true };
        db.Users.AddRange(admin, staff);
        await db.SaveChangesAsync();

        // Tokens are minted only once their refresh-token family is saved: the bearer validator checks that row.
        var adminToken = Token(admin, "Admin");
        var staffToken = Token(staff, "Staff");

        // The in-memory database is shared by the tests of this class, so a shift left open by an earlier test is closed first.
        foreach (var leftOpen in await db.Shifts.Where(x => x.Status == ShiftStatus.Open).ToListAsync())
            leftOpen.Close(leftOpen.ExpectedCash, null);
        await db.SaveChangesAsync();

        var day = new BusinessDay(new DateOnly(2100, 1, 1).AddDays(Random.Shared.Next(1, 500000)));
        var shift = day.OpenShift(staff.Id, 200m);
        db.BusinessDays.Add(day);

        var product = Product.CreateActive("شيبسي", null, null, "سناكس", "كيس", 15m, admin.Id);
        product.ApplyMovement(StockMovementType.Purchase, 20, admin.Id, "seed", unitCost: 10m);
        db.Products.Add(product);
        await db.SaveChangesAsync();

        var invoiceNumber = "ATT-" + suffix;
        var sale = Sale.CheckoutCash(
            shift,
            staff.Id,
            invoiceNumber,
            [new Sale.ProductLine(product, 2)],
            gaming: null,
            discount: null,
            idempotencyKey: "att-" + Guid.NewGuid());

        db.AuditLogs.AddRange(
            AuditLog.Create("User", staff.Id, AttendanceKinds.LoginAction, "User", staff.Id.ToString("D")),
            AuditLog.Create("User", staff.Id, AttendanceKinds.ShiftOpenAction, "Shift", shift.Id.ToString("D"),
                newValues: JsonSerializer.Serialize(new { businessDayId = day.Id, staffUserId = staff.Id, openingCash = 200m })),
            AuditLog.Create("User", staff.Id, "Sale.Paid", "Sale", sale.Id.ToString("D"),
                newValues: JsonSerializer.Serialize(new { sale.InvoiceNumber, sale.Subtotal, sale.DiscountAmount, sale.Total })),
            AuditLog.Create("User", staff.Id, AttendanceKinds.LogoutAction, "User", staff.Id.ToString("D")),
            AuditLog.Create("User", admin.Id, "Setting.Changed", "SystemSetting", "sales.maxDiscount",
                newValues: JsonSerializer.Serialize(new { key = "sales.maxDiscount", value = 10m })));

        db.Sales.Add(sale);
        await db.SaveChangesAsync();

        var now = DateTimeOffset.UtcNow;
        return new Seeded(staff.Id, staff.FullName!, shift.Id, sale.Id, invoiceNumber, sale.Total,
            adminToken, staffToken, now.AddHours(-2), now.AddHours(2));
    }

    private async Task<HttpResponseMessage> GetAsync(string path, string? token)
    {
        using var client = _factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        if (token is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await client.SendAsync(request);
    }

    private static string Range(DateTimeOffset from, DateTimeOffset to) =>
        $"from={Uri.EscapeDataString(from.ToString("O"))}&to={Uri.EscapeDataString(to.ToString("O"))}";

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        using var document = JsonDocument.Parse(text);
        return document.RootElement.Clone();
    }

    [Fact]
    public async Task Admin_reads_the_day_timeline_with_logins_shift_and_sale()
    {
        var s = await SeedAsync();
        var response = await GetAsync($"/api/attendance/timeline?{Range(s.From, s.To)}&pageSize=100", s.AdminToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await JsonAsync(response);
        var items = body.GetProperty("items").EnumerateArray().ToList();
        var kinds = items.Select(i => i.GetProperty("kind").GetString()).ToList();

        Assert.Contains(AttendanceKinds.Login, kinds);
        Assert.Contains(AttendanceKinds.ShiftOpen, kinds);
        Assert.Contains(AttendanceKinds.SalePaid, kinds);
        Assert.Contains(AttendanceKinds.Logout, kinds);
        Assert.Contains(AttendanceKinds.OtherChange, kinds);

        // The in-memory database keeps the rows of earlier tests in this class, so this test picks its own rows by id.
        var saleEvent = items.Single(i => i.GetProperty("invoiceNumber").GetString() == s.InvoiceNumber);
        Assert.Equal(s.SaleTotal, saleEvent.GetProperty("amount").GetDecimal());
        Assert.Equal(s.InvoiceNumber, saleEvent.GetProperty("invoiceNumber").GetString());

        var shiftEvent = items.Single(i => i.GetProperty("entityId").GetString() == s.ShiftId.ToString("D"));
        Assert.Equal(200m, shiftEvent.GetProperty("amount").GetDecimal());
        Assert.Equal(s.StaffName, shiftEvent.GetProperty("userName").GetString());
    }

    [Fact]
    public async Task Kind_filter_returns_only_that_group()
    {
        var s = await SeedAsync();
        var response = await GetAsync($"/api/attendance/timeline?{Range(s.From, s.To)}&kind=auth&pageSize=100", s.AdminToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var kinds = (await JsonAsync(response)).GetProperty("items").EnumerateArray()
            .Select(i => i.GetProperty("kind").GetString()).Distinct().ToList();

        Assert.Equal(2, kinds.Count);
        Assert.Contains(AttendanceKinds.Login, kinds);
        Assert.Contains(AttendanceKinds.Logout, kinds);
    }

    [Fact]
    public async Task Staff_filter_keeps_only_that_users_rows()
    {
        var s = await SeedAsync();
        var response = await GetAsync($"/api/attendance/timeline?{Range(s.From, s.To)}&staffUserId={s.StaffId}&pageSize=100", s.AdminToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var users = (await JsonAsync(response)).GetProperty("items").EnumerateArray()
            .Select(i => i.GetProperty("userId").GetString()).Distinct().ToList();

        Assert.Single(users);
        Assert.Equal(s.StaffId.ToString("D"), users[0]);
    }

    [Fact]
    public async Task Staff_summary_counts_that_users_logins_shifts_and_invoices()
    {
        var s = await SeedAsync();
        var response = await GetAsync($"/api/attendance/staff?{Range(s.From, s.To)}", s.AdminToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var row = (await JsonAsync(response)).EnumerateArray()
            .Single(r => r.GetProperty("userId").GetString() == s.StaffId.ToString("D"));

        Assert.Equal(s.StaffName, row.GetProperty("userName").GetString());
        Assert.Equal(1, row.GetProperty("logins").GetInt32());
        Assert.Equal(1, row.GetProperty("shiftsOpened").GetInt32());
        Assert.Equal(1, row.GetProperty("invoices").GetInt32());
        Assert.Equal(s.SaleTotal, row.GetProperty("salesTotal").GetDecimal());
    }

    [Fact]
    public async Task Shift_summary_links_the_shift_to_what_was_billed_on_it()
    {
        var s = await SeedAsync();
        var response = await GetAsync($"/api/attendance/shifts?{Range(s.From, s.To)}", s.AdminToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var row = (await JsonAsync(response)).EnumerateArray()
            .Single(r => r.GetProperty("shiftId").GetString() == s.ShiftId.ToString("D"));

        Assert.Equal(s.StaffName, row.GetProperty("staffName").GetString());
        Assert.Equal("Open", row.GetProperty("status").GetString());
        Assert.Equal(1, row.GetProperty("invoices").GetInt32());
        Assert.Equal(s.SaleTotal, row.GetProperty("salesTotal").GetDecimal());
    }

    [Fact]
    public async Task Staff_is_forbidden_and_anonymous_is_rejected()
    {
        var s = await SeedAsync();
        var path = $"/api/attendance/timeline?{Range(s.From, s.To)}";

        Assert.Equal(HttpStatusCode.Forbidden, (await GetAsync(path, s.StaffToken)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await GetAsync(path, null)).StatusCode);
    }

    [Fact]
    public async Task A_range_that_is_backwards_or_too_long_is_refused()
    {
        var s = await SeedAsync();

        var backwards = await GetAsync($"/api/attendance/timeline?{Range(s.To, s.From)}", s.AdminToken);
        var tooLong = await GetAsync($"/api/attendance/timeline?{Range(s.From, s.From.AddDays(90))}", s.AdminToken);
        var badKind = await GetAsync($"/api/attendance/timeline?{Range(s.From, s.To)}&kind=everything", s.AdminToken);

        Assert.Equal(HttpStatusCode.BadRequest, backwards.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, tooLong.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, badKind.StatusCode);
    }

    [Fact]
    public async Task Page_size_is_capped_so_one_request_never_reads_the_whole_trail()
    {
        var s = await SeedAsync();
        var response = await GetAsync($"/api/attendance/timeline?{Range(s.From, s.To)}&pageSize=5000", s.AdminToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(200, (await JsonAsync(response)).GetProperty("pageSize").GetInt32());
    }
}
