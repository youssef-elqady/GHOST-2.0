using GHOST.Infrastructure.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace GHOST.Tests.Identity;

public sealed class GhostIdentityServiceCollectionExtensionsTests
{
    [Fact]
    public void AddGhostIdentity_ConfiguresSharedPasswordAndLockoutPolicy()
    {
        var services = new ServiceCollection();
        services.AddGhostIdentity();

        using var provider = services.BuildServiceProvider();
        var options = provider.GetRequiredService<IOptions<IdentityOptions>>().Value;

        Assert.Equal(128, options.Stores.MaxLengthForKeys);
        Assert.False(options.User.RequireUniqueEmail);

        // Owner's rule (2026-12-02): 8 characters, letters and numbers, nothing stricter.
        Assert.Equal(8, options.Password.RequiredLength);
        Assert.Equal(1, options.Password.RequiredUniqueChars);
        Assert.True(options.Password.RequireDigit);
        Assert.False(options.Password.RequireLowercase);
        Assert.False(options.Password.RequireUppercase);
        Assert.False(options.Password.RequireNonAlphanumeric);
        Assert.Contains(
            provider.GetServices<IPasswordValidator<ApplicationUser>>(),
            validator => validator is LettersPasswordValidator);

        Assert.True(options.Lockout.AllowedForNewUsers);
        Assert.Equal(5, options.Lockout.MaxFailedAccessAttempts);
        Assert.Equal(TimeSpan.FromMinutes(15), options.Lockout.DefaultLockoutTimeSpan);
    }
}
