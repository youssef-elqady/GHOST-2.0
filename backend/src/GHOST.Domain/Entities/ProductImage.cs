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

    /// <summary>A hidden image never renders again, but the row stays so nothing is ever destroyed.</summary>
    public bool IsHidden { get; private set; }

    private ProductImage()
    {
    }

    public ProductImage(Guid productId, string contentType, byte[] data, Guid updatedById)
    {
        ProductId = productId;
        Replace(contentType, data, updatedById);
    }

    public void Hide(Guid updatedById)
    {
        IsHidden = true;
        UpdatedById = updatedById;
        UpdatedAt = GhostClock.UtcNow;
    }

    public void Replace(string contentType, byte[] data, Guid updatedById)
    {
        IsHidden = false;
        ContentType = contentType;
        Data = data;
        UpdatedById = updatedById;
        UpdatedAt = GhostClock.UtcNow;
    }
}
