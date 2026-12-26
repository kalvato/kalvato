using System.Text.Json;
using Kalvato.Data;
using Kalvato.Engine;
using Kalvato.Resources;
using Kalvato.Sample.Shop.Data;

namespace Kalvato.Data.Tests;

/// <summary>Tabs, boards, calendars, trees and the order of a list.</summary>
public sealed class ListViewTests(Databases databases)
{
    public static readonly TheoryData<Source> Sources = Server.Sources(onlyReads: true);

    [Theory, MemberData(nameof(Sources))]
    public async Task Tabs_count_and_show_their_part(Source source)
    {
        await using var session = await OpenAsync(source);
        var view = await session.ViewAsync("orders");

        var counts = await session.Engine.TabsAsync(session.Context, view);
        var open = await session.Engine.ListAsync(session.Context, view, new() { Tab = "to-pay", PageSize = 200 });
        var all = await session.Engine.ListAsync(session.Context, view, new() { Tab = "all" });

        Assert.Equal(["all", "to-pay"], counts.Keys);
        Assert.Equal(open.Total.Value, counts["to-pay"].Value);
        Assert.Equal(all.Total.Value, counts["all"].Value);
        Assert.All(open.Rows, row => Assert.Equal("Pending", row.Values["Status"]));
        await Assert.ThrowsAsync<KalvatoException>(() => session.Engine.ListAsync(session.Context, view, new() { Tab = "other" }));
    }

    [Theory, MemberData(nameof(Sources))]
    public async Task Board_has_every_record_in_one_column(Source source)
    {
        await using var session = await OpenAsync(source);
        var view = await session.ViewAsync("orders");
        var schema = (await session.Engine.DescribeAsync(session.Context, view)).Views.Single(way => way.Kind == ListViewKind.Board);

        long found = 0;
        foreach (var choice in schema.Choices!)
        {
            var column = await session.Engine.ListAsync(session.Context, view, new() { PageSize = 200, Part = new() { Kind = ListViewKind.Board, Value = Json(choice.Value) } });
            Assert.All(column.Rows, row => Assert.Equal(choice.Value!.ToString(), row.Values["Status"]));
            found += column.Total.Value;
        }

        Assert.Equal((await session.Engine.TabsAsync(session.Context, view))["all"].Value, found);
        Assert.Equal("Status", schema.Field);
        Assert.False(schema.CanBeEmpty);
        await Assert.ThrowsAsync<KalvatoException>(() => session.Engine.ListAsync(session.Context, view, new() { Part = new() { Kind = ListViewKind.Tree } }));
        await Assert.ThrowsAsync<KalvatoException>(() => session.Engine.ListAsync(session.Context, view, new() { Part = new() { Kind = ListViewKind.Board, Value = Json("Nonsense") } }));
    }

    [Theory, MemberData(nameof(Sources))]
    public async Task Calendar_shows_what_overlaps_the_days(Source source)
    {
        await using var session = await OpenAsync(source);
        var view = await session.ViewAsync("suppliers");
        var name = Guid.NewGuid().ToString("N")[..12];
        await AddAsync("before", "2040-01-01", "2040-01-31");
        await AddAsync("into", "2040-01-20", "2040-02-01");
        await AddAsync("around", "2040-01-01", "2040-12-31");
        await AddAsync("inside", "2040-02-10", null);
        await AddAsync("after", "2040-03-01", "2040-03-02");

        var month = await session.Engine.ListAsync(session.Context, view, new() { Search = name, PageSize = 200, Part = new() { Kind = ListViewKind.Calendar, From = "2040-02-01", To = "2040-03-01" } });

        Assert.Equal([$"{name} around", $"{name} inside", $"{name} into"], month.Rows.Select(row => row.Title).Order(StringComparer.Ordinal));
        Assert.Equal(("2040-01-20", "2040-02-01"), month.Rows.Where(row => row.Title.EndsWith("into", StringComparison.Ordinal)).Select(row => (row.Start?.ToString(), row.End?.ToString())).Single());
        await Assert.ThrowsAsync<KalvatoException>(() => session.Engine.ListAsync(session.Context, view, new() { Part = new() { Kind = ListViewKind.Calendar, From = "2040-02-01" } }));

        Task AddAsync(string what, string from, string? to) => SaveAsync(session, view, null, new { Name = $"{name} {what}", OnTime = 1, ContractFrom = from, ContractTo = to });
    }

    [Theory, MemberData(nameof(Sources))]
    public async Task Tree_opens_level_by_level_and_never_loops(Source source)
    {
        await using var session = await OpenAsync(source);
        var view = await session.ViewAsync("categories");
        var name = Guid.NewGuid().ToString("N")[..12];
        var top = await SaveAsync(session, view, null, new { Name = name });
        var middle = await SaveAsync(session, view, null, new { Name = name + "-m", Parent = top });
        var low = await SaveAsync(session, view, null, new { Name = name + "-l", Parent = middle });

        var roots = await LevelAsync(null);
        var below = await LevelAsync(top);
        var loop = await Assert.ThrowsAsync<KalvatoException>(() => SaveAsync(session, view, top, new { Parent = low }));
        await Assert.ThrowsAsync<KalvatoException>(() => SaveAsync(session, view, top, new { Parent = top }));

        Assert.Equal(1, roots.Single(row => row.Key == top).Children);
        Assert.DoesNotContain(roots, row => row.Key == middle);
        Assert.Equal([(middle, 1)], below.Select(row => (row.Key, row.Children ?? -1)));
        Assert.Equal(["Parent"], loop.Errors!.Keys);
        await SaveAsync(session, view, low, new { Parent = top });
        Assert.Equal([middle, low], (await LevelAsync(top)).Select(row => row.Key));

        async Task<IReadOnlyList<RecordResult>> LevelAsync(string? parent) =>
            (await session.Engine.ListAsync(session.Context, view, new() { PageSize = 200, Part = new() { Kind = ListViewKind.Tree, Value = Json(parent) } })).Rows;
    }

    [Theory, MemberData(nameof(Sources))]
    public async Task Records_move_to_another_place(Source source)
    {
        await using var session = await OpenAsync(source);
        var view = await session.ViewAsync("categories");
        var name = Guid.NewGuid().ToString("N")[..12];
        var top = await SaveAsync(session, view, null, new { Name = name });
        var keys = new List<string>();
        foreach (var letter in "abcd")
        {
            keys.Add(await SaveAsync(session, view, null, new { Name = name + letter, Parent = top }));
        }

        Assert.Equal("abcd", await OrderAsync());
        await session.Engine.OrderAsync(session.Context, view, new() { Key = keys[3], Before = keys[0] });
        Assert.Equal("dabc", await OrderAsync());
        await session.Engine.OrderAsync(session.Context, view, new() { Key = keys[3], After = keys[1] });
        Assert.Equal("abdc", await OrderAsync());
        await session.Engine.OrderAsync(session.Context, view, new() { Key = keys[2], Step = -1 });
        Assert.Equal("abcd", await OrderAsync());
        await session.Engine.OrderAsync(session.Context, view, new() { Key = keys[0], Step = -5 });
        Assert.Equal("abcd", await OrderAsync());
        await Assert.ThrowsAsync<KalvatoException>(() => session.Engine.OrderAsync(session.Context, view, new() { Key = keys[0], Before = top }));

        var reader = session.As("Reader");
        await Assert.ThrowsAsync<KalvatoException>(async () => await session.Engine.OrderAsync(reader, await session.ViewAsync("categories", reader), new() { Key = keys[0], Step = 1 }));
        Assert.True((await session.Engine.DescribeAsync(session.Context, view)).Ordered);
        Assert.False((await session.Engine.DescribeAsync(reader, await session.ViewAsync("categories", reader))).Ordered);

        async Task<string> OrderAsync() => string.Concat(
            (await session.Engine.ListAsync(session.Context, view, new() { Part = new() { Kind = ListViewKind.Tree, Value = Json(top) } })).Rows.Select(row => row.Title[^1]));
    }

    private static JsonElement Json(object? value) => JsonSerializer.SerializeToElement(value);

    private Task<Session> OpenAsync(Source source) => Session.OpenAsync(
        databases, source, panel => panel.AddResource<Orders>().AddResource<Categories>().AddResource<Suppliers>(), "Editor");

    private static Task<string> SaveAsync(Session session, ResourceView view, string? key, object values) => session.Engine.SaveAsync(
        session.Context, view, key, new() { Values = Json(values).EnumerateObject().ToDictionary(item => item.Name, item => item.Value) });

    private sealed class Orders : Resource<Order>
    {
        public override void Configure(ResourceBuilder<Order> r) => r.Table(t => t
            .Column(o => o.Number).Column(o => o.Status).Board(o => o.Status).Tab("All").Tab("To pay", _ => o => o.Status == OrderStatus.Pending));
    }

    private sealed class Categories : Resource<Category>
    {
        public override void Configure(ResourceBuilder<Category> r)
        {
            r.Policy(Ability.Update, "Editor");
            r.Table(t => t.Column(c => c.Name).Tree(c => c.Parent).Reorder(c => c.Position));
            r.Form(f => f.Field(c => c.Name).Field(c => c.Parent));
        }
    }

    private sealed class Suppliers : Resource<Supplier>
    {
        public override void Configure(ResourceBuilder<Supplier> r) =>
            r.Table(t => t.Column(s => s.Name).Searchable().Calendar(s => s.ContractFrom, s => s.ContractTo));
    }
}
