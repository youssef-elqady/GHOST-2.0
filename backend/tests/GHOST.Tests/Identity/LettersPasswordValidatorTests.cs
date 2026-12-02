using GHOST.Infrastructure.Identity;

namespace GHOST.Tests.Identity;

public sealed class LettersPasswordValidatorTests
{
    private static Task<Microsoft.AspNetCore.Identity.IdentityResult> Check(string password)
        => new LettersPasswordValidator().ValidateAsync(null!, new ApplicationUser(), password);

    [Fact]
    public async Task AcceptsLettersAndNumbers()
    {
        var result = await Check("ghost2026");

        Assert.True(result.Succeeded);
    }

    [Fact]
    public async Task AcceptsArabicLetters()
    {
        var result = await Check("جوست2026");

        Assert.True(result.Succeeded);
    }

    [Fact]
    public async Task AcceptsAnyCaseMix()
    {
        var result = await Check("GHOST2026");

        Assert.True(result.Succeeded);
    }

    [Fact]
    public async Task RejectsDigitsOnly()
    {
        var result = await Check("12345678");

        Assert.False(result.Succeeded);
        Assert.Contains(result.Errors, error => error.Code == LettersPasswordValidator.ErrorCode);
    }

    [Fact]
    public async Task RejectsAnEmptyPassword()
    {
        var result = await Check("");

        Assert.False(result.Succeeded);
    }
}
