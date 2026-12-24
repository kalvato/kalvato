using System.Security.Claims;
using Microsoft.AspNetCore.Http;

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

    /// <summary>True to let people who forgot their password ask for a link by email. Your app sends it with its own IEmailSender for the user class.</summary>
    public bool AllowPasswordReset { get; set; }

    /// <summary>
    /// True to let everyone make an account with an email address. New accounts have no role, so protect your panel with a role or a policy.
    /// </summary>
    public bool AllowSignUp { get; set; }

    /// <summary>
    /// The sign-in services whose email addresses you trust, by scheme name, for example "Google". A person who comes from one of them gets into the account
    /// with the same confirmed address, or a new account when AllowSignUp is on. Name a service only if it checks that an address belongs to the person.
    /// Without this, people connect the service on the page of their account first.
    /// </summary>
    public ICollection<string> TrustEmailFrom { get; } = new HashSet<string>(StringComparer.Ordinal);

    /// <summary>
    /// True to let the people who manage users open the panel as another user, to see what that user sees. A bar shows it all the time,
    /// the history names both people, and it ends after an hour. Nobody can act as a person who manages users too. The button is on the pages of AddUsers.
    /// </summary>
    public bool AllowActingAs { get; set; }

    /// <summary>The address of the site for links in emails, for example "https://admin.example.com". In Development it is taken from the request.</summary>
    public string? SiteUrl { get; set; }

    /// <summary>The panel whose name, logo, color and languages the pages use.</summary>
    public string Panel { get; set; } = "default";

    /// <summary>Where people go after they sign in without coming from another page. By default this is the first panel.</summary>
    public string? Home { get; set; }

    /// <summary>A visitor can write any host name into a request, so links in messages take theirs from the settings.</summary>
    internal string Root(HttpContext http) =>
        (SiteUrl?.TrimEnd('/') ?? $"{http.Request.Scheme}://{http.Request.Host.ToUriComponent()}{http.Request.PathBase.ToUriComponent()}") + Path;
}
