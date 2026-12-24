using System.Security.Claims;

namespace Kalvato;

/// <summary>
/// Finds a user of the host app for a personal token, with the roles that the user has now. Register your own as a scoped service.
/// Kalvato.Identity brings one for ASP.NET Core Identity. Without one, the panel offers no personal tokens.
/// </summary>
public interface IKalvatoUserSource
{
    /// <summary>Returns the user as after a normal sign-in, or null when the user is gone or may not sign in any more.</summary>
    /// <param name="userId">The identifier, the same as <see cref="KalvatoContext.UserId"/>.</param>
    /// <param name="cancellationToken">Ends when the request ends.</param>
    Task<ClaimsPrincipal?> FindAsync(string userId, CancellationToken cancellationToken);
}
