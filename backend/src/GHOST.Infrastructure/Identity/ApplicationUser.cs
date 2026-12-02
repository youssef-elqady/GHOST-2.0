using GHOST.Domain.Common;
using Microsoft.AspNetCore.Identity;

namespace GHOST.Infrastructure.Identity;

public sealed class ApplicationUser : IdentityUser<Guid>
{
    public ApplicationUser()
    {
        Id = Guid.NewGuid();
        SecurityStamp = Guid.NewGuid().ToString();
        ConcurrencyStamp = Guid.NewGuid().ToString();
        LockoutEnabled = true;
    }

    public string FullName { get; set; } = string.Empty;

    /// <summary>The name the greeting uses ("مرحبا يا ..."). Set by the admin; empty means the greeting falls back to FullName.</summary>
    public string? WelcomeName { get; set; }

    public bool IsActive { get; set; } = true;

    public bool MustChangePassword { get; set; }

    public DateTimeOffset CreatedAt { get; set; } = GhostClock.UtcNow;

    public DateTimeOffset? UpdatedAt { get; set; }

    public Guid? CreatedByAdminId { get; set; }
}
