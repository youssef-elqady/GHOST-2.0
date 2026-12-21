using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using GHOST.API.Authentication;
using GHOST.Domain.Entities;
using GHOST.Infrastructure.Identity;
using GHOST.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace GHOST.Tests.Api;

/// <summary>
/// DEF-1 (owner's item 7, 20 Dec 2026): two rows for one item. The API accepted a product whose name differed from an
/// existing one only by spacing, case or an Arabic letter variant, so the venue ended up with two prices and two stock
/// balances for the same thing. These tests call the real endpoints over HTTP with real tokens. The database is the EF
/// in-memory provider, so this proves the endpoint contract and the handler rule, not SQL Server behavior.
/// </summary>
public sealed class ProductNameUniquenessTests : IClassFixture<RefundApiFactory>
{
    private readonly RefundApiFactory _factory;

    public ProductNameUniquenessTests(RefundApiFactory factory) => _factory = factory;

    private async Task<(string Admin, string Staff)> TokensAsync()
    {
        using var scope = _factory.Services.CreateScope();
        var sp = scope.ServiceProvider;
        var db = sp.GetRequiredService<GHOSTDbContext>();
        var jwt = sp.GetRequiredService<JwtTokenService>();

        string Token(string prefix, string role)
        {
            var name = prefix + "_" + Guid.NewGuid().ToString("N")[..8];
            var user = new ApplicationUser { UserName = name, NormalizedUserName = name.ToUpperInvariant(), FullName = name, IsActive = true };
            db.Users.Add(user);
            var family = Guid.NewGuid();
            var now = DateTimeOffset.UtcNow;
            db.RefreshTokens.Add(RefreshToken.Issue(user.Id, family, new string('a', 64), now, TimeSpan.FromDays(7), now.AddDays(30)));
            return jwt.CreateAccessToken(user, [role], family).Value;
        }

        var admin = Token("pn_adm", "Admin");
        var staff = Token("pn_stf", "Staff");
        await db.SaveChangesAsync();
        return (admin, staff);
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, string token, object? body = null)
    {
        using var client = _factory.CreateClient();
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body is not null) request.Content = JsonContent.Create(body);
        return await client.SendAsync(request);
    }

    private Task<HttpResponseMessage> CreateProductAsync(string token, string name, decimal? salePrice = 20m)
        => SendAsync(HttpMethod.Post, "/api/products", token, new
        {
            name,
            category = "مشروبات",
            unit = "قطعة",
            salePrice,
            minStock = 0,
            trackStock = true,
        });

    private async Task<string> ErrorOfAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        using var document = JsonDocument.Parse(text);
        return document.RootElement.TryGetProperty("error", out var error) ? error.GetString() ?? string.Empty : text;
    }

    private async Task<int> CountAsync(string token, string search)
    {
        var response = await SendAsync(HttpMethod.Get, "/api/products?search=" + Uri.EscapeDataString(search), token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var text = await response.Content.ReadAsStringAsync();
        using var document = JsonDocument.Parse(text);
        return document.RootElement.GetArrayLength();
    }

    [Fact]
    public async Task A_second_product_whose_name_differs_only_by_spacing_is_refused_and_names_the_existing_one()
    {
        var (admin, _) = await TokensAsync();
        var name = "كولا " + Guid.NewGuid().ToString("N")[..8];

        var first = await CreateProductAsync(admin, name);
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);

        // The same name with the spaces a person leaves behind when typing or pasting.
        var second = await CreateProductAsync(admin, "  " + name.Replace(" ", "   ") + "  ");
        Assert.Equal(HttpStatusCode.BadRequest, second.StatusCode);
        Assert.Contains(name.Trim(), await ErrorOfAsync(second));
        Assert.Equal(1, await CountAsync(admin, name.Trim()));
    }

    [Fact]
    public async Task A_second_product_whose_name_differs_only_by_case_is_refused()
    {
        var (admin, _) = await TokensAsync();
        var suffix = Guid.NewGuid().ToString("N")[..8];

        Assert.Equal(HttpStatusCode.Created, (await CreateProductAsync(admin, "Cola-" + suffix)).StatusCode);

        var second = await CreateProductAsync(admin, "COLA-" + suffix);
        Assert.Equal(HttpStatusCode.BadRequest, second.StatusCode);
        Assert.Contains("Cola-" + suffix, await ErrorOfAsync(second));
        Assert.Equal(1, await CountAsync(admin, "Cola-" + suffix));
    }

    [Fact]
    public async Task A_second_product_whose_name_differs_only_by_an_Arabic_letter_variant_is_refused()
    {
        var (admin, _) = await TokensAsync();
        var suffix = Guid.NewGuid().ToString("N")[..8];

        Assert.Equal(HttpStatusCode.Created, (await CreateProductAsync(admin, "أحمد-" + suffix)).StatusCode);

        // The same name typed with a plain alef instead of the hamza form: one item, not two.
        var second = await CreateProductAsync(admin, "احمد-" + suffix);
        Assert.Equal(HttpStatusCode.BadRequest, second.StatusCode);
        Assert.Contains("أحمد-" + suffix, await ErrorOfAsync(second));
    }

    [Fact]
    public async Task A_cashier_quick_add_cannot_create_a_second_row_for_an_existing_item()
    {
        var (_, staff) = await TokensAsync();
        var name = "شيبسي-" + Guid.NewGuid().ToString("N")[..8];

        // A cashier quick-add carries no price: the product waits for the Admin. The name rule applies all the same.
        Assert.Equal(HttpStatusCode.Created, (await CreateProductAsync(staff, name, salePrice: null)).StatusCode);

        var second = await CreateProductAsync(staff, name.ToUpperInvariant(), salePrice: null);
        Assert.Equal(HttpStatusCode.BadRequest, second.StatusCode);
        Assert.Contains(name, await ErrorOfAsync(second));
    }

    [Fact]
    public async Task Renaming_a_product_onto_another_products_name_is_refused_and_its_own_name_is_allowed()
    {
        var (admin, _) = await TokensAsync();
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var first = "عصير-" + suffix;
        var second = "سحلب-" + suffix;

        var createdFirst = await CreateProductAsync(admin, first);
        Assert.Equal(HttpStatusCode.Created, createdFirst.StatusCode);
        var createdSecond = await CreateProductAsync(admin, second);
        Assert.Equal(HttpStatusCode.Created, createdSecond.StatusCode);

        using var document = JsonDocument.Parse(await createdSecond.Content.ReadAsStringAsync());
        var secondId = document.RootElement.GetProperty("id").GetString();

        var ontoAnother = await SendAsync(HttpMethod.Put, $"/api/products/{secondId}/name", admin, new { name = first });
        Assert.Equal(HttpStatusCode.BadRequest, ontoAnother.StatusCode);
        Assert.Contains(first, await ErrorOfAsync(ontoAnother));

        // Its own name in another case is still its own row: renaming it must not be refused as a duplicate of itself.
        var ownName = await SendAsync(HttpMethod.Put, $"/api/products/{secondId}/name", admin, new { name = second.ToUpperInvariant() });
        Assert.Equal(HttpStatusCode.OK, ownName.StatusCode);
    }

    [Fact]
    public async Task An_ingredient_cannot_take_a_name_a_product_already_has()
    {
        var (admin, _) = await TokensAsync();
        var name = "ليمون-" + Guid.NewGuid().ToString("N")[..8];

        Assert.Equal(HttpStatusCode.Created, (await CreateProductAsync(admin, name)).StatusCode);

        var ingredient = await SendAsync(HttpMethod.Post, "/api/ingredients", admin, new { name, unit = "كجم" });
        Assert.Equal(HttpStatusCode.BadRequest, ingredient.StatusCode);
        Assert.Contains(name, await ErrorOfAsync(ingredient));
    }

    [Fact]
    public async Task Names_that_are_actually_different_stay_allowed()
    {
        var (admin, _) = await TokensAsync();
        var suffix = Guid.NewGuid().ToString("N")[..8];

        // The venue sells a lemon drink and keeps lemons as an ingredient: two items, two names, both allowed.
        Assert.Equal(HttpStatusCode.Created, (await CreateProductAsync(admin, "ليمون-" + suffix)).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await CreateProductAsync(admin, "ليمون-" + suffix + " (خامة)")).StatusCode);
    }
}
