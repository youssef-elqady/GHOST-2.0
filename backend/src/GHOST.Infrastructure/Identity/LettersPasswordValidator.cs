using Microsoft.AspNetCore.Identity;

namespace GHOST.Infrastructure.Identity;

/// <summary>
/// The owner's password rule: letters and numbers together, no symbol or capital-letter requirement.
/// ASP.NET Identity can require a digit but has no "any letter" rule, so this adds that one check.
/// </summary>
public sealed class LettersPasswordValidator : IPasswordValidator<ApplicationUser>
{
    public const string ErrorCode = "PasswordRequiresLetter";

    public Task<IdentityResult> ValidateAsync(UserManager<ApplicationUser> manager, ApplicationUser user, string? password)
    {
        if (!string.IsNullOrEmpty(password) && password.Any(char.IsLetter))
            return Task.FromResult(IdentityResult.Success);

        return Task.FromResult(IdentityResult.Failed(new IdentityError
        {
            Code = ErrorCode,
            Description = "Passwords must have at least one letter."
        }));
    }
}
