using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Kalvato.Languages;

namespace Kalvato.Engine;

/// <summary>A personal token without its secret.</summary>
/// <param name="Id">The identifier.</param>
/// <param name="Name">What the user called it.</param>
/// <param name="Hint">The last characters of the secret.</param>
/// <param name="CanWrite">False when the token only reads.</param>
/// <param name="CreatedAt">When it was made.</param>
/// <param name="ExpiresAt">When it stops working.</param>
/// <param name="UsedAt">When it was last used, to the minute.</param>
public sealed record TokenResult(Guid Id, string Name, string Hint, bool CanWrite, DateTime CreatedAt, DateTime ExpiresAt, DateTime? UsedAt);

/// <summary>A new personal token.</summary>
/// <param name="Name">What to call it.</param>
/// <param name="Days">How long it works.</param>
/// <param name="CanWrite">True when it may also change data.</param>
public sealed record TokenRequest(string? Name, int Days, bool CanWrite);

/// <summary>A token that was just made. The secret cannot be shown again.</summary>
public sealed record NewToken(TokenResult Token, string Secret);

/// <summary>One thing that an agent did.</summary>
public sealed record AgentCall(
    string Id, string Tool, string? Resource, [property: Translated] string? ResourceLabel, string? Key, string? Details, string State, string? Message, string? User, string? Token, DateTime CreatedAt);

/// <summary>What agents did, newest first.</summary>
/// <param name="Calls">The calls.</param>
/// <param name="Next">Pass this to get older calls. Null at the end.</param>
/// <param name="IsEverybody">True when the list holds the agents of all users.</param>
public sealed record AgentCallList(IReadOnlyList<AgentCall> Calls, string? Next, bool IsEverybody);

/// <summary>The owner and the limits of a token that is in use.</summary>
internal sealed record UsedToken(string UserId, string Name, bool CanWrite);

public sealed partial class PanelEngine
{
    /// <summary>The start of every secret, so that people and secret scanners recognize one.</summary>
    internal const string TokenPrefix = "kvt_";

    private const int MostTokens = 50;
    private const int CallsOnPage = 30;

    /// <summary>Returns the personal tokens of the user for this panel and tenant.</summary>
    public async Task<IReadOnlyList<TokenResult>> TokensAsync(KalvatoContext context)
    {
        RequirePerson(context);
        return await Store.RunAsync(context.Services, false, session => session.ListAsync(
            "select * from kalvato.token where user_id = @p0 and panel = @p1 and coalesce(tenant, '') = @p2 order by created_at desc",
            row => new TokenResult((Guid)row["id"]!, row.Text("name"), row.Text("hint"), (bool)row["can_write"]!, row.Time("created_at")!.Value, row.Time("expires_at")!.Value, row.Time("used_at")),
            context.UserId, Panel.Name, context.TenantKey ?? ""), context.CancellationToken);
    }

    /// <summary>Makes a personal token. Only a hash is kept, so this is the one time that the secret can be read.</summary>
    public async Task<NewToken> CreateTokenAsync(KalvatoContext context, TokenRequest request)
    {
        RequirePerson(context);
        ArgumentNullException.ThrowIfNull(request);
        var name = request.Name?.Trim() ?? "";
        var longest = (int)Panel.Options.Storage.MaxTokenLifetime.TotalDays;
        var errors = new Dictionary<string, string[]>();
        if (name.Length is 0 or > 100)
        {
            errors["name"] = [Text.Get("Enter a name of at most 100 characters.")];
        }

        if (request.Days < 1 || request.Days > longest)
        {
            errors["days"] = [Text.Get("Choose between 1 and {count} days.", ("count", longest))];
        }

        if (errors.Count > 0)
        {
            throw new KalvatoException(FailureReason.Invalid, "Check the marked fields.", errors);
        }

        var secret = TokenPrefix + Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
        var now = UtcNow(context.Services);
        var token = new TokenResult(Guid.NewGuid(), name, secret[^4..], request.CanWrite, now, now.AddDays(request.Days), null);
        await Store.RunAsync(context.Services, true, async session =>
        {
            var count = Convert.ToInt32(await session.ScalarAsync("select count(*) from kalvato.token where user_id = @p0 and panel = @p1", context.UserId, Panel.Name), CultureInfo.InvariantCulture);
            if (count >= MostTokens)
            {
                throw KalvatoException.Invalid("You have too many tokens. Remove one first.");
            }

            return await session.ExecuteAsync(
                "insert into kalvato.token (id, panel, tenant, user_id, name, hash, hint, can_write, created_at, expires_at) values (@p0, @p1, @p2, @p3, @p4, @p5, @p6, @p7, @p8, @p9)",
                token.Id, Panel.Name, context.TenantKey, context.UserId, name, Hash(secret), token.Hint, token.CanWrite, now, token.ExpiresAt);
        }, context.CancellationToken);
        return new NewToken(token, secret);
    }

    /// <summary>Removes a personal token of the user. It stops working at once.</summary>
    public async Task RemoveTokenAsync(KalvatoContext context, Guid id)
    {
        RequirePerson(context);
        if (await Store.RunAsync(context.Services, false, session => session.ExecuteAsync(
            "delete from kalvato.token where id = @p0 and user_id = @p1 and panel = @p2", id, context.UserId, Panel.Name), context.CancellationToken) == 0)
        {
            throw KalvatoException.NotFound("This token does not exist.");
        }
    }

    /// <summary>Returns what agents did: those of this user, or of everybody when the user may see that.</summary>
    /// <param name="context">Who is asking.</param>
    /// <param name="before">Continues after this call.</param>
    public async Task<AgentCallList> AgentCallsAsync(KalvatoContext context, string? before = null)
    {
        RequirePerson(context);
        var everybody = Panel.Options.Storage.AgentCallsPolicy is { } policy && await context.IsAllowedAsync(policy);
        var rows = await Store.RunAsync(context.Services, false, session => session.ListAsync(
            "select * from kalvato.agent_call where panel = @p0 and coalesce(tenant, '') = @p1 and id < @p2" + (everybody ? "" : " and user_id = @p3") + " order by id desc" + session.Page(CallsOnPage + 1),
            row => new AgentCall(
                Convert.ToString(row["id"], CultureInfo.InvariantCulture)!, row.Text("tool"), row["resource"] as string, Panel.Find(row["resource"] as string ?? "")?.PluralLabel,
                row["record_key"] as string, row["details"] as string, row.Text("state"), row["message"] as string, row["user_name"] as string, row["token_name"] as string, row.Time("created_at")!.Value),
            Panel.Name, context.TenantKey ?? "", ReadId(before) ?? long.MaxValue, context.UserId), context.CancellationToken);
        var page = rows.Take(CallsOnPage).ToList();
        return new AgentCallList(page, rows.Count > CallsOnPage ? page[^1].Id : null, everybody);
    }

    /// <summary>Finds the owner of a token. A token that is unknown, too old or made for another tenant gives nothing.</summary>
    internal async Task<UsedToken?> UseTokenAsync(IServiceProvider services, string secret, string? tenant, CancellationToken cancellationToken)
    {
        if (!secret.StartsWith(TokenPrefix, StringComparison.Ordinal) || secret.Length != TokenPrefix.Length + 64)
        {
            return null;
        }

        var now = UtcNow(services);
        return await Store.RunAsync(services, false, async session =>
        {
            // The secret is random and long, so a plain hash is safe and finding it needs no comparison in code.
            var found = await session.ListAsync(
                "select * from kalvato.token where hash = @p0 and panel = @p1 and coalesce(tenant, '') = @p2 and expires_at > @p3",
                row => (Id: (Guid)row["id"]!, Used: row.Time("used_at"), Token: new UsedToken(row.Text("user_id"), row.Text("name"), (bool)row["can_write"]!)),
                Hash(secret), Panel.Name, tenant ?? "", now);
            if (found.Count == 0)
            {
                return null;
            }

            if (found[0].Used is not { } used || now - used > TimeSpan.FromMinutes(1))
            {
                await session.ExecuteAsync("update kalvato.token set used_at = @p1 where id = @p0", found[0].Id, now);
            }

            return found[0].Token;
        }, cancellationToken);
    }

    /// <summary>Records a call before it runs, so that no call goes without an entry.</summary>
    internal Task<long> StartCallAsync(KalvatoContext context, string tool, string? resource, string? key, string? details, string? token) =>
        Store.RunAsync(context.Services, false, async session => Convert.ToInt64(await session.ScalarAsync(
            "insert into kalvato.agent_call (panel, tenant, user_id, user_name, token_name, tool, resource, record_key, details, state, created_at) "
                + (session.IsSqlServer ? "output inserted.id " : "") + "values (@p0, @p1, @p2, @p3, @p4, @p5, @p6, @p7, @p8, 'started', @p9)" + (session.IsSqlServer ? "" : " returning id"),
            Panel.Name, context.TenantKey, context.UserId, Short(context.RecordedName, 300), token, tool, Short(resource, 200), Short(key, 450), Short(details, 2000), UtcNow(context.Services)), CultureInfo.InvariantCulture), context.CancellationToken);

    /// <summary>Adds how a call ended.</summary>
    internal Task EndCallAsync(KalvatoContext context, long id, string? key, string? problem) =>
        Store.RunAsync(context.Services, false, session => session.ExecuteAsync(
            "update kalvato.agent_call set state = @p1, message = @p2, record_key = coalesce(@p3, record_key) where id = @p0",
            id, problem is null ? "done" : "failed", Short(problem, 1000), Short(key, 450)), CancellationToken.None);

    private static string? Short(string? text, int length) => text is null ? null : Cut(text, length);

    private static string Hash(string secret) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(secret)));

    /// <summary>Tokens are for people. An agent must not be able to make itself another one.</summary>
    private static void RequirePerson(KalvatoContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        RequireUser(context);
        if (context.Origin != Origin.Panel)
        {
            throw KalvatoException.Forbidden("Only a person can do this in the panel.");
        }

        // A token would still open the account of the other user when acting has ended.
        if (context.Actor is not null)
        {
            throw KalvatoException.Forbidden("Only the user can do this, not somebody who acts as the user.");
        }
    }
}
