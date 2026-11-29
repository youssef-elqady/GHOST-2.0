using GHOST.Domain.Common;
namespace GHOST.Domain.Entities;

/// <summary>Photo of a product, kept apart from the product row so product lists never load image bytes.</summary>
public sealed class ProductImage
{
    public Guid ProductId { get; private set; }

    public string ContentType { get; private set; } = string.Empty;

    public byte[] Data { get; private set; } = Array.Empty<byte>();

    public Guid UpdatedById { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    private ProductImage()
    {
    }

    public ProductImage(Guid productId, string contentType, byte[] data, Guid updatedById)
    {
        ProductId = productId;
        Replace(contentType, data, updatedById);
    }

    public void Replace(string contentType, byte[] data, Guid updatedById)
    {
        ContentType = contentType;
        Data = data;
        UpdatedById = updatedById;
        UpdatedAt = GhostClock.UtcNow;
    }
}
