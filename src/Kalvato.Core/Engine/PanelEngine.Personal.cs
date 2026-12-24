using System.Text.Json;
using Kalvato.Resources;
using Kalvato.Storage;

namespace Kalvato.Engine;

/// <summary>A message as the browser gets it.</summary>
public sealed record NotificationResult(Guid Id, string Title, string? Body, Tone Tone, string? Link, string? Icon, DateTime CreatedAt, bool IsRead);

/// <summary>The newest messages of a user.</summary>
public sealed record InboxResult(int Unread, IReadOnlyList<NotificationResult> Items);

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
        var link = notification.Link is { } address && (Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.Scheme is not ("http" or "https" or "file")) ? null : notification.Link;
        await Store.RunAsync(services, false, session => session.ExecuteAsync(
            "insert into kalvato.notification (id, panel, user_id, title, body, tone, icon, link, created_at) values (@p0, @p1, @p2, @p3, @p4, @p5, @p6, @p7, @p8)",
            Guid.NewGuid(), Panel.Name, userId, Cut(notification.Title, 300), notification.Body, notification.Tone.ToString(), notification.Icon, link, UtcNow(services)), cancellationToken);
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
                await session.ScalarAsync("select count(*) from kalvato.notification where user_id = @p0 and panel = @p1 and read_at is null", context.UserId, Panel.Name), System.Globalization.CultureInfo.InvariantCulture);
            var items = await session.ListAsync(
                "select * from kalvato.notification where user_id = @p0 and panel = @p1 order by created_at desc, id" + session.Page(InboxSize),
                row => new NotificationResult(
                    (Guid)row["id"]!, row.Text("title"), row["body"] as string, Enum.TryParse<Tone>(row.Text("tone"), out var tone) ? tone : Tone.Info,
                    row["link"] as string, row["icon"] as string, row.Time("created_at")!.Value, row["read_at"] is not null),
                context.UserId, Panel.Name);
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
        await Store.RunAsync(context.Services, false, session =>
        {
            var start = remove ? "delete from kalvato.notification" : "update kalvato.notification set read_at = @p2";
            var end = (remove ? "" : " and read_at is null") + (id is null ? "" : " and id = @p3");
            return session.ExecuteAsync($"{start} where user_id = @p0 and panel = @p1{end}", context.UserId, Panel.Name, UtcNow(context.Services), id ?? Guid.Empty);
        }, context.CancellationToken);
    }

    /// <summary>Returns the views that a user can pick for a list.</summary>
    public async Task<IReadOnlyList<SavedView>> ViewsAsync(KalvatoContext context, ResourceDefinition resource)
    {
        ArgumentNullException.ThrowIfNull(resource);
        return !KeepsData(context) ? [] : await Store.RunAsync(context.Services, false, session => session.ListAsync(
            $"select * from kalvato.saved_view where panel = @p0 and resource = @p1 and (user_id = @p2 or is_shared = {(session.IsSqlServer ? "1" : "true")}) and coalesce(tenant, '') = @p3 order by name",
            row => new SavedView((Guid)row["id"]!, row.Text("name"), row.Text("state"), (bool)row["is_shared"]!, row.Text("user_id") == context.UserId),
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
