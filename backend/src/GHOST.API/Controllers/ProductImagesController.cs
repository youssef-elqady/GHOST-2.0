using System.Text.Json;
using GHOST.API.Security;
using GHOST.Application.Abstractions.Auditing;
using GHOST.Application.Abstractions.CurrentUser;
using GHOST.Domain.Entities;
using GHOST.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace GHOST.API.Controllers;

/// <summary>Product photos. Everyone signed in can see them; only an Admin uploads or removes one.</summary>
[ApiController]
[Authorize(Policy = AuthorizationPolicies.StaffOrAdmin)]
[Route("api/products")]
public sealed class ProductImagesController : ControllerBase
{
    private const int MaxBytes = 1_500_000;
    private readonly GHOSTDbContext _db;
    private readonly ICurrentUser _currentUser;
    private readonly IAuditTrail _audit;

    public ProductImagesController(GHOSTDbContext db, ICurrentUser currentUser, IAuditTrail audit)
    {
        _db = db; _currentUser = currentUser; _audit = audit;
    }

    public sealed record ProductImageInfo(Guid ProductId, long Version);

    /// <summary>Which products have a photo and its version, so the client downloads only what it needs.</summary>
    [HttpGet("images")]
    public async Task<IActionResult> List(CancellationToken ct)
        => Ok((await _db.ProductImages.AsNoTracking().Where(i => !i.IsHidden).Select(i => new { i.ProductId, i.UpdatedAt }).ToListAsync(ct))
            .Select(i => new ProductImageInfo(i.ProductId, i.UpdatedAt.UtcTicks)));

    [HttpGet("{id:guid}/image")]
    public async Task<IActionResult> Get(Guid id, CancellationToken ct)
    {
        var image = await _db.ProductImages.AsNoTracking().FirstOrDefaultAsync(i => i.ProductId == id && !i.IsHidden, ct);
        if (image is null) return NotFound();
        Response.Headers.CacheControl = "private, max-age=86400";
        return File(image.Data, image.ContentType);
    }

    [HttpPut("{id:guid}/image")]
    [Authorize(Policy = AuthorizationPolicies.AdminOnly)]
    [RequestSizeLimit(2_000_000)]
    public async Task<IActionResult> Put(Guid id, IFormFile file, CancellationToken ct)
    {
        if (_currentUser.UserId is not { } userId) return Unauthorized();
        if (file is null || file.Length == 0) return BadRequest(new { error = "Choose an image file." });
        if (file.Length > MaxBytes) return BadRequest(new { error = "The image is larger than 1.5 MB." });
        if (!await _db.Products.AnyAsync(p => p.Id == id, ct)) return NotFound();

        byte[] data;
        await using (var stream = file.OpenReadStream())
        using (var buffer = new MemoryStream()) { await stream.CopyToAsync(buffer, ct); data = buffer.ToArray(); }

        var type = Sniff(data);
        if (type is null) return BadRequest(new { error = "Only PNG, JPEG or WebP images are accepted." });

        var existing = await _db.ProductImages.FirstOrDefaultAsync(i => i.ProductId == id, ct);
        if (existing is null) _db.ProductImages.Add(new ProductImage(id, type, data, userId));
        else existing.Replace(type, data, userId);
        _audit.Record(userId, "Product.ImageSet", "Product", id.ToString(), JsonSerializer.Serialize(new { bytes = data.Length, type }));
        await _db.SaveChangesAsync(ct);
        return NoContent();
    }

    [HttpDelete("{id:guid}/image")]
    [Authorize(Policy = AuthorizationPolicies.AdminOnly)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        if (_currentUser.UserId is not { } userId) return Unauthorized();
        var existing = await _db.ProductImages.FirstOrDefaultAsync(i => i.ProductId == id, ct);
        if (existing is null || existing.IsHidden) return NoContent();
        existing.Hide(userId);
        _audit.Record(userId, "Product.ImageRemoved", "Product", id.ToString());
        await _db.SaveChangesAsync(ct);
        return NoContent();
    }

    /// <summary>Content type from the file's own first bytes, never from the name or the header the client sent.</summary>
    internal static string? Sniff(byte[] d)
    {
        if (d.Length > 8 && d[0] == 0x89 && d[1] == 0x50 && d[2] == 0x4E && d[3] == 0x47) return "image/png";
        if (d.Length > 3 && d[0] == 0xFF && d[1] == 0xD8 && d[2] == 0xFF) return "image/jpeg";
        if (d.Length > 12 && d[0] == 0x52 && d[1] == 0x49 && d[2] == 0x46 && d[3] == 0x46 && d[8] == 0x57 && d[9] == 0x45 && d[10] == 0x42 && d[11] == 0x50) return "image/webp";
        return null;
    }
}
