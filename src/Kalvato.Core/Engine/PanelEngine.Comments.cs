using System.Globalization;
using Kalvato.History;
using Kalvato.Languages;
using Kalvato.Resources;

namespace Kalvato.Engine;

/// <summary>What somebody wrote about a record.</summary>
/// <param name="Id">The identifier.</param>
/// <param name="Text">The text.</param>
/// <param name="User">Who wrote it.</param>
/// <param name="CreatedAt">When.</param>
/// <param name="ChangedAt">When the text was changed later.</param>
/// <param name="IsMine">True when this user wrote it, and can change it.</param>
public sealed record RecordComment(string Id, string Text, string? User, DateTime CreatedAt, DateTime? ChangedAt, bool IsMine);

/// <summary>The newest comments on a record.</summary>
/// <param name="Items">The comments, newest first.</param>
/// <param name="Next">Where the older ones start, or null.</param>
public sealed record CommentsResult(IReadOnlyList<RecordComment> Items, string? Next);

/// <summary>A comment to save.</summary>
/// <param name="Text">The text.</param>
public sealed record CommentRequest(string? Text);

/// <summary>Comments on records.</summary>
public sealed partial class PanelEngine
{
    private const int CommentPage = 20;
    private const int CommentLength = 4000;
    private const string CommentsOfRecord = "panel = @p0 and coalesce(tenant, '') = @p1 and entity = @p2 and record_key = @p3";

    /// <summary>Returns what people wrote about a record.</summary>
    /// <param name="context">Who is asking.</param>
    /// <param name="view">The list that the record belongs to.</param>
    /// <param name="key">The record.</param>
    /// <param name="before">Continues after this comment.</param>
    public async Task<CommentsResult> CommentsAsync(KalvatoContext context, ResourceView view, string key, string? before = null)
    {
        await RequireCommentsAsync(context, view, key);
        var rows = await Store.RunAsync(context.Services, false, session => session.ListAsync(
            $"select * from kalvato.comment where {CommentsOfRecord} and id < @p4 order by id desc" + session.Page(CommentPage + 1),
            row => new RecordComment(
                Convert.ToString(row["id"], CultureInfo.InvariantCulture)!, row.Text("body"), row["user_name"] as string, row.Time("created_at")!.Value, row.Time("changed_at"), row.Text("user_id") == context.UserId),
            [.. CommentPlace(context, view, key), ReadId(before) ?? long.MaxValue]), context.CancellationToken);
        return rows.Count > CommentPage ? new([.. rows.Take(CommentPage)], rows[CommentPage - 1].Id) : new(rows, null);
    }

    /// <summary>Adds a comment, and tells the others who wrote about the record.</summary>
    public async Task AddCommentAsync(KalvatoContext context, ResourceView view, string key, CommentRequest request)
    {
        var title = await RequireCommentsAsync(context, view, key);
        var text = CommentText(request);
        var place = CommentPlace(context, view, key);
        var others = await Store.RunAsync(context.Services, true, async session =>
        {
            await session.ExecuteAsync(
                "insert into kalvato.comment (panel, tenant, entity, record_key, user_id, user_name, body, created_at) values (@p0, @p1, @p2, @p3, @p4, @p5, @p6, @p7)",
                [.. place, context.UserId, Cut(context.RecordedName ?? "", 300), text, UtcNow(context.Services)]);
            return await session.ListAsync(
                $"select distinct user_id from kalvato.comment where {CommentsOfRecord} and user_id <> @p4 order by user_id" + session.Page(100), row => row.Text("user_id"), [.. place, context.UserId]);
        }, context.CancellationToken);

        Live.Publish(new(HistoryRow.NameOf(view.Resource.Entity), Panel.Name, context.TenantKey));

        // The message says where, not what. Somebody may have lost access to the record since.
        var note = new Notification(
            Text.Get("{name} wrote a comment", ("name", context.RecordedName)), Cut(title, 300), Tone.Info,
            context.TenantKey is null && view.Via is null ? $"{view.Resource.Name}/{Uri.EscapeDataString(key)}" : null, "message-square");
        foreach (var other in others)
        {
            await NotifyAsync(context.Services, other, note, context.CancellationToken);
        }
    }

    /// <summary>Changes a comment of the user.</summary>
    public async Task ChangeCommentAsync(KalvatoContext context, ResourceView view, string key, string id, CommentRequest request)
    {
        await RequireCommentsAsync(context, view, key);
        await RequireOwnAsync(context, view, key, id, "update kalvato.comment set body = @p6, changed_at = @p7", CommentText(request), UtcNow(context.Services));
    }

    /// <summary>Removes a comment of the user.</summary>
    public async Task RemoveCommentAsync(KalvatoContext context, ResourceView view, string key, string id)
    {
        await RequireCommentsAsync(context, view, key);
        await RequireOwnAsync(context, view, key, id, "delete from kalvato.comment");
    }

    /// <summary>Whoever cannot open the record cannot read or write about it either. Returns the title of the record.</summary>
    private async Task<string> RequireCommentsAsync(KalvatoContext context, ResourceView view, string key)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(view);
        await RequireAsync(context, view.Resource, Ability.Comment);
        RequireUser(context);
        return (await GetAsync(context, view, key)).Title ?? view.Resource.Label;
    }

    private async Task RequireOwnAsync(KalvatoContext context, ResourceView view, string key, string id, string change, params object?[] values)
    {
        object?[] all = [.. CommentPlace(context, view, key), context.UserId, ReadId(id) ?? 0, .. values];
        if (await Store.RunAsync(context.Services, false, session => session.ExecuteAsync($"{change} where {CommentsOfRecord} and user_id = @p4 and id = @p5", all), context.CancellationToken) == 0)
        {
            throw KalvatoException.NotFound("This comment does not exist or somebody else wrote it.");
        }

        Live.Publish(new(HistoryRow.NameOf(view.Resource.Entity), Panel.Name, context.TenantKey));
    }

    private object?[] CommentPlace(KalvatoContext context, ResourceView view, string key) =>
        [Panel.Name, context.TenantKey ?? "", HistoryRow.NameOf(view.Resource.Entity), HistoryRow.KeyOf(key)];

    private static string CommentText(CommentRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var text = request.Text?.Trim() ?? "";
        return text.Length is > 0 and <= CommentLength ? text : throw KalvatoException.Invalid(Text.Get("Write between 1 and {count} characters.", ("count", CommentLength)));
    }
}
