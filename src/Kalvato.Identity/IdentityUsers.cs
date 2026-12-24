using System.Security.Claims;
using Microsoft.AspNetCore.Identity;

namespace Kalvato.Identity;

/// <summary>Finds the owner of a personal token in ASP.NET Core Identity.</summary>
internal sealed class IdentityUsers<TUser>(SignInManager<TUser> signIn, KalvatoIdentityOptions options) : IKalvatoUserSource where TUser : class
{
    public async Task<ClaimsPrincipal?> FindAsync(string userId, CancellationToken cancellationToken)
    {
        var users = signIn.UserManager;
        if (await users.FindByIdAsync(userId) is not { } user
            || !await signIn.CanSignInAsync(user)
            || (users.SupportsUserLockout && await users.IsLockedOutAsync(user))
            || (options.RequireTwoFactor && !await users.GetTwoFactorEnabledAsync(user)))
        {
            return null;
        }

        return await signIn.CreateUserPrincipalAsync(user);
    }
}
