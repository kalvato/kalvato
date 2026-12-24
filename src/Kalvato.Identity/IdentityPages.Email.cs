using System.Collections.Concurrent;
using System.ComponentModel.DataAnnotations;
using System.Security.Cryptography;
using System.Text;
using Kalvato.Languages;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Kalvato.Identity;

/// <summary>The pages that send a link by email: a forgotten password, and a new account.</summary>
internal sealed partial class IdentityPages<TUser>
{
    private const string EmailInput = "type=\"email\" autocomplete=\"email\" autocapitalize=\"none\" spellcheck=\"false\" maxlength=\"256\" dir=\"ltr\" autofocus";
    private const string NewPasswordInput = "type=\"password\" autocomplete=\"new-password\" maxlength=\"256\" dir=\"ltr\"";
    private const string DeadLink = "This link does not work any more. Ask for a new one.";
    private const string NoEmail = "Enter a valid email address.";
    private const int MostWaiting = 1000;

    private static readonly TimeSpan Pause = TimeSpan.FromMinutes(2);

    // When the last message went out, so that nobody can fill the inbox of somebody else.
    private readonly ConcurrentDictionary<string, DateTimeOffset> _resets = new();
    private readonly ConcurrentDictionary<string, DateTimeOffset> _signUps = new();

    private void MapLinks(RouteGroupBuilder group)
    {
        if (options.AllowPasswordReset)
        {
            Get(group, "/forgot-password", visit => Task.FromResult(ForgotPage(visit))).AllowAnonymous();
            Post(group, "/forgot-password", visit => Task.FromResult(Forgot(visit)), visit => ForgotPage(visit, Expired)).AllowAnonymous();
            Get(group, "/reset-password", ResetPageAsync).AllowAnonymous();
            Post(group, "/reset-password", ResetAsync, visit => ForgotPage(visit, Expired)).AllowAnonymous();
        }

        if (options.AllowSignUp)
        {
            Get(group, "/sign-up", visit => Task.FromResult(visit.Http.User.Identity?.IsAuthenticated == true ? Go(visit) : SignUpPage(visit))).AllowAnonymous();
            Post(group, "/sign-up", visit => Task.FromResult(SignUp(visit)), visit => SignUpPage(visit, Expired)).AllowAnonymous();
            Get(group, "/new-account", NewAccountPageAsync).AllowAnonymous();
            Post(group, "/new-account", CreateAccountAsync, visit => SignUpPage(visit, Expired)).AllowAnonymous();
        }
    }

    /// <summary>Links below the sign-in form.</summary>
    private void AddLinks(PageWriter page, Visit visit)
    {
        if (options.AllowPasswordReset)
        {
            Link(page.Raw("<p style=\"margin-top:1.5rem\">"), visit.Address("/forgot-password"), "Forgot your password?").Raw("</p>");
        }

        if (options.AllowSignUp)
        {
            Link(page.Raw("<p style=\"margin-top:1rem\">"), visit.Address("/sign-up"), "Create an account").Raw("</p>");
        }
    }

    private static PageWriter Link(PageWriter page, string address, string text) =>
        page.Raw($"<a href=\"{PageWriter.Encode(address)}\">").Raw(PageWriter.Encode(Text.Get(text))).Raw("</a>");

    // A forgotten password

    private IResult ForgotPage(Visit visit, string? problem = null) =>
        EmailPage(visit, "/forgot-password", "Forgot your password?", "Enter the email address of your account. We send you a link to choose a new password.", problem);

    private IResult Forgot(Visit visit)
    {
        var email = visit.Field("email").Trim();
        if (!IsEmail(email))
        {
            return ForgotPage(visit, NoEmail);
        }

        var root = SiteRoot(visit.Http);
        InBackground(visit.Http, async (services, users, sender) =>
        {
            if (await users.FindByEmailAsync(email) is not { } user || await users.GetEmailAsync(user) is not { Length: > 0 } address

                // Someone who signs in through another service must not get a second way in.
                || (!await users.HasPasswordAsync(user) && users.SupportsUserLogin && (await users.GetLoginsAsync(user)).Count > 0))
            {
                return;
            }

            var id = await users.GetUserIdAsync(user);
            if (MayGo(_resets, id))
            {
                var token = WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(await users.GeneratePasswordResetTokenAsync(user)));

                // The address of the account, not the one that was typed.
                await sender.SendPasswordResetLinkAsync(user, address, $"{root}/reset-password?user={Uri.EscapeDataString(id)}&token={token}");
            }
        });
        return SentPage(visit, "If this address belongs to an account, a message with a link is on its way. It can take some minutes. Look in the spam folder too.");
    }

    private async Task<IResult> ResetPageAsync(Visit visit) => await FindResetAsync(visit) is null ? ForgotPage(visit, DeadLink) : ResetForm(visit);

    private IResult ResetForm(Visit visit, string? problem = null) => PasswordPage(visit, "/reset-password", "Choose a new password", problem, "user", "token");

    private async Task<IResult> ResetAsync(Visit visit)
    {
        if (await FindResetAsync(visit) is not { } found)
        {
            return ForgotPage(visit, DeadLink);
        }

        // This also signs out every device, and the link stops working.
        var result = await visit.Users.ResetPasswordAsync(found.User, found.Token, visit.Field("new"));
        if (!result.Succeeded)
        {
            return ResetForm(visit, Problems(result));
        }

        // Whoever has the link can read the messages of this address.
        if (!await visit.Users.IsEmailConfirmedAsync(found.User))
        {
            Check(await visit.Users.ConfirmEmailAsync(found.User, await visit.Users.GenerateEmailConfirmationTokenAsync(found.User)));
        }

        await visit.SignIn.SignOutAsync();
        return Results.LocalRedirect(visit.Address("/sign-in?done=password"));
    }

    private static async Task<(TUser User, string Token)?> FindResetAsync(Visit visit)
    {
        var (id, users) = (visit.Value("user"), visit.Users);
        return id.Length is > 0 and <= 256 && Decode(visit.Value("token")) is { } token && await users.FindByIdAsync(id) is { } user
            && await users.VerifyUserTokenAsync(user, users.Options.Tokens.PasswordResetTokenProvider, UserManager<TUser>.ResetPasswordTokenPurpose, token)
            ? (user, token) : null;
    }

    private static string? Decode(string token)
    {
        try
        {
            return token.Length is 0 or > 4096 ? null : Encoding.UTF8.GetString(WebEncoders.Base64UrlDecode(token));
        }
        catch (FormatException)
        {
            return null;
        }
    }

    // A new account

    private IResult SignUpPage(Visit visit, string? problem = null) =>
        EmailPage(visit, "/sign-up", "Create an account", "Enter your email address. We send you a link to choose a password.", problem);

    /// <summary>The account is made when the person opens the link. Until then nothing is stored, and nobody can prepare an account for the address of somebody else.</summary>
    private IResult SignUp(Visit visit)
    {
        var email = visit.Field("email").Trim();
        if (!IsEmail(email))
        {
            return SignUpPage(visit, NoEmail);
        }

        var root = SiteRoot(visit.Http);
        InBackground(visit.Http, async (services, users, sender) =>
        {
            if (await FindAsync(users, email) is null && MayGo(_signUps, users.NormalizeEmail(email)!))
            {
                var token = SignUpProtector(services).Protect(email, TimeSpan.FromDays(1));
                await sender.SendConfirmationLinkAsync(await NewUserAsync(services, email), email, $"{root}/new-account?token={Uri.EscapeDataString(token)}");
            }
        });
        return SentPage(visit, "If this address has no account yet, a message with a link is on its way. It can take some minutes. Look in the spam folder too.");
    }

    private async Task<IResult> NewAccountPageAsync(Visit visit) => await FindSignUpAsync(visit) is null ? SignUpPage(visit, DeadLink) : NewAccountForm(visit);

    private IResult NewAccountForm(Visit visit, string? problem = null) => PasswordPage(visit, "/new-account", "Choose a password", problem, "token");

    private async Task<IResult> CreateAccountAsync(Visit visit)
    {
        if (await FindSignUpAsync(visit) is not { } email)
        {
            return SignUpPage(visit, DeadLink);
        }

        var result = await visit.Users.CreateAsync(await NewUserAsync(visit.Http.RequestServices, email), visit.Field("new"));
        return result.Succeeded ? Results.LocalRedirect(visit.Address("/sign-in?done=account")) : NewAccountForm(visit, Problems(result));
    }

    /// <summary>Returns the address of a link that still works. A link works until its account exists.</summary>
    private static async Task<string?> FindSignUpAsync(Visit visit)
    {
        try
        {
            var email = SignUpProtector(visit.Http.RequestServices).Unprotect(visit.Value("token"));
            return await FindAsync(visit.Users, email) is null ? email : null;
        }
        catch (CryptographicException)
        {
            return null;
        }
    }

    private static ITimeLimitedDataProtector SignUpProtector(IServiceProvider services) =>
        services.GetRequiredService<IDataProtectionProvider>().CreateProtector("Kalvato.Identity.SignUp").ToTimeLimitedDataProtector();

    private static async Task<TUser> NewUserAsync(IServiceProvider services, string email)
    {
        var user = Activator.CreateInstance<TUser>();
        var store = (IUserEmailStore<TUser>)services.GetRequiredService<IUserStore<TUser>>();
        await store.SetUserNameAsync(user, email, CancellationToken.None);
        await store.SetEmailAsync(user, email, CancellationToken.None);
        await store.SetEmailConfirmedAsync(user, true, CancellationToken.None);
        return user;
    }

    // Shared

    private IResult EmailPage(Visit visit, string path, string title, string text, string? problem)
    {
        var page = new PageWriter().Say("h1", title).Say("p", text).Problem(problem)
            .Form(visit.Http, visit.Address(path)).Input("email", "Email", EmailInput, visit.Field("email")).Submit("Send the link");
        return BackToSignIn(page, visit).Page(visit.Http, options, title, problem is null ? StatusCodes.Status200OK : StatusCodes.Status400BadRequest);
    }

    private IResult PasswordPage(Visit visit, string path, string title, string? problem, params string[] keep)
    {
        var page = new PageWriter().Say("h1", title).Problem(problem).Form(visit.Http, visit.Address(path));
        foreach (var name in keep)
        {
            page.Raw($"<input type=\"hidden\" name=\"{name}\" value=\"{PageWriter.Encode(visit.Value(name))}\">");
        }

        return page.Input("new", "New password", NewPasswordInput + " autofocus").Submit("Save")
            .Page(visit.Http, options, title, problem is null ? StatusCodes.Status200OK : StatusCodes.Status400BadRequest);
    }

    private IResult SentPage(Visit visit, string text) =>
        BackToSignIn(new PageWriter().Say("h1", "Check your email").Say("p role=\"status\"", text), visit).Page(visit.Http, options, "Check your email");

    private static PageWriter BackToSignIn(PageWriter page, Visit visit) =>
        Link(page.Raw("<p style=\"margin-top:1.5rem\">"), visit.Address("/sign-in"), "Back to sign-in").Raw("</p>");

    private static bool IsEmail(string email) => email.Length is > 0 and <= 256 && !email.Any(char.IsControl) && new EmailAddressAttribute().IsValid(email);

    private static string Problems(IdentityResult result) => string.Join(" ", result.Errors.Select(error => Text.Get(error.Description)));

    /// <summary>A visitor can write any host name into a request, so links in messages take theirs from the settings.</summary>
    private string SiteRoot(HttpContext http) =>
        (options.SiteUrl?.TrimEnd('/') ?? $"{http.Request.Scheme}://{http.Request.Host.ToUriComponent()}{http.Request.PathBase.ToUriComponent()}") + options.Path;

    private static bool MayGo(ConcurrentDictionary<string, DateTimeOffset> sent, string key)
    {
        var now = DateTimeOffset.UtcNow;
        if (sent.Count >= MostWaiting)
        {
            foreach (var old in sent.Where(item => now - item.Value > Pause).ToList())
            {
                sent.TryRemove(old);
            }
        }

        return sent.Count < MostWaiting && (sent.TryGetValue(key, out var last) ? now - last > Pause && sent.TryUpdate(key, now, last) : sent.TryAdd(key, now));
    }

    /// <summary>The answer does not wait for the search and the message. Otherwise its time would tell who has an account.</summary>
    private static void InBackground(HttpContext http, Func<IServiceProvider, UserManager<TUser>, IEmailSender<TUser>, Task> work)
    {
        var scopes = http.RequestServices.GetRequiredService<IServiceScopeFactory>();
        var logger = http.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("Kalvato.Identity");
        _ = Task.Run(async () =>
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await work(scope.ServiceProvider, scope.ServiceProvider.GetRequiredService<UserManager<TUser>>(), scope.ServiceProvider.GetRequiredService<IEmailSender<TUser>>());
            }
#pragma warning disable CA1031 // Nobody waits for this task, so every failure ends in the log.
            catch (Exception error)
#pragma warning restore CA1031
            {
                EmailFailed(logger, error);
            }
        });
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "A message with a link could not be sent.")]
    private static partial void EmailFailed(ILogger logger, Exception error);
}
