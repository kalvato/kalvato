using System.Security.Claims;
using System.Security.Cryptography;
using Kalvato.Languages;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Kalvato.Identity;

/// <summary>Sign-in with an account of another service, such as Google or Microsoft, and acting as another user.</summary>
internal sealed partial class IdentityPages<TUser>
{
    private const string NotNow = "This account cannot sign in at the moment.";

    private void MapExternal(RouteGroupBuilder group)
    {
        Post(group, "/external", StartExternalAsync, visit => SignInPageAsync(visit, Expired)).AllowAnonymous();
        Get(group, "/external/done", FinishExternalAsync).AllowAnonymous();
        PostUser(group, "/external/connect", ConnectAsync);
        PostUser(group, "/external/remove", DisconnectAsync);
        Get(group, "/external/connected", visit => WithUserAsync(visit, user => ConnectedAsync(visit, user))).RequireAuthorization();
        if (options.AllowActingAs)
        {
            Get(group, "/act-as", ActAsync).RequireAuthorization();
        }

        group.MapPost("/act-back", (Delegate)ActBackAsync).RequireAuthorization();
    }

    /// <summary>The services that the app has registered with a name to show, for example with AddGoogle.</summary>
    private static async Task<IReadOnlyList<AuthenticationScheme>> ServicesAsync(Visit visit) => [.. await visit.SignIn.GetExternalAuthenticationSchemesAsync()];

    private static async Task<PageWriter> AddServicesAsync(PageWriter page, Visit visit)
    {
        foreach (var service in await ServicesAsync(visit))
        {
            page.LeadsAway = true;
            page.Form(visit.Http, visit.Address("/external"), visit.ReturnUrl).Raw(Hidden("service", service.Name))
                .Raw("<button class=\"plain\">").Raw(PageWriter.Encode(Text.Get("Sign in with {name}", ("name", service.DisplayName)))).Raw("</button></form>");
        }

        return page;
    }

    private static string Hidden(string name, string value) => $"<input type=\"hidden\" name=\"{name}\" value=\"{PageWriter.Encode(value)}\">";

    private static async Task<IResult?> ChallengeAsync(Visit visit, string done, string? userId)
    {
        var name = visit.Field("service");
        if (!(await ServicesAsync(visit)).Any(service => service.Name == name))
        {
            return null;
        }

        // The service sends the browser back here, and the framework checks that it is the same browser and the same user.
        return Results.Challenge(visit.SignIn.ConfigureExternalAuthenticationProperties(name, visit.Address(done) + visit.Query(), userId), [name]);
    }

    private async Task<IResult> StartExternalAsync(Visit visit) => await ChallengeAsync(visit, "/external/done", null) ?? await SignInPageAsync(visit, Expired);

    private async Task<IResult> FinishExternalAsync(Visit visit)
    {
        if (await visit.SignIn.GetExternalLoginInfoAsync() is not { } info)
        {
            return await SignInPageAsync(visit, Expired);
        }

        var result = await visit.SignIn.ExternalLoginSignInAsync(info.LoginProvider, info.ProviderKey, isPersistent: false, bypassTwoFactor: false);
        if (result is { Succeeded: false, RequiresTwoFactor: false, IsLockedOut: false, IsNotAllowed: false } && await MatchAsync(visit, info))
        {
            result = await visit.SignIn.ExternalLoginSignInAsync(info.LoginProvider, info.ProviderKey, isPersistent: false, bypassTwoFactor: false);
        }

        if (result.Succeeded)
        {
            return Go(visit);
        }

        if (result.RequiresTwoFactor)
        {
            return Results.LocalRedirect(visit.Address("/code") + visit.Query());
        }

        await visit.Http.SignOutAsync(IdentityConstants.ExternalScheme);
        return await SignInPageAsync(visit, result.IsLockedOut || result.IsNotAllowed ? NotNow : "This sign-in is not connected to an account here. Sign in another way first, then connect it on the page of your account.");
    }

    /// <summary>
    /// Connects a new sign-in to the account with the same address, or makes one. An address proves something only when the service has checked it,
    /// so the app has to name such services. The account must have proved the same address too, or somebody could have prepared it.
    /// </summary>
    private async Task<bool> MatchAsync(Visit visit, ExternalLoginInfo info)
    {
        var email = info.Principal.FindFirstValue(ClaimTypes.Email)?.Trim();
        if (!options.TrustEmailFrom.Contains(info.LoginProvider) || email is null || !IsEmail(email) || !visit.Users.Options.User.RequireUniqueEmail || !visit.Users.SupportsUserLogin)
        {
            return false;
        }

        var user = await visit.Users.FindByEmailAsync(email);
        if (user is null)
        {
            if (!options.AllowSignUp)
            {
                return false;
            }

            user = await NewUserAsync(visit.Http.RequestServices, email);
            if (!(await visit.Users.CreateAsync(user)).Succeeded)
            {
                return false;
            }
        }
        else if (!await visit.Users.IsEmailConfirmedAsync(user))
        {
            return false;
        }

        return (await visit.Users.AddLoginAsync(user, info)).Succeeded;
    }

    // Connected sign-ins on the account page

    private static async Task AddConnectionsAsync(PageWriter page, Visit visit, TUser user, bool hasPassword)
    {
        var services = await ServicesAsync(visit);
        if (services.Count == 0 || !visit.Users.SupportsUserLogin)
        {
            return;
        }

        var logins = await visit.Users.GetLoginsAsync(user);
        page.LeadsAway = true;
        page.Raw("<section>").Say("h2", "Other ways to sign in");
        foreach (var service in services)
        {
            var login = logins.FirstOrDefault(item => item.LoginProvider == service.Name);
            if (login is not null && !hasPassword && logins.Count == 1)
            {
                page.Say("p", "{name} is connected. It is your only way to sign in.", ("name", service.DisplayName));
                continue;
            }

            page.Form(visit.Http, visit.Address(login is null ? "/external/connect" : "/external/remove"), visit.ReturnUrl).Raw(Hidden("service", service.Name));
            if (hasPassword)
            {
                page.Input("confirm", "Current password", "type=\"password\" autocomplete=\"current-password\" maxlength=\"256\" dir=\"ltr\"", id: "confirm-" + service.Name);
            }

            page.Raw("<button class=\"plain\">").Raw(PageWriter.Encode(Text.Get(login is null ? "Connect {name}" : "Disconnect {name}", ("name", service.DisplayName)))).Raw("</button></form>");
        }

        page.Raw("</section>");
    }

    /// <summary>Another way in needs the password, so that an open computer is not enough. Whoever has no password came in with such a service.</summary>
    private static async Task<bool> MayChangeAsync(Visit visit, TUser user) => !await visit.Users.HasPasswordAsync(user) || await IsConfirmedAsync(visit, user);

    private async Task<IResult> ConnectAsync(Visit visit, TUser user) =>
        !await MayChangeAsync(visit, user) ? await AccountPageAsync(visit, user, WrongPassword)
        : await ChallengeAsync(visit, "/external/connected", await visit.Users.GetUserIdAsync(user)) ?? await AccountPageAsync(visit, user, Expired);

    private async Task<IResult> ConnectedAsync(Visit visit, TUser user)
    {
        if (await visit.SignIn.GetExternalLoginInfoAsync(await visit.Users.GetUserIdAsync(user)) is not { } info)
        {
            return await AccountPageAsync(visit, user, Expired);
        }

        await visit.Http.SignOutAsync(IdentityConstants.ExternalScheme);
        if (!(await visit.Users.AddLoginAsync(user, info)).Succeeded)
        {
            return await AccountPageAsync(visit, user, "This sign-in belongs to another account already.");
        }

        await visit.SignIn.RefreshSignInAsync(user);
        return Results.LocalRedirect(visit.Address("/"));
    }

    private async Task<IResult> DisconnectAsync(Visit visit, TUser user)
    {
        if (!await MayChangeAsync(visit, user))
        {
            return await AccountPageAsync(visit, user, WrongPassword);
        }

        var logins = await visit.Users.GetLoginsAsync(user);
        if (logins.FirstOrDefault(item => item.LoginProvider == visit.Field("service")) is { } login && (logins.Count > 1 || await visit.Users.HasPasswordAsync(user)))
        {
            Check(await visit.Users.RemoveLoginAsync(user, login.LoginProvider, login.ProviderKey));
            await visit.SignIn.RefreshSignInAsync(user);
        }

        return Results.LocalRedirect(visit.Address("/"));
    }

    // Acting as another user

    /// <summary>Opens the panel as another user. The link comes from the page of users, works for one minute, and only for the person who asked for it.</summary>
    private async Task<IResult> ActAsync(Visit visit)
    {
        if (ActingLink.Read(visit.Http.RequestServices, visit.Http.Request.Query["link"].ToString()) is not { } link
            || visit.Users.GetUserId(visit.Http.User) != link.Actor || Actor.Of(visit.Http.User) is not null
            || await visit.Users.GetUserAsync(visit.Http.User) is not { } actor || await visit.Users.FindByIdAsync(link.Target) is not { } target || !await MayEnterAsync(visit, target))
        {
            return DeniedPage(visit);
        }

        // A cookie can be renewed, so the end is part of the sign-in as well.
        var end = DateTimeOffset.UtcNow.AddHours(1);
        var claims = new List<Claim> { Actor.End(end), new(Actor.IdClaim, link.Actor), new(Actor.NameClaim, await visit.Users.GetUserNameAsync(actor) ?? link.Actor) };
        await SwitchAsync(visit, target, claims, new AuthenticationProperties { IsPersistent = false, AllowRefresh = false, ExpiresUtc = end });
        return Results.LocalRedirect(Home(visit.Http));
    }

    private async Task<IResult> ActBackAsync(HttpContext http)
    {
        if (!CookieSetup.IsPanelRequest(http.Request) && !await http.RequestServices.GetRequiredService<IAntiforgery>().IsRequestValidAsync(http))
        {
            return Results.LocalRedirect(http.Request.PathBase.ToUriComponent() + options.Path + "/");
        }

        var visit = Open(http, null);
        if (Actor.Of(http.User) is { } id)
        {
            if (await visit.Users.FindByIdAsync(id) is { } actor && await MayEnterAsync(visit, actor))
            {
                await SwitchAsync(visit, actor, [], new AuthenticationProperties { IsPersistent = false });
            }
            else
            {
                await visit.SignIn.SignOutAsync();
            }
        }

        return CookieSetup.IsPanelRequest(http.Request) ? Results.NoContent() : Results.LocalRedirect(Home(http));
    }

    private static async Task<bool> MayEnterAsync(Visit visit, TUser user) =>
        await visit.SignIn.CanSignInAsync(user) && !(visit.Users.SupportsUserLockout && await visit.Users.IsLockedOutAsync(user));

    /// <summary>The second step belongs to the person at the keyboard, so it stays.</summary>
    private static Task SwitchAsync(Visit visit, TUser user, IEnumerable<Claim> claims, AuthenticationProperties properties) =>
        visit.SignIn.SignInWithClaimsAsync(user, properties, [.. visit.Http.User.FindAll("amr").Select(claim => new Claim("amr", claim.Value)), .. claims]);

    private IResult ActingPage(Visit visit)
    {
        var page = new PageWriter().Say("h1", "Your account")
            .Say("p", "You are acting as {name}. The settings of that account are closed to you.", ("name", visit.Http.User.Identity?.Name))
            .Form(visit.Http, visit.Address("/act-back")).Submit("Stop acting as this user");
        return page.Page(visit.Http, options, "Your account");
    }
}

/// <summary>A link that lets one person act as another. It is signed, so nobody can write one.</summary>
internal static class ActingLink
{
    private const char Separator = '\n';

    public static string Create(IServiceProvider services, string actor, string target) => Protector(services).Protect(actor + Separator + target, TimeSpan.FromMinutes(1));

    public static (string Actor, string Target)? Read(IServiceProvider services, string link)
    {
        try
        {
            return link.Length is 0 or > 4096 || Protector(services).Unprotect(link).Split(Separator) is not [var actor, var target] ? null : (actor, target);
        }
        catch (CryptographicException)
        {
            return null;
        }
    }

    private static ITimeLimitedDataProtector Protector(IServiceProvider services) =>
        services.GetRequiredService<IDataProtectionProvider>().CreateProtector("Kalvato.Identity.ActAs").ToTimeLimitedDataProtector();
}
