using System.Text.Json;
using Kalvato.Resources;
using Kalvato.Storage;

namespace Kalvato.Engine;

/// <summary>A message as the browser gets it.</summary>
public sealed record NotificationResult(Guid Id, string Title, string? Body, Tone Tone, string? Link, string? Icon, DateTime CreatedAt, bool IsRead);

/// <summary>The newest messages of a user.</summary>
public sealed record InboxResult(int Unread, IReadOnlyList<NotificationResult> Items);

/// <summary>A message to everyone.</summary>
/// <param name="Title">The first line.</param>
/// <param name="Body">More text.</param>
public sealed record AnnounceRequest(string? Title, string? Body);

/// <summary>A search, filter and order that a user saved for a list.</summary>
/// <param name="Id">The identifier.</param>
/// <param name="Name">The name.</param>
/// <param name="State">The query part of the address of the list.</param>
/// <param name="IsShared">True when others see it too.</param>
/// <param name="IsMine">True when this user made it.</param>
public sealed record SavedView(Guid Id, string Name, string State, bool IsShared, bool IsMine);

/// <summary>A view to save.</summary>
public sealed record SaveViewRequest(string? Name, string? State, bool IsShared);

public sealed partial class PanelEngine
{
    private const int InboxSize = 30;
    private const int AnnouncementDays = 30;

    /// <summary>True when the panel has a place for saved views and messages, and the user is known.</summary>
    public bool KeepsData(KalvatoContext context) => Store.IsEnabled && context.UserId is not null;

    /// <summary>Creates the tables for saved views and messages when they are missing.</summary>
    /// <exception cref="KalvatoConfigurationException">The database user may not create them.</exception>
    public Task PrepareStorageAsync(KalvatoContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return Store.IsEnabled ? Store.PrepareAsync(Panel.Options.Providers[0], context.Services, context.CancellationToken) : Task.CompletedTask;
    }

    /// <summary>Puts a message in the inbox of a user.</summary>
    /// <param name="services">Services of a scope.</param>
    /// <param name="userId">The identifier of the user, the same as <see cref="KalvatoContext.UserId"/>.</param>
    /// <param name="notification">The message.</param>
    /// <param name="cancellationToken">Stops the work.</param>
    public async Task NotifyAsync(IServiceProvider services, string userId, Notification notification, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(userId);
        ArgumentNullException.ThrowIfNull(notification);
        await Store.RunAsync(services, false, session => session.ExecuteAsync(
            "insert into kalvato.notification (id, panel, user_id, title, body, tone, icon, link, created_at) values (@p0, @p1, @p2, @p3, @p4, @p5, @p6, @p7, @p8)",
            Guid.NewGuid(), Panel.Name, userId, Cut(notification.Title, 300), notification.Body, notification.Tone.ToString(), notification.Icon, SafeLink(notification.Link), UtcNow(services)), cancellationToken);
    }

    /// <summary>Returns the newest messages of the user.</summary>
    public async Task<InboxResult> InboxAsync(KalvatoContext context)
    {
        if (!KeepsData(context))
        {
            return new InboxResult(0, []);
        }

        return await Store.RunAsync(context.Services, false, async session =>
        {
            var unread = Convert.ToInt32(
                await session.ScalarAsync("select count(*) from kalvato.notification where user_id = @p0 and panel = @p1 and read_at is null", context.UserId, Panel.Name),
                System.Globalization.CultureInfo.InvariantCulture);
            var own = await session.ListAsync(
                "select * from kalvato.notification where user_id = @p0 and panel = @p1 order by created_at desc" + session.Page(InboxSize),
                row => ReadMessage(row, row.Time("read_at") is not null), context.UserId, Panel.Name);
            var marks = await MarksAsync(session, context.UserId!);
            var shared = (await AnnouncedAsync(session, context.Services)).Where(message => marks.GetValueOrDefault(message.Id) < 2)
                .Select(message => message with { IsRead = marks.GetValueOrDefault(message.Id) == 1 }).ToList();
            unread += shared.Count(message => !message.IsRead);
            var items = own.Concat(shared).OrderByDescending(message => message.CreatedAt).ThenBy(message => message.Id).Take(InboxSize).ToList();
            return new InboxResult(unread, items);
        }, context.CancellationToken);
    }

    /// <summary>Marks messages as read, or removes them.</summary>
    /// <param name="context">Who is asking.</param>
    /// <param name="id">One message, or null for all.</param>
    /// <param name="remove">True to remove instead.</param>
    public async Task ChangeInboxAsync(KalvatoContext context, Guid? id, bool remove)
    {
        RequireUser(context);
        await Store.RunAsync(context.Services, true, async session =>
        {
            var start = remove ? "delete from kalvato.notification" : "update kalvato.notification set read_at = @p2";
            var end = (remove ? "" : " and read_at is null") + (id is null ? "" : " and id = @p3");
            var now = UtcNow(context.Services);
            await session.ExecuteAsync($"{start} where user_id = @p0 and panel = @p1{end}", context.UserId, Panel.Name, now, id ?? Guid.Empty);

            // A message to everyone exists once, so each person has marks of their own.
            var state = remove ? 2 : 1;
            var marks = await MarksAsync(session, context.UserId!);
            foreach (var message in (await AnnouncedAsync(session, context.Services)).Where(message => (id is null || message.Id == id) && marks.GetValueOrDefault(message.Id) < state))
            {
                await session.ExecuteAsync("insert into kalvato.announcement_read (announcement_id, user_id, state) values (@p0, @p1, @p2)", message.Id, context.UserId, state);
            }

            return true;
        }, context.CancellationToken);
    }

    /// <summary>Puts a message in the inbox of everyone who uses the panel.</summary>
    /// <param name="services">Services of a scope.</param>
    /// <param name="notification">The message.</param>
    /// <param name="cancellationToken">Stops the work.</param>
    public async Task NotifyEveryoneAsync(IServiceProvider services, Notification notification, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(notification);
        var now = UtcNow(services);
        await Store.RunAsync(services, true, async session =>
        {
            // Messages that nobody sees any more are cleaned up here.
            foreach (var old in await session.ListAsync("select id from kalvato.announcement where created_at <= @p0", row => row.Id("id"), now.AddDays(-AnnouncementDays)))
            {
                await session.ExecuteAsync("delete from kalvato.announcement_read where announcement_id = @p0", old);
            }

            await session.ExecuteAsync("delete from kalvato.announcement where created_at <= @p0", now.AddDays(-AnnouncementDays));
            return await session.ExecuteAsync(
                "insert into kalvato.announcement (id, panel, title, body, tone, icon, link, created_at) values (@p0, @p1, @p2, @p3, @p4, @p5, @p6, @p7)",
                Guid.NewGuid(), Panel.Name, Cut(notification.Title, 300), notification.Body, notification.Tone.ToString(), notification.Icon, SafeLink(notification.Link), now);
        }, cancellationToken);
    }

    /// <summary>True when the user may send a message to everyone from the inbox.</summary>
    public async Task<bool> CanAnnounceAsync(KalvatoContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return !context.ReadOnly && KeepsData(context) && Panel.Options.Storage.AnnouncePolicy is { } policy && await context.IsAllowedAsync(policy);
    }

    /// <summary>Sends a message that a user wrote to everyone.</summary>
    public async Task AnnounceAsync(KalvatoContext context, AnnounceRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!await CanAnnounceAsync(context))
        {
            throw KalvatoException.Forbidden();
        }

        var (title, body) = (request.Title?.Trim() ?? "", request.Body?.Trim() ?? "");
        if (title.Length is 0 or > 200)
        {
            throw KalvatoException.Invalid("Write a title of at most 200 characters.");
        }

        if (body.Length > 4000)
        {
            throw KalvatoException.Invalid(Languages.Text.Get("Use at most {count} characters.", ("count", 4000)));
        }

        await NotifyEveryoneAsync(context.Services, new(title, body.Length == 0 ? null : body, Icon: "megaphone"), context.CancellationToken);
    }

    /// <summary>Returns the views that a user can pick for a list.</summary>
    public async Task<IReadOnlyList<SavedView>> ViewsAsync(KalvatoContext context, ResourceDefinition resource)
    {
        ArgumentNullException.ThrowIfNull(resource);
        return !KeepsData(context) ? [] : await Store.RunAsync(context.Services, false, session => session.ListAsync(
            $"select * from kalvato.saved_view where panel = @p0 and resource = @p1 and (user_id = @p2 or is_shared = {session.True}) and coalesce(tenant, '') = @p3 order by name",
            row => new SavedView(row.Id("id"), row.Text("name"), row.Text("state"), row.Flag("is_shared"), row.Text("user_id") == context.UserId),
            Panel.Name, resource.Name, context.UserId, context.TenantKey ?? ""), context.CancellationToken);
    }

    /// <summary>Returns true when the user may share views with others.</summary>
    public async Task<bool> CanShareViewsAsync(KalvatoContext context) =>
        Panel.Options.Storage.ShareViewsPolicy is not { } policy || await context.IsAllowedAsync(policy);

    /// <summary>Saves a view, or replaces one with the same name of the same user.</summary>
    public async Task<SavedView> SaveViewAsync(KalvatoContext context, ResourceDefinition resource, SaveViewRequest request)
    {
        ArgumentNullException.ThrowIfNull(resource);
        ArgumentNullException.ThrowIfNull(request);
        RequireUser(context);
        var name = request.Name?.Trim() ?? "";
        if (name.Length is 0 or > 100)
        {
            throw KalvatoException.Invalid("Give the view a name of at most 100 characters.");
        }

        if (request.State is not { Length: <= 8000 } state)
        {
            throw KalvatoException.Invalid("This view is too large to save.");
        }

        if (request.IsShared && !await CanShareViewsAsync(context))
        {
            throw KalvatoException.Forbidden("You cannot share views.");
        }

        return await Store.RunAsync(context.Services, true, async session =>
        {
            const string Mine = "panel = @p0 and resource = @p1 and user_id = @p2 and coalesce(tenant, '') = @p3";
            object?[] owner = [Panel.Name, resource.Name, context.UserId, context.TenantKey ?? ""];
            await session.ExecuteAsync($"delete from kalvato.saved_view where {Mine} and name = @p4", [.. owner, name]);
            if (Convert.ToInt32(await session.ScalarAsync($"select count(*) from kalvato.saved_view where {Mine}", owner), System.Globalization.CultureInfo.InvariantCulture) >= 100)
            {
                throw KalvatoException.Invalid("You have 100 views for this list. Remove one first.");
            }

            var view = new SavedView(Guid.NewGuid(), name, state, request.IsShared, true);
            await session.ExecuteAsync(
                "insert into kalvato.saved_view (panel, resource, user_id, tenant, id, name, state, is_shared, created_at) values (@p0, @p1, @p2, @p3, @p4, @p5, @p6, @p7, @p8)",
                Panel.Name, resource.Name, context.UserId, context.TenantKey, view.Id, name, state, request.IsShared, UtcNow(context.Services));
            return view;
        }, context.CancellationToken);
    }

    /// <summary>Removes a view of the user.</summary>
    public async Task RemoveViewAsync(KalvatoContext context, Guid id)
    {
        RequireUser(context);
        if (await Store.RunAsync(context.Services, false, session => session.ExecuteAsync(
            "delete from kalvato.saved_view where id = @p0 and user_id = @p1 and panel = @p2", id, context.UserId, Panel.Name), context.CancellationToken) == 0)
        {
            throw KalvatoException.NotFound("This view does not exist or somebody else made it.");
        }
    }

    /// <summary>The newest messages to everyone.</summary>
    private Task<List<NotificationResult>> AnnouncedAsync(StoreSession session, IServiceProvider services) => session.ListAsync(
        "select * from kalvato.announcement where panel = @p0 and created_at > @p1 order by created_at desc" + session.Page(200),
        row => ReadMessage(row, false), Panel.Name, UtcNow(services).AddDays(-AnnouncementDays));

    /// <summary>What a user did with the messages to everyone: 1 for read, 2 for removed.</summary>
    private static async Task<Dictionary<Guid, int>> MarksAsync(StoreSession session, string user) =>
        (await session.ListAsync("select announcement_id, state from kalvato.announcement_read where user_id = @p0", row => (Id: row.Id("announcement_id"), State: row.Number("state") ?? 0), user))
        .GroupBy(mark => mark.Id).ToDictionary(group => group.Key, group => group.Max(mark => mark.State));

    private static NotificationResult ReadMessage(StoreRow row, bool isRead) => new(
        row.Id("id"), row.Text("title"), row["body"] as string, Enum.TryParse<Tone>(row.Text("tone"), out var tone) ? tone : Tone.Info,
        row["link"] as string, row["icon"] as string, row.Time("created_at")!.Value, isRead);

    private static void RequireUser(KalvatoContext context)
    {
        if (context.UserId is null)
        {
            throw KalvatoException.Forbidden("Sign in to use this.");
        }
    }

    private static string Cut(string text, int length) => text.Length <= length ? text : text[..(length - 1)] + "…";

    internal static DateTime UtcNow(IServiceProvider services)
    {
        var now = (services.GetService(typeof(TimeProvider)) as TimeProvider ?? TimeProvider.System).GetUtcNow();
        return now.UtcDateTime.AddTicks(-(now.Ticks % TimeSpan.TicksPerMillisecond));
    }
}
