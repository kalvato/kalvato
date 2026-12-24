using Kalvato.Engine;
using Kalvato.Resources;
using Kalvato.Sample.Shop.Data;

namespace Kalvato.Data.Tests;

/// <summary>Comments on records.</summary>
public sealed class CommentTests(Databases databases)
{
    public static readonly TheoryData<Source> Sources = [.. Enum.GetValues<Source>()];

    [Theory, MemberData(nameof(Sources))]
    public async Task People_write_about_a_record_and_change_only_their_own(Source source)
    {
        await using var session = await Session.OpenAsync(databases, source, panel => panel.AddResource<Talked>());
        var (engine, ann, bob) = (session.Engine, session.As("user:ann"), session.As("user:bob"));
        var view = await session.ViewAsync("customers", ann);
        var rows = (await session.ListAsync("customers", new ListRequest { PageSize = 25 })).Rows;
        var (key, elsewhere) = (rows[(int)source].Key, rows[(int)source + 5].Key);
        foreach (var comment in (await engine.CommentsAsync(ann, view, key)).Items.Where(comment => comment.IsMine))
        {
            await engine.RemoveCommentAsync(ann, view, key, comment.Id);
        }

        await engine.AddCommentAsync(ann, view, key, new("  Called them.\n<b>Pays</b> on Friday. "));
        await engine.AddCommentAsync(bob, view, key, new("Thanks"));
        var seen = (await engine.CommentsAsync(ann, view, key)).Items;
        Assert.Equal([("Thanks", "User bob", false), ("Called them.\n<b>Pays</b> on Friday.", "User ann", true)], seen.Take(2).Select(item => (item.Text, item.User, item.IsMine)));
        Assert.Empty((await engine.CommentsAsync(ann, view, elsewhere)).Items);

        // Whoever wrote before hears about it, and the person who writes does not.
        var note = (await engine.InboxAsync(ann)).Items[0];
        Assert.Equal(("User bob wrote a comment", $"customers/{key}"), (note.Title.Replace("\u2068", "").Replace("\u2069", ""), note.Link));
        Assert.DoesNotContain((await engine.InboxAsync(bob)).Items, item => item.Link == note.Link && item.Title.Contains("bob"));

        await Assert.ThrowsAsync<KalvatoException>(() => engine.ChangeCommentAsync(ann, view, key, seen[0].Id, new("Mine now")));
        await Assert.ThrowsAsync<KalvatoException>(() => engine.RemoveCommentAsync(ann, view, key, seen[0].Id));
        await Assert.ThrowsAsync<KalvatoException>(() => engine.RemoveCommentAsync(ann, view, elsewhere, seen[1].Id));
        await engine.ChangeCommentAsync(ann, view, key, seen[1].Id, new("Pays on Monday."));
        seen = (await engine.CommentsAsync(ann, view, key)).Items;
        Assert.Equal(("Pays on Monday.", true, false), (seen[1].Text, seen[1].ChangedAt is not null, seen[0].ChangedAt is not null));
        await engine.RemoveCommentAsync(bob, view, key, seen[0].Id);
        Assert.Equal("Pays on Monday.", (await engine.CommentsAsync(ann, view, key)).Items[0].Text);

        await Assert.ThrowsAsync<KalvatoException>(() => engine.AddCommentAsync(ann, view, key, new("  ")));
        await Assert.ThrowsAsync<KalvatoException>(() => engine.AddCommentAsync(ann, view, key, new(new string('x', 4001))));
        await Assert.ThrowsAsync<KalvatoException>(() => engine.AddCommentAsync(ann, view, "999999", new("Nobody")));
    }

    [Theory, MemberData(nameof(Sources))]
    public async Task Rules_of_the_record_and_the_policy_count(Source source)
    {
        await using var session = await Session.OpenAsync(databases, source, panel => panel.AddResource<Guarded>().AddResource<Products>());
        var (reader, writer) = (session.As("user:cat"), session.As("user:dan", "Writers"));
        var view = await session.ViewAsync("customers", writer);
        Assert.DoesNotContain("comment", (await session.Engine.DescribeAsync(reader, view)).Abilities);
        Assert.Contains("comment", (await session.Engine.DescribeAsync(writer, view)).Abilities);
        var products = await session.ViewAsync("products", writer);
        Assert.DoesNotContain("comment", (await session.Engine.DescribeAsync(writer, products)).Abilities);

        var local = (await session.ListAsync("customers", new ListRequest(), writer)).Rows[0].Key;
        await Assert.ThrowsAsync<KalvatoException>(() => session.Engine.CommentsAsync(reader, view, local));
        await session.Engine.CommentsAsync(writer, view, local);

        // A record outside the scope of the resource has no comments either.
        await using var all = await Session.OpenAsync(databases, source, panel => panel.AddResource<Talked>());
        var hidden = (await all.ListAsync("customers", new ListRequest { PageSize = 200 })).Rows.Select(row => row.Key).Except((await session.ListAsync("customers", new ListRequest { PageSize = 200 }, writer)).Rows.Select(row => row.Key)).First();
        await Assert.ThrowsAsync<KalvatoException>(() => session.Engine.CommentsAsync(writer, view, hidden));
        await Assert.ThrowsAsync<KalvatoException>(() => session.Engine.AddCommentAsync(writer, view, hidden, new("Hello")));
    }

    [Theory, MemberData(nameof(Sources))]
    public async Task Older_comments_come_page_by_page(Source source)
    {
        await using var session = await Session.OpenAsync(databases, source, panel => panel.AddResource<Talked>());
        var context = session.As("user:eve");
        var view = await session.ViewAsync("customers", context);
        var key = (await session.ListAsync("customers", new ListRequest { PageSize = 25 })).Rows[10 + (int)source].Key;
        for (var number = 1; number <= 23; number++)
        {
            await session.Engine.AddCommentAsync(context, view, key, new($"Number {number}"));
        }

        var first = await session.Engine.CommentsAsync(context, view, key);
        var second = await session.Engine.CommentsAsync(context, view, key, first.Next);
        Assert.Equal((20, "Number 23", "Number 3"), (first.Items.Count, first.Items[0].Text, second.Items[0].Text));
        Assert.Null(second.Next);
    }

    private sealed class Talked : Resource<Customer>
    {
        public override void Configure(ResourceBuilder<Customer> r) => r.Comments();
    }

    private sealed class Guarded : Resource<Customer>
    {
        public override void Configure(ResourceBuilder<Customer> r) => r.Comments().Policy(Ability.Comment, "Writers").Scope(_ => customer => customer.Id > 20);
    }
}
