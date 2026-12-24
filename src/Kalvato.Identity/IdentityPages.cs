using System.Globalization;
using System.Runtime.CompilerServices;
using System.Security.Claims;
using Kalvato.AspNetCore;
using Kalvato.Languages;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Kalvato.Identity;

/// <summary>Sign-in, two-step sign-in, recovery codes and the password. The pages are plain forms and work without scripts.</summary>
internal sealed partial class IdentityPages<TUser>(KalvatoIdentityOptions options) : IIdentityPages where TUser : class
{
    private const string Expired = "This page was open for too long. Try again.";

    // One message for every reason, so nobody can find out which accounts exist.
    private const string Refused = "The name or the password is wrong, or there were too many attempts. After some minutes you can try again.";
    private const string WrongCode = "This code is not right. Use the newest one from your app.";
    private const string WrongPassword = "The password is wrong, or there were too many attempts.";
    private const string CodeInput = "type=\"text\" inputmode=\"numeric\" autocomplete=\"one-time-code\" maxlength=\"20\" dir=\"ltr\"";

    private delegate Task<IResult> Handler(Visit visit);

    public bool IsReady(IServiceProviderIsService services) => services.IsService(typeof(SignInManager<TUser>));

    public bool CanSend(IServiceProviderIsService services) => services.IsService(typeof(IEmailSender<TUser>));

    public void Map(RouteGroupBuilder group)
    {
        group.MapGet("/assets/{file}", (HttpContext http, string file) => EmbeddedUi.GetAsset(http, file)).AllowAnonymous();
        Get(group, "/sign-in", async visit => visit.Http.User.Identity?.IsAuthenticated == true ? Go(visit) : await SignInPageAsync(visit)).AllowAnonymous();
        Post(group, "/sign-in", SignInAsync, visit => SignInPageAsync(visit, Expired)).AllowAnonymous();
        Get(group, "/code", visit => SecondStepAsync(visit, isRecovery: false)).AllowAnonymous();
        Post(group, "/code", visit => CheckSecondStepAsync(visit, isRecovery: false), visit => Task.FromResult(CodePage(visit, false, Expired))).AllowAnonymous();
        Get(group, "/recovery", visit => SecondStepAsync(visit, isRecovery: true)).AllowAnonymous();
        Post(group, "/recovery", visit => CheckSecondStepAsync(visit, isRecovery: true), visit => Task.FromResult(CodePage(visit, true, Expired))).AllowAnonymous();
        Get(group, "/denied", visit => Task.FromResult(DeniedPage(visit))).AllowAnonymous();

        Get(group, "/", visit => WithUserAsync(visit, user => AccountPageAsync(visit, user))).RequireAuthorization();
        PostUser(group, "/two-step", TurnOnAsync);
        PostUser(group, "/two-step/off", TurnOffAsync);
        PostUser(group, "/two-step/codes", NewCodesAsync);
        PostUser(group, "/password", ChangePasswordAsync);
        group.MapPost("/sign-out", (Delegate)SignOutAsync).AllowAnonymous();
        MapLinks(group);
        MapExternal(group);
    }

    // Sign-in

    private async Task<IResult> SignInPageAsync(Visit visit, string? problem = null, string? name = null)
    {
        var done = visit.Http.Request.Query["done"].ToString() switch
        {
            "password" => "Your password is changed.",
            "account" => "Your account is ready.",
            _ => null,
        };
        var page = new PageWriter()
            .Say("h1", "Sign in").Problem(problem).Done(problem is null ? done : null)
            .Form(visit.Http, visit.Address("/sign-in"), visit.ReturnUrl)
            .Input("name", "Email or user name", "type=\"text\" autocomplete=\"username\" autocapitalize=\"none\" spellcheck=\"false\" maxlength=\"256\" dir=\"auto\"" + (name is null ? " autofocus" : ""), name)
            .Input("password", "Password", "type=\"password\" autocomplete=\"current-password\" maxlength=\"256\" dir=\"ltr\"" + (name is null ? "" : " autofocus"))
            .Raw("<label class=\"check\"><input type=\"checkbox\" name=\"stay\" value=\"1\">").Raw(PageWriter.Encode(Text.Get("Stay signed in on this device"))).Raw("</label>")
            .Submit("Sign in");
        AddLinks(await AddServicesAsync(page, visit), visit);
        return page.Page(visit.Http, options, "Sign in", problem is null ? StatusCodes.Status200OK : StatusCodes.Status400BadRequest);
    }

    private async Task<IResult> SignInAsync(Visit visit)
    {
        var (name, password, stay) = (visit.Field("name").Trim(), visit.Field("password"), visit.Field("stay") == "1");
        var user = name.Length is 0 or > 256 || password.Length is 0 or > 256 ? null : await FindAsync(visit.Users, name);
        if (user is null)
        {
            // An unknown name takes as long as a wrong password.
            visit.Users.PasswordHasher.HashPassword((TUser)RuntimeHelpers.GetUninitializedObject(typeof(TUser)), "Kalvato");
            return await SignInPageAsync(visit, Refused, name);
        }

        var result = await visit.SignIn.PasswordSignInAsync(user, password, stay, lockoutOnFailure: true);
        return result.Succeeded ? Go(visit)
            : result.RequiresTwoFactor ? Results.LocalRedirect(visit.Address("/code") + visit.Query(stay))
            : await SignInPageAsync(visit, Refused, name);
    }

    private static async Task<TUser?> FindAsync(UserManager<TUser> users, string name) =>
        await users.FindByNameAsync(name)

        // Without this rule two people can share an address, and then it says nothing about who signs in.
        ?? (users.Options.User.RequireUniqueEmail && users.SupportsUserEmail ? await users.FindByEmailAsync(name) : null);

    private async Task<IResult> SecondStepAsync(Visit visit, bool isRecovery) =>
        await visit.SignIn.GetTwoFactorAuthenticationUserAsync() is null ? Results.LocalRedirect(visit.Address("/sign-in") + visit.Query()) : CodePage(visit, isRecovery);

    private async Task<IResult> CheckSecondStepAsync(Visit visit, bool isRecovery)
    {
        if (await visit.SignIn.GetTwoFactorAuthenticationUserAsync() is null)
        {
            return await SignInPageAsync(visit, Expired);
        }

        var code = Plain(visit.Field("code"));
        var result = isRecovery
            ? await visit.SignIn.TwoFactorRecoveryCodeSignInAsync(visit.Field("code").Trim())
            : await visit.SignIn.TwoFactorAuthenticatorSignInAsync(code, visit.Field("stay") == "1", rememberClient: false);
        return result.Succeeded ? Go(visit)
            : result.IsLockedOut ? await SignInPageAsync(visit, Refused)
            : CodePage(visit, isRecovery, isRecovery ? "This recovery code is not right, or it was used before." : WrongCode);
    }

    private IResult CodePage(Visit visit, bool isRecovery, string? problem = null)
    {
        var stay = visit.Field("stay") == "1" || visit.Http.Request.Query["stay"] == "1";
        var page = new PageWriter()
            .Say("h1", isRecovery ? "Recovery code" : "Enter your code")
            .Say("p", isRecovery ? "Enter one of the codes that you kept when you set up two-step sign-in. Each code works once." : "Open the authenticator app on your phone and enter the code of this account.")
            .Problem(problem)
            .Form(visit.Http, visit.Address(isRecovery ? "/recovery" : "/code"), visit.ReturnUrl)
            .Raw(stay ? "<input type=\"hidden\" name=\"stay\" value=\"1\">" : "")
            .Input("code", isRecovery ? "Recovery code" : "Code", (isRecovery ? "type=\"text\" autocomplete=\"off\" autocapitalize=\"characters\" spellcheck=\"false\" maxlength=\"40\" dir=\"ltr\"" : CodeInput) + " autofocus")
            .Submit("Sign in");
        page.Raw($"<p style=\"margin-top:1.5rem\"><a href=\"{PageWriter.Encode(visit.Address(isRecovery ? "/code" : "/recovery") + visit.Query(stay))}\">")
            .Raw(PageWriter.Encode(Text.Get(isRecovery ? "Use a code from the app" : "Use a recovery code"))).Raw("</a></p>");
        return page.Page(visit.Http, options, isRecovery ? "Recovery code" : "Enter your code", problem is null ? StatusCodes.Status200OK : StatusCodes.Status400BadRequest);
    }

    private IResult DeniedPage(Visit visit)
    {
        var page = new PageWriter().Say("h1", "You cannot open this page").Say("p", "Your account has no access to it. Ask the person who manages the app, or sign in with another account.");
        if (visit.Http.User.Identity?.IsAuthenticated == true)
        {
            page.Form(visit.Http, visit.Address("/sign-out")).Submit("Sign out", isPlain: true);
        }

        return page.Page(visit.Http, options, "You cannot open this page", StatusCodes.Status403Forbidden);
    }

    // The account

    private async Task<IResult> AccountPageAsync(Visit visit, TUser user, string? problem = null, string? done = null)
    {
        var (http, users) = (visit.Http, visit.Users);
        var isOn = await users.GetTwoFactorEnabledAsync(user);
        var isMissing = options.RequireTwoFactor && !options.HasTwoFactor(http.User);
        var hasPassword = await users.HasPasswordAsync(user);
        var page = new PageWriter().Say("h1", isMissing ? "Two-step sign-in" : "Your account");
        page.Raw("<p><bdi>").Raw(PageWriter.Encode(await users.GetUserNameAsync(user) ?? "")).Raw("</bdi></p>").Problem(problem).Done(done);
        if (isMissing)
        {
            page.Say("p", isOn ? "This app needs the second step. Enter the code from your authenticator app to go on." : "This app needs a second step at sign-in. Set it up now to go on.");
        }

        page.Raw("<section>");
        if (!isMissing)
        {
            page.Say("h2", "Two-step sign-in");
        }

        if (!isOn)
        {
            var key = await KeyAsync(visit, user);
            var name = http.RequestServices.GetRequiredService<PanelRegistry>().Options(options.Panel).BrandName;
            var (path, size) = QrCode.Draw($"otpauth://totp/{Uri.EscapeDataString(Short(name))}:{Uri.EscapeDataString(Short(await users.GetUserNameAsync(user) ?? ""))}?secret={key}&issuer={Uri.EscapeDataString(Short(name))}&digits=6");
            page.Say("p", "After your password, the app asks for a code from your phone. Scan this picture with an authenticator app.")
                .Raw($"<svg class=\"qr\" viewBox=\"0 0 {size} {size}\" role=\"img\" aria-label=\"{PageWriter.Encode(Text.Get("QR code"))}\" shape-rendering=\"crispEdges\"><path d=\"{path}\" fill=\"#000\"/></svg>")
                .Say("p", "If you cannot scan it, type this key into the app:")
                .Raw($"<p><code dir=\"ltr\">{string.Join(' ', key.Chunk(4).Select(part => new string(part)))}</code></p>")
                .Form(http, visit.Address("/two-step"), visit.ReturnUrl).Input("code", "Code from the app", CodeInput).Submit("Turn on");
        }
        else if (isMissing)
        {
            page.Form(http, visit.Address("/two-step"), visit.ReturnUrl).Input("code", "Code from the app", CodeInput).Submit("Continue");
        }
        else
        {
            var left = await users.CountRecoveryCodesAsync(user);
            page.Say("p", "Two-step sign-in is on. You have {count} recovery codes left.", ("count", left))
                .Form(http, visit.Address("/two-step/codes"));
            Confirm(page, hasPassword, "codes").Submit("Make new recovery codes", isPlain: true)
                .Form(http, visit.Address("/two-step/off"));
            Confirm(page, hasPassword, "off").Submit(options.RequireTwoFactor ? "Use another phone" : "Turn off", isPlain: true);
        }

        page.Raw("</section>");
        if (hasPassword && !isMissing)
        {
            page.Raw("<section>").Say("h2", "Password").Form(http, visit.Address("/password"))
                .Input("password", "Current password", "type=\"password\" autocomplete=\"current-password\" maxlength=\"256\" dir=\"ltr\"")
                .Input("new", "New password", "type=\"password\" autocomplete=\"new-password\" maxlength=\"256\" dir=\"ltr\"")
                .Submit("Change password", isPlain: true).Raw("</section>");
        }

        if (!isMissing)
        {
            await AddConnectionsAsync(page, visit, user, hasPassword);
        }

        page.Raw("<section>");
        if (!isMissing)
        {
            page.Raw($"<p><a href=\"{PageWriter.Encode(visit.ReturnUrl)}\">").Raw(PageWriter.Encode(Text.Get("Back to the panel"))).Raw("</a></p>");
        }

        return page.Form(http, visit.Address("/sign-out")).Submit("Sign out", isPlain: true).Raw("</section>")
            .Page(http, options, isMissing ? "Two-step sign-in" : "Your account", problem is null ? StatusCodes.Status200OK : StatusCodes.Status400BadRequest);
    }

    private static PageWriter Confirm(PageWriter page, bool hasPassword, string place) => hasPassword
        ? page.Input("confirm", "Current password", "type=\"password\" autocomplete=\"current-password\" maxlength=\"256\" dir=\"ltr\"", id: "confirm-" + place)
        : page.Input("confirm", "Code from the app", CodeInput, id: "confirm-" + place);

    /// <summary>Turns two-step sign-in on. When it is on already, the code makes up for a second step that this sign-in left out.</summary>
    private async Task<IResult> TurnOnAsync(Visit visit, TUser user)
    {
        if (!await IsCodeRightAsync(visit.Users, user, visit.Field("code")))
        {
            return await AccountPageAsync(visit, user, WrongCode);
        }

        if (await visit.Users.GetTwoFactorEnabledAsync(user))
        {
            await RenewAsync(visit, user, "mfa");
            return Go(visit);
        }

        Check(await visit.Users.SetTwoFactorEnabledAsync(user, true));
        await RenewAsync(visit, user, "mfa");
        return await CodesPageAsync(visit, user);
    }

    private async Task<IResult> TurnOffAsync(Visit visit, TUser user)
    {
        if (!await IsConfirmedAsync(visit, user))
        {
            return await AccountPageAsync(visit, user, WrongPassword);
        }

        // The old phone must not work any more, also when two-step sign-in is turned on again.
        Check(await visit.Users.SetTwoFactorEnabledAsync(user, false));
        Check(await visit.Users.ResetAuthenticatorKeyAsync(user));
        await RenewAsync(visit, user, "pwd");
        return Results.LocalRedirect(visit.Address("/"));
    }

    private async Task<IResult> NewCodesAsync(Visit visit, TUser user) =>
        await visit.Users.GetTwoFactorEnabledAsync(user) && await IsConfirmedAsync(visit, user) ? await CodesPageAsync(visit, user) : await AccountPageAsync(visit, user, WrongPassword);

    private async Task<IResult> CodesPageAsync(Visit visit, TUser user)
    {
        var codes = await visit.Users.GenerateNewTwoFactorRecoveryCodesAsync(user, 10) ?? [];
        return new PageWriter().Say("h1", "Keep these recovery codes").Done("Two-step sign-in is on.")
            .Say("p", "If you lose your phone, each of these codes lets you sign in once. Keep them in a safe place. You will not see them again.")
            .Raw("<ul class=\"codes\" dir=\"ltr\">").Raw(string.Concat(codes.Select(code => $"<li><code>{PageWriter.Encode(code)}</code></li>"))).Raw("</ul>")
            .Raw($"<a class=\"button\" href=\"{PageWriter.Encode(visit.ReturnUrl)}\">").Raw(PageWriter.Encode(Text.Get("I have kept them"))).Raw("</a>")
            .Page(visit.Http, options, "Keep these recovery codes");
    }

    private async Task<IResult> ChangePasswordAsync(Visit visit, TUser user)
    {
        if (!(await visit.SignIn.CheckPasswordSignInAsync(user, visit.Field("password"), lockoutOnFailure: true)).Succeeded)
        {
            return await AccountPageAsync(visit, user, WrongPassword);
        }

        var result = await visit.Users.ChangePasswordAsync(user, visit.Field("password"), visit.Field("new"));
        if (!result.Succeeded)
        {
            return await AccountPageAsync(visit, user, string.Join(" ", result.Errors.Select(error => Text.Get(error.Description))));
        }

        // Every other device has to sign in again. This one stays.
        await visit.SignIn.RefreshSignInAsync(user);
        return await AccountPageAsync(visit, user, done: "Your password is changed.");
    }

    private async Task<IResult> SignOutAsync(HttpContext http)
    {
        // Another site cannot send the header of the panel, because the browser asks for permission first.
        if (!CookieSetup.IsPanelRequest(http.Request) && !await http.RequestServices.GetRequiredService<IAntiforgery>().IsRequestValidAsync(http))
        {
            return Results.LocalRedirect(http.Request.PathBase.ToUriComponent() + options.Path + "/");
        }

        await http.RequestServices.GetRequiredService<SignInManager<TUser>>().SignOutAsync();
        return CookieSetup.IsPanelRequest(http.Request) ? Results.NoContent() : Results.LocalRedirect(http.Request.PathBase.ToUriComponent() + options.Path + "/sign-in");
    }

    // Helpers

    private static async Task<string> KeyAsync(Visit visit, TUser user)
    {
        if (await visit.Users.GetAuthenticatorKeyAsync(user) is not { Length: > 0 })
        {
            // A new key makes older cookies invalid, so this one is written again.
            Check(await visit.Users.ResetAuthenticatorKeyAsync(user));
            await visit.SignIn.RefreshSignInAsync(user);
        }

        return (await visit.Users.GetAuthenticatorKeyAsync(user))!;
    }

    private static async Task<bool> IsCodeRightAsync(UserManager<TUser> users, TUser user, string code)
    {
        if (await users.IsLockedOutAsync(user))
        {
            return false;
        }

        if (await users.VerifyTwoFactorTokenAsync(user, users.Options.Tokens.AuthenticatorTokenProvider, Plain(code)))
        {
            return true;
        }

        await users.AccessFailedAsync(user);
        return false;
    }

    private static async Task<bool> IsConfirmedAsync(Visit visit, TUser user) => await visit.Users.HasPasswordAsync(user)
        ? (await visit.SignIn.CheckPasswordSignInAsync(user, visit.Field("confirm"), lockoutOnFailure: true)).Succeeded
        : await IsCodeRightAsync(visit.Users, user, visit.Field("confirm"));

    /// <summary>Writes the cookie again and notes in it how the user signed in.</summary>
    private static async Task RenewAsync(Visit visit, TUser user, string method)
    {
        var now = await visit.Http.AuthenticateAsync(IdentityConstants.ApplicationScheme);
        await visit.SignIn.SignInWithClaimsAsync(user, new AuthenticationProperties { IsPersistent = now.Properties?.IsPersistent ?? false }, [new Claim("amr", method)]);

        // The page that follows in this request shows the new state.
        visit.Http.User = await visit.SignIn.CreateUserPrincipalAsync(user);
        ((ClaimsIdentity)visit.Http.User.Identity!).AddClaim(new Claim("amr", method));
    }

    private static void Check(IdentityResult result)
    {
        if (!result.Succeeded)
        {
            throw new InvalidOperationException("ASP.NET Core Identity could not store the change: " + string.Join(" ", result.Errors.Select(error => error.Description)));
        }
    }

    /// <summary>Reads a code with spaces, dashes, or the digits of another script.</summary>
    private static string Plain(string code) => string.Concat(code.Where(char.IsDigit).Select(digit => CharUnicodeInfo.GetDecimalDigitValue(digit).ToString(CultureInfo.InvariantCulture)));

    private static string Short(string name) => name.Length > 60 ? name[..60] : name;

    private static IResult Go(Visit visit) => Results.LocalRedirect(visit.ReturnUrl);

    private RouteHandlerBuilder Get(RouteGroupBuilder group, string path, Handler handler) => group.MapGet(path, (Delegate)(async (HttpContext http) => await handler(Open(http, null))));

    private RouteHandlerBuilder Post(RouteGroupBuilder group, string path, Handler handler, Handler expired) => group.MapPost(path, (Delegate)(async (HttpContext http) =>
    {
        var visit = Open(http, http.Request.HasFormContentType ? await http.Request.ReadFormAsync(http.RequestAborted) : FormCollection.Empty);
        return await http.RequestServices.GetRequiredService<IAntiforgery>().IsRequestValidAsync(http) ? await handler(visit) : await expired(visit);
    }));

    private void PostUser(RouteGroupBuilder group, string path, Func<Visit, TUser, Task<IResult>> handler) =>
        Post(group, path, visit => WithUserAsync(visit, user => handler(visit, user)), visit => Task.FromResult(Results.LocalRedirect(visit.Address("/")))).RequireAuthorization();

    private async Task<IResult> WithUserAsync(Visit visit, Func<TUser, Task<IResult>> handler)
    {
        // Whoever acts as somebody else must not get a lasting way into that account.
        if (Actor.Of(visit.Http.User) is not null)
        {
            return ActingPage(visit);
        }

        if (await visit.Users.GetUserAsync(visit.Http.User) is { } user)
        {
            return await handler(user);
        }

        // The account was removed while its cookie was still valid.
        await visit.SignIn.SignOutAsync();
        return Results.LocalRedirect(visit.Address("/sign-in"));
    }

    private Visit Open(HttpContext http, IFormCollection? form)
    {
        Text.Language = PanelMetadata.Language(http, http.RequestServices.GetRequiredService<PanelRegistry>().Options(options.Panel));
        var wanted = form?["returnUrl"].ToString() is { Length: > 0 } sent ? sent : http.Request.Query["returnUrl"].ToString();
        return new Visit(http, form, http.Request.PathBase.ToUriComponent() + options.Path, IsLocal(wanted) ? wanted : Home(http));
    }

    private string Home(HttpContext http) => http.Request.PathBase.ToUriComponent() + (options.Home
        ?? http.RequestServices.GetRequiredService<EndpointDataSource>().Endpoints.Select(endpoint => endpoint.Metadata.GetMetadata<PanelMetadata>()?.Path).FirstOrDefault(path => path is not null)
        ?? "/");

    /// <summary>An address of another site must not get into the page after sign-in.</summary>
    internal static bool IsLocal(string address) => address.Length > 0 && address[0] == '/' && (address.Length == 1 || address[1] is not ('/' or '\\')) && !address.Any(char.IsControl);

    private sealed record Visit(HttpContext Http, IFormCollection? Form, string Root, string ReturnUrl)
    {
        public UserManager<TUser> Users { get; } = Http.RequestServices.GetRequiredService<UserManager<TUser>>();

        public SignInManager<TUser> SignIn { get; } = Http.RequestServices.GetRequiredService<SignInManager<TUser>>();

        public string Field(string name) => Form?[name].ToString() ?? "";

        /// <summary>A value of the form, or of the address when the page is opened.</summary>
        public string Value(string name) => Form is null ? Http.Request.Query[name].ToString() : Field(name);

        public string Address(string page) => Root + page;

        public string Query(bool stay = false) => $"?returnUrl={Uri.EscapeDataString(ReturnUrl)}{(stay ? "&stay=1" : "")}";
    }
}
