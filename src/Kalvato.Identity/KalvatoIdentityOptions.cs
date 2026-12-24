using System.Security.Claims;

namespace Kalvato.Identity;

/// <summary>Settings of the sign-in pages.</summary>
public sealed class KalvatoIdentityOptions
{
    /// <summary>Where the pages are. Sign-in is at "/account/sign-in".</summary>
    public string Path { get; set; } = "/account";

    /// <summary>True when nobody may open a panel without two-step sign-in. People without it set it up after their next sign-in.</summary>
    public bool RequireTwoFactor { get; set; }

    /// <summary>
    /// Says if a user signed in with two steps. The usual sign-in of ASP.NET Core Identity and many other sign-in services write "mfa" into the "amr" claim.
    /// </summary>
    public Func<ClaimsPrincipal, bool> HasTwoFactor { get; set; } = user => user.HasClaim("amr", "mfa");

    /// <summary>The panel whose name, logo, color and languages the pages use.</summary>
    public string Panel { get; set; } = "default";

    /// <summary>Where people go after they sign in without coming from another page. By default this is the first panel.</summary>
    public string? Home { get; set; }
}
