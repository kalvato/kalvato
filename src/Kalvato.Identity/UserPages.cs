using System.ComponentModel.DataAnnotations;
using System.Text;
using System.Text.Json;
using Kalvato.Actions;
using Kalvato.Data;
using Kalvato.Languages;
using Kalvato.Resources;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Kalvato.Identity;

/// <summary>Settings of the pages for users and roles.</summary>
/// <typeparam name="TUser">Your user class.</typeparam>
public sealed class UserPagesOptions<TUser> where TUser : class
{
    /// <summary>The group in the menu.</summary>
    public string? Group { get; set; }

    /// <summary>Adds to the page of users, for example columns for your own properties.</summary>
    public Action<ResourceBuilder<TUser>>? More { get; set; }
}

/// <summary>What the invitation asks for.</summary>
internal sealed class Invitation
{
    [Required, EmailAddress, MaxLength(256)]
    public string Email { get; set; } = "";

    public string? Role { get; set; }
}

/// <summary>One role to pick.</summary>
internal sealed class RoleChoice
{
    [Required]
    public string Role { get; set; } = "";
}

/// <summary>The people who can sign in. Every change goes through ASP.NET Core Identity, so its own checks run and open sessions end.</summary>
internal sealed class UserPages<TUser, TRole, TKey>(string policy, UserPagesOptions<TUser> pages) : Resource<TUser>
    where TUser : IdentityUser<TKey>, new() where TRole : IdentityRole<TKey> where TKey : IEquatable<TKey>
{
    public override string Name => "users";

    public override void Configure(ResourceBuilder<TUser> r)
    {
        r.Label("User", "Users").Icon("users").Menu(pages.Group).Title(user => user.UserName);
        r.Policy(policy);
        r.ReadOnly().HideFromQuestions().HideFromAgents();
        r.Restrict(user => user.PasswordHash, _ => false).Restrict(user => user.SecurityStamp, _ => false).Restrict(user => user.ConcurrencyStamp, _ => false);

        r.Table(t => t
            .Column(user => user.UserName).Label("Name").Searchable().Sortable().Strong()
            .Column(user => user.Email).Searchable().Sortable().Copyable()
            .Loaded("Roles", RolesAsync, user => user.Id).Tags()
            .Column(user => user.TwoFactorEnabled).Label("Two-step sign-in")
            .Column(user => user.LockoutEnd).Label("Locked until")
            .Tab("All")
            .Tab("Locked", _ => user => user.LockoutEnd > DateTimeOffset.UtcNow, tone: Tone.Danger)
            .Filter(user => user.TwoFactorEnabled, "Two-step sign-in")
            .DefaultSort(user => user.UserName));

        r.View(v => v.Section("Account", s => s
                .Entry(user => user.UserName, c => c.Label("Name")).Entry(user => user.Email).Entry(user => user.EmailConfirmed, c => c.Label("Email confirmed")).Entry("Roles"))
            .Section("Sign-in", s => s
                .Entry(user => user.TwoFactorEnabled, c => c.Label("Two-step sign-in")).Entry(user => user.LockoutEnd, c => c.Label("Locked until")).Entry(user => user.AccessFailedCount, c => c.Label("Wrong passwords"))));

        r.Action<Invitation>("Invite", a => a.Icon("mail-plus").On(ActionPlace.List).Policy(policy).Allow(CanSend)
            .Form(f => f.Field(i => i.Email).Email().Focus().Field(i => i.Role).Select(state => Roles(state.Context)))
            .Run(InviteAsync));
        r.Action<RoleChoice>("Add a role", a => a.Icon("shield-plus").Policy(policy)
            .Form(f => f.Field(i => i.Role).Select(state => Roles(state.Context)))
            .Run((run, input) => EachAsync(run, async (users, user) => await users.IsInRoleAsync(user, input.Role) ? IdentityResult.Success : await users.AddToRoleAsync(user, input.Role), "The role is added.", endsSessions: false)));
        r.Action<RoleChoice>("Remove a role", a => a.Icon("shield-minus").Policy(policy)
            .Form(f => f.Field(i => i.Role).Select(state => Roles(state.Context)))
            .Run((run, input) => EachAsync(run, async (users, user) => await users.IsInRoleAsync(user, input.Role) ? await users.RemoveFromRoleAsync(user, input.Role) : IdentityResult.Success, "The role is removed.", endsSessions: true, notSelf: true)));
        r.Action("Send a link for a new password", a => a.Icon("key-round").On(ActionPlace.Row | ActionPlace.Page).Policy(policy).Allow(CanSend)
            .Confirm("The user gets a message with a link to choose a new password.").Run(SendLinkAsync));
        r.Action("Turn off two-step sign-in", a => a.Icon("smartphone").On(ActionPlace.Row | ActionPlace.Page).Policy(policy).When(_ => user => user.TwoFactorEnabled)
            .Confirm("Do this only when the user has lost the phone. After the next sign-in, the user can set it up again.")
            .Run(run => EachAsync(run, TurnOffAsync, "Two-step sign-in is off.", endsSessions: true, notSelf: true)));
        r.Action("Lock", a => a.Icon("lock").Tone(Tone.Danger).Policy(policy).When(_ => user => user.LockoutEnd == null || user.LockoutEnd <= DateTimeOffset.UtcNow)
            .Confirm("A locked user cannot sign in, and is signed out within minutes.")
            .Run(run => EachAsync(run, LockAsync, "The account is locked.", endsSessions: true, notSelf: true)));
        r.Action("Unlock", a => a.Icon("lock-open").Policy(policy).When(_ => user => user.LockoutEnd > DateTimeOffset.UtcNow)
            .Run(run => EachAsync(run, UnlockAsync, "The account is open again.", endsSessions: false)));
        r.Action("Act as this user", a => a.Icon("venetian-mask").On(ActionPlace.Row | ActionPlace.Page).Policy(policy)
            .Allow(context => context.Get<KalvatoIdentityOptions>().AllowActingAs && context.Actor is null).Run(ActAsync));
        pages.More?.Invoke(r);
    }

    // The links of these messages open the page for a new password.
    private static bool CanSend(KalvatoContext context) => context.Get<KalvatoIdentityOptions>().AllowPasswordReset;

    private static IReadOnlyList<Choice> Roles(KalvatoContext context) =>
        [.. context.Get<RoleManager<TRole>>().Roles.Select(role => role.Name).ToList().OfType<string>().Order(StringComparer.CurrentCultureIgnoreCase).Select(name => new Choice(name, name))];

    private static async Task<IReadOnlyList<object?>> RolesAsync(KalvatoContext context, IReadOnlyList<RecordData> rows)
    {
        var users = context.Get<UserManager<TUser>>();
        var found = new List<object?>();
        foreach (var row in rows)
        {
            var user = users.SupportsUserRole ? await users.FindByIdAsync(row.Get<TKey>(nameof(IdentityUser<TKey>.Id))!.ToString()!) : null;
            found.Add(user is null ? null : JsonSerializer.Serialize((await users.GetRolesAsync(user)).Order(StringComparer.CurrentCultureIgnoreCase)));
        }

        return found;
    }

    private static string IdOf(ActionRecord<TUser> record) => record.Get(user => user.Id)!.ToString()!;

    private static async Task<TUser> FindAsync(UserManager<TUser> users, ActionRecord<TUser> record) => await users.FindByIdAsync(IdOf(record)) ?? throw KalvatoException.NotFound();

    /// <summary>Changes every picked user. What Identity refuses is told to the person who asked.</summary>
    private static async Task<ActionResult?> EachAsync(
        ActionRun<TUser> run, Func<UserManager<TUser>, TUser, Task<IdentityResult>> change, string done, bool endsSessions, bool notSelf = false)
    {
        var users = run.Get<UserManager<TUser>>();
        foreach (var record in run.Records)
        {
            // Nobody should shut the last door behind themselves by accident.
            if (notSelf && IdOf(record) == run.Context.UserId)
            {
                throw KalvatoException.Invalid("You cannot do this to your own account.");
            }

            var user = await FindAsync(users, record);
            Check(await change(users, user));
            if (endsSessions)
            {
                // Open sessions of this user end at the next check of their cookie.
                Check(await users.UpdateSecurityStampAsync(user));
            }

            Log(run.Context, done, IdOf(record));
        }

        return ActionResult.Success(Text.Get(done));
    }

    private static async Task<IdentityResult> LockAsync(UserManager<TUser> users, TUser user)
    {
        var result = await users.SetLockoutEnabledAsync(user, true);
        return result.Succeeded ? await users.SetLockoutEndDateAsync(user, DateTimeOffset.UtcNow.AddYears(100)) : result;
    }

    private static async Task<IdentityResult> UnlockAsync(UserManager<TUser> users, TUser user)
    {
        var result = await users.SetLockoutEndDateAsync(user, null);
        return result.Succeeded ? await users.ResetAccessFailedCountAsync(user) : result;
    }

    private static async Task<IdentityResult> TurnOffAsync(UserManager<TUser> users, TUser user)
    {
        var result = await users.SetTwoFactorEnabledAsync(user, false);
        return result.Succeeded ? await users.ResetAuthenticatorKeyAsync(user) : result;
    }

    /// <summary>Makes an account without a password. The person chooses one with the link, which also proves the address.</summary>
    private static async Task<ActionResult?> InviteAsync(ActionRun<TUser> run, Invitation input)
    {
        var users = run.Get<UserManager<TUser>>();
        var user = new TUser { UserName = input.Email.Trim(), Email = input.Email.Trim() };
        Check(await users.CreateAsync(user));
        if (input.Role is { Length: > 0 } role)
        {
            Check(await users.AddToRoleAsync(user, role));
        }

        await LinkAsync(run.Context, users, user);
        Log(run.Context, "An account is made for an invitation.", (await users.GetUserIdAsync(user))!);
        return ActionResult.Success(Text.Get("The invitation is on its way."));
    }

    private static async Task<ActionResult?> SendLinkAsync(ActionRun<TUser> run)
    {
        var users = run.Get<UserManager<TUser>>();
        foreach (var record in run.Records)
        {
            await LinkAsync(run.Context, users, await FindAsync(users, record));
            Log(run.Context, "A link for a new password was sent.", IdOf(record));
        }

        return ActionResult.Success(Text.Get("The message is on its way."));
    }

    private static async Task LinkAsync(KalvatoContext context, UserManager<TUser> users, TUser user)
    {
        var options = context.Get<KalvatoIdentityOptions>();
        if (user.Email is not { Length: > 0 } email)
        {
            throw KalvatoException.Invalid("This user has no email address.");
        }

        var token = WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(await users.GeneratePasswordResetTokenAsync(user)));
        var http = context.Get<IHttpContextAccessor>().HttpContext!;
        await context.Get<IEmailSender<TUser>>().SendPasswordResetLinkAsync(
            user, email, $"{options.Root(http)}/reset-password?user={Uri.EscapeDataString(await users.GetUserIdAsync(user))}&token={token}");
    }

    private async Task<ActionResult?> ActAsync(ActionRun<TUser> run)
    {
        var (context, users) = (run.Context, run.Get<UserManager<TUser>>());
        var options = context.Get<KalvatoIdentityOptions>();
        var user = await FindAsync(users, run.Records[0]);
        var id = IdOf(run.Records[0]);
        if (context.UserId is not { } actor || id == actor || context.Actor is not null)
        {
            throw KalvatoException.Invalid("You cannot do this to your own account.");
        }

        if (await context.Get<IPolicyEvaluator>().IsAllowedAsync(await context.Get<IUserClaimsPrincipalFactory<TUser>>().CreateAsync(user), policy))
        {
            throw KalvatoException.Invalid("This person manages users too. Nobody can act as them.");
        }

        Log(context, "Somebody acts as this user.", id);
        var http = context.Get<IHttpContextAccessor>().HttpContext!;
        return ActionResult.OpenPage($"{http.Request.PathBase.ToUriComponent()}{options.Path}/act-as?link={Uri.EscapeDataString(ActingLink.Create(context.Services, actor, id))}");
    }

    private static void Check(IdentityResult result)
    {
        if (!result.Succeeded)
        {
            throw KalvatoException.Invalid(string.Join(" ", result.Errors.Select(error => Text.Get(error.Description))));
        }
    }

    private static void Log(KalvatoContext context, string what, string user) =>
        UserLog.Changed(context.Get<ILoggerFactory>().CreateLogger("Kalvato.Identity"), what, user, context.UserId);
}

internal static partial class UserLog
{
    [LoggerMessage(Level = LogLevel.Information, Message = "{What} User {User}, by {Actor}.")]
    public static partial void Changed(ILogger logger, string what, string user, string? actor);
}

/// <summary>The roles of the app.</summary>
internal sealed class RolePages<TUser, TRole, TKey>(string policy, string? group) : Resource<TRole>
    where TUser : IdentityUser<TKey> where TRole : IdentityRole<TKey>, new() where TKey : IEquatable<TKey>
{
    public override string Name => "roles";

    public override void Configure(ResourceBuilder<TRole> r)
    {
        r.Label("Role", "Roles").Icon("shield").Menu(group, order: 1).Title(role => role.Name);
        r.Policy(policy);
        r.ReadOnly().HideFromQuestions().HideFromAgents();
        r.Restrict(role => role.ConcurrencyStamp, _ => false);
        r.Table(t => t
            .Column(role => role.Name).Searchable().Sortable().Strong()
            .DefaultSort(role => role.Name));
        r.Action<NewRole>("New role", a => a.Icon("plus").On(ActionPlace.List).Policy(policy).Run(async (run, input) =>
        {
            Check(await run.Get<RoleManager<TRole>>().CreateAsync(new TRole { Name = input.Name.Trim() }));
            return ActionResult.Success(Text.Get("The role is added."));
        }));
        r.Action("Delete role", a => a.Icon("trash-2").Tone(Tone.Danger).On(ActionPlace.Row | ActionPlace.Page).Policy(policy)
            .Confirm("Only a role without people can be deleted.").Run(async run =>
            {
                var roles = run.Get<RoleManager<TRole>>();
                var role = await roles.FindByIdAsync(run.Records[0].Get(role => role.Id)!.ToString()!) ?? throw KalvatoException.NotFound();
                if ((await run.Get<UserManager<TUser>>().GetUsersInRoleAsync(role.Name!)).Count > 0)
                {
                    throw KalvatoException.Invalid("People still have this role. Remove it from them first.");
                }

                Check(await roles.DeleteAsync(role));
                return ActionResult.Success(Text.Get("The role is deleted."));
            }));
    }

    private static void Check(IdentityResult result)
    {
        if (!result.Succeeded)
        {
            throw KalvatoException.Invalid(string.Join(" ", result.Errors.Select(error => Text.Get(error.Description))));
        }
    }
}

/// <summary>The name of a new role.</summary>
internal sealed class NewRole
{
    [Required, MaxLength(256)]
    public string Name { get; set; } = "";
}
