using Kalvato.Dashboards;
using Kalvato.Engine;
using Kalvato.History;
using Kalvato.Resources;
using Kalvato.Sample.Shop.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Kalvato.Data.Tests;

public sealed class Overview : Dashboard
{
    public override void Configure(DashboardBuilder d) => d
        .Period(30)
        .Number<Order>("Orders", w => w.On(o => o.PlacedAt))
        .Number<Order>("Revenue", w => w.Sum(o => o.Total).Where(o => o.Status != OrderStatus.Cancelled).On(o => o.PlacedAt).Money("USD"))
        .Number<Customer>("Customers")
        .Number<Customer>("Credit", w => w.Sum(c => c.CreditLimit))
        .Chart<Order>("By day", w => w.On(o => o.PlacedAt).Series(o => o.Status))
        .Chart<Order>("By month", w => w.Average(o => o.Total).On(o => o.PlacedAt, DateUnit.Month))
        .Chart<Order>("By status", w => w.By(o => o.Status).On(o => o.PlacedAt))
        .Chart<Order>("By customer", w => w.By(o => o.Customer.Name, 3).On(o => o.PlacedAt).Pie())
        .Table<Order>("Newest", t => t.Column(o => o.Number).Column(o => o.Total), w => w.Rows(5))
        .Number("Own", _ => Task.FromResult(42m), w => w.Goal(50).Icon("target").Link("All orders", "orders"))
        .Chart<Order>("Areas", w => w.On(o => o.PlacedAt).Series(o => o.Status).Area())
        .Chart<Order>("Days", w => w.On(o => o.PlacedAt, DateUnit.Month).Heatmap())
        .Chart<Order>("Pairs", w => w.By(o => o.Customer.Name, 4).Series(o => o.Status).On(o => o.PlacedAt).Heatmap())
        .Feed<Order>("Latest", o => o.PlacedAt, t => t.Column(o => o.Total), w => w.Rows(4))
        .Activity("Changes", 3, typeof(Order), typeof(Customer))
        .Note("Hello", "One.\n\nTwo.", w => w.Link("Orders", "orders"));
}

public class DashboardTests(Databases databases)
{
    private sealed class AreaByValue : Dashboard
    {
        public override void Configure(DashboardBuilder d) => d.Chart<Order>("Wrong", w => w.By(o => o.Status).Area());
    }

    private sealed class GoalOfChart : Dashboard
    {
        public override void Configure(DashboardBuilder d) => d.Chart<Order>("Wrong", w => w.On(o => o.PlacedAt).Goal(3));
    }

    private sealed class HalfPairs : Dashboard
    {
        public override void Configure(DashboardBuilder d) => d.Chart<Order>("Wrong", w => w.By(o => o.Status).Heatmap());
    }

    public static readonly TheoryData<Source> Sources = Server.Sources(onlyReads: true);

    private static readonly DateOnly To = DateOnly.FromDateTime(Databases.LastDay);

    private static PeriodRequest Days(int days) => new(To.AddDays(1 - days), To);

    private Task<Session> OpenAsync(Source source, params string[] roles) => Session.OpenAsync(databases, source, panel => panel.AddResource<Orders>().AddResource<Customers>().AddResource<Products>().AddResource<Categories>().AddResource<ClosedTags>().AddDashboard<Overview>(), roles);

    private static async Task<T> LoadAsync<T>(Session session, string widget, int days = 30, KalvatoContext? context = null) =>
        (T)(await session.Engine.WidgetAsync(context ?? session.Context, "overview", widget, Days(days)))!;

    [Theory, MemberData(nameof(Sources))]
    public async Task Numbers_match_the_database(Source source)
    {
        await using var session = await OpenAsync(source);
        var (from, end) = (Databases.LastDay.Date.AddDays(-29), Databases.LastDay.Date.AddDays(1));
        var orders = session.Services.GetRequiredService<ShopDb>().Orders;
        var expected = (await orders.Where(o => o.Status != OrderStatus.Cancelled && o.PlacedAt >= from && o.PlacedAt < end).Select(o => o.Total).ToListAsync(TestContext.Current.CancellationToken)).Sum();
        var before = (await orders.Where(o => o.Status != OrderStatus.Cancelled && o.PlacedAt >= from.AddDays(-30) && o.PlacedAt < from).Select(o => o.Total).ToListAsync(TestContext.Current.CancellationToken)).Sum();

        var number = await LoadAsync<NumberResult>(session, "revenue");

        Assert.NotEqual(0, expected);
        Assert.Equal(expected, Read(number.Value));
        Assert.Equal(before, Read(number.Previous));
        Assert.Equal(30, number.Points!.Count);
        Assert.Equal((double)expected, number.Points.Sum(), 2);
    }

    [Theory, MemberData(nameof(Sources))]
    public async Task Charts_add_up_to_the_total(Source source)
    {
        await using var session = await OpenAsync(source);
        var total = Read((await LoadAsync<NumberResult>(session, "orders", 60)).Value);

        var days = await LoadAsync<ChartResult>(session, "by-day", 60);
        var status = await LoadAsync<ChartResult>(session, "by-status", 60);
        var customers = await LoadAsync<ChartResult>(session, "by-customer", 60);
        var months = await LoadAsync<ChartResult>(session, "by-month", 60);

        Assert.True(total > 20);
        Assert.Equal(60, days.Labels.Count);
        Assert.Equal((double)total, days.Series.Sum(series => series.Values.Sum()));
        Assert.Contains("Paid", days.Series.Select(series => series.Name));
        Assert.Equal((double)total, status.Series.Single().Values.Sum());
        Assert.Equal(3, customers.Labels.Count);
        Assert.Equal("Other", customers.Labels[^1]);
        Assert.Equal((double)total, customers.Series.Single().Values.Sum());
        Assert.All(months.Labels, label => Assert.EndsWith("-01", label));
    }

    [Theory, MemberData(nameof(Sources))]
    public async Task Widgets_follow_the_rules_of_the_resource(Source source)
    {
        await using var session = await OpenAsync(source);
        var (local, finance) = (session.As("Local"), session.As("Finance"));

        var all = await LoadAsync<NumberResult>(session, "customers");
        var some = await LoadAsync<NumberResult>(session, "customers", 30, local);
        var seen = (await session.Engine.DashboardAsync(session.Context, "overview")).Widgets.Select(widget => widget.Name);
        var seenByFinance = (await session.Engine.DashboardAsync(finance, "overview")).Widgets.Select(widget => widget.Name);

        Assert.True(Read(some.Value) < Read(all.Value) && Read(some.Value) > 0);
        Assert.DoesNotContain("credit", seen);
        Assert.Contains("credit", seenByFinance);
        await Assert.ThrowsAsync<KalvatoException>(() => LoadAsync<NumberResult>(session, "credit"));
    }

    [Theory, MemberData(nameof(Sources))]
    public async Task Table_and_own_number_work(Source source)
    {
        await using var session = await OpenAsync(source);

        var table = await LoadAsync<TableResult>(session, "newest");
        var own = await LoadAsync<NumberResult>(session, "own");

        Assert.Equal(5, table.Rows.Count);
        Assert.Equal(["Number", "Total"], table.Columns.Select(column => column.Name));
        Assert.Equal(42m, own.Value);
    }

    [Theory, MemberData(nameof(Sources))]
    public async Task Areas_and_squares_add_up_to_the_total(Source source)
    {
        await using var session = await OpenAsync(source);
        var total = (double)Read((await LoadAsync<NumberResult>(session, "orders", 60)).Value);

        var areas = await LoadAsync<ChartResult>(session, "areas", 60);
        var days = await LoadAsync<ChartResult>(session, "days", 60);
        var pairs = await LoadAsync<ChartResult>(session, "pairs", 60);

        Assert.Equal(total, areas.Series.Sum(series => series.Values.Sum()));
        Assert.Equal((60, DateUnit.Day), (days.Labels.Count, days.Unit));
        Assert.Equal(total, days.Series.Single().Values.Sum());
        Assert.Equal(4, pairs.Labels.Count);
        Assert.Equal(total, pairs.Series.Sum(series => series.Values.Sum()));
        Assert.Null(pairs.Unit);
    }

    [Theory, MemberData(nameof(Sources))]
    public async Task Goal_note_and_feed_reach_the_browser(Source source)
    {
        await using var session = await OpenAsync(source);
        var widgets = (await session.Engine.DashboardAsync(session.Context, "overview")).Widgets.ToDictionary(widget => widget.Name);

        var own = await LoadAsync<NumberResult>(session, "own");
        var feed = await LoadAsync<TableResult>(session, "latest");

        Assert.Equal(50m, Read(own.Goal));
        Assert.Null((await LoadAsync<NumberResult>(session, "orders")).Goal);
        Assert.Equal(("target", "orders"), (widgets["own"].Icon, widgets["own"].Links!.Single().Address));
        Assert.Equal(("One.\n\nTwo.", false), (widgets["hello"].Text, widgets["hello"].HasPeriod));
        Assert.Equal(["PlacedAt", "Total"], feed.Columns.Select(column => column.Name));
        Assert.Equal(4, feed.Rows.Count);
        var times = feed.Rows.Select(row => DateTime.Parse(row.Values["PlacedAt"]!.ToString()!, System.Globalization.CultureInfo.InvariantCulture)).ToList();
        Assert.Equal(times.OrderDescending(), times);
    }

    [Theory, MemberData(nameof(Sources))]
    public async Task Activity_shows_only_what_the_user_may_read(Source source)
    {
        await using var session = await OpenAsync(source, "Editor");
        var view = await session.ViewAsync("customers");
        var name = Guid.NewGuid().ToString("N");
        var values = new { Name = name, Email = $"{name}@example.com", Country = "ZA" };
        var key = await session.Engine.SaveAsync(session.Context, view, null, new() { Values = System.Text.Json.JsonSerializer.SerializeToElement(values).EnumerateObject().ToDictionary(item => item.Name, item => item.Value) });

        var changes = await LoadAsync<IReadOnlyList<ActivityEntry>>(session, "changes");
        var newest = changes.First(change => change.Resource == "customers");

        Assert.InRange(changes.Count, 1, 3);
        Assert.Equal((key, name, HistoryKind.Created), (newest.Key, newest.Title, newest.Kind));
        Assert.Equal(changes.OrderByDescending(change => change.At).Select(change => change.At), changes.Select(change => change.At));
    }

    [Fact]
    public async Task Wrong_widgets_are_refused_with_a_reason()
    {
        await CheckAsync<AreaByValue>("shows areas over time");
        await CheckAsync<GoalOfChart>("only a number has one");
        await CheckAsync<HalfPairs>("a square per day");

        async Task CheckAsync<T>(string reason) where T : Dashboard, new()
        {
            var error = await Assert.ThrowsAsync<KalvatoConfigurationException>(() => Session.OpenAsync(databases, Source.PostgresEf, panel => panel.AddResource<Orders>().AddDashboard<T>()));
            Assert.Contains(reason, error.Message, StringComparison.Ordinal);
        }
    }

    [Theory, MemberData(nameof(Sources))]
    public async Task Views_belong_to_their_maker_unless_shared(Source source)
    {
        await using var session = await OpenAsync(source);
        var resource = session.Engine.Panel.Find("orders")!;
        var other = new KalvatoContext(new(new System.Security.Claims.ClaimsIdentity([new("sub", "8")], "test")), session.Services);
        var name = "Paid " + source;

        var mine = await session.Engine.SaveViewAsync(session.Context, resource, new(name, "?q=a", false));
        Assert.DoesNotContain(await session.Engine.ViewsAsync(other, resource), view => view.Id == mine.Id);

        // The same name replaces the first one.
        var shared = await session.Engine.SaveViewAsync(session.Context, resource, new(name, "?q=b", true));
        var found = Assert.Single(await session.Engine.ViewsAsync(other, resource), view => view.Name == name);
        Assert.Equal((shared.Id, "?q=b", false), (found.Id, found.State, found.IsMine));

        await Assert.ThrowsAsync<KalvatoException>(() => session.Engine.RemoveViewAsync(other, shared.Id));
        await session.Engine.RemoveViewAsync(session.Context, shared.Id);
        Assert.DoesNotContain(await session.Engine.ViewsAsync(session.Context, resource), view => view.Name == name);
    }

    [Theory, MemberData(nameof(Sources))]
    public async Task Message_to_everyone_is_read_and_removed_by_each_person(Source source)
    {
        await using var session = await Session.OpenAsync(databases, source, panel => panel.Storage.AnnouncePolicy = "Boss", "Boss");
        var (engine, mine, other) = (session.Engine, session.Context, session.As("Clerk", "user:9"));
        await engine.ChangeInboxAsync(mine, null, remove: true);
        await engine.ChangeInboxAsync(other, null, remove: true);

        Assert.True(await engine.CanAnnounceAsync(mine));
        Assert.False(await engine.CanAnnounceAsync(other));
        await Assert.ThrowsAsync<KalvatoException>(() => engine.AnnounceAsync(other, new("Hello", null)));
        await Assert.ThrowsAsync<KalvatoException>(() => engine.AnnounceAsync(mine, new(" ", null)));
        await engine.AnnounceAsync(mine, new("Closed on Friday", "Back on Monday."));
        await engine.NotifyAsync(session.Services, "7", new("Only for one"), TestContext.Current.CancellationToken);

        var inbox = await engine.InboxAsync(mine);
        Assert.Equal((2, 2), (inbox.Unread, inbox.Items.Count));
        var message = Assert.Single((await engine.InboxAsync(other)).Items);
        Assert.Equal(("Closed on Friday", "Back on Monday.", false), (message.Title, message.Body, message.IsRead));

        // What one person does with it changes nothing for the others.
        await engine.ChangeInboxAsync(other, message.Id, remove: false);
        await engine.ChangeInboxAsync(other, message.Id, remove: false);
        inbox = await engine.InboxAsync(other);
        Assert.Equal((0, true), (inbox.Unread, Assert.Single(inbox.Items).IsRead));
        Assert.Equal(2, (await engine.InboxAsync(mine)).Unread);
        await engine.ChangeInboxAsync(other, null, remove: true);
        Assert.Empty((await engine.InboxAsync(other)).Items);
        Assert.Equal(2, (await engine.InboxAsync(mine)).Items.Count);
        await engine.ChangeInboxAsync(mine, null, remove: true);
        Assert.Empty((await engine.InboxAsync(mine)).Items);
    }

    [Theory, MemberData(nameof(Sources))]
    public async Task Inbox_keeps_messages_apart(Source source)
    {
        await using var session = await OpenAsync(source);
        await session.Engine.ChangeInboxAsync(session.Context, null, remove: true);

        await session.Engine.NotifyAsync(session.Services, "7", new("Ready", "Your file is ready.", Tone.Success, "orders"), TestContext.Current.CancellationToken);
        await session.Engine.NotifyAsync(session.Services, "7", new("Bad link", Link: "javascript:alert(1)"), TestContext.Current.CancellationToken);
        await session.Engine.NotifyAsync(session.Services, "8", new("For somebody else"), TestContext.Current.CancellationToken);
        var inbox = await session.Engine.InboxAsync(session.Context);

        Assert.Equal(2, inbox.Unread);
        var ready = Assert.Single(inbox.Items, item => item.Title == "Ready");
        Assert.Equal((Tone.Success, "orders", false), (ready.Tone, ready.Link, ready.IsRead));
        Assert.Null(inbox.Items.Single(item => item.Title == "Bad link").Link);

        await session.Engine.ChangeInboxAsync(session.Context, ready.Id, remove: false);
        Assert.Equal(1, (await session.Engine.InboxAsync(session.Context)).Unread);
        await session.Engine.ChangeInboxAsync(session.Context, null, remove: true);
        Assert.Empty((await session.Engine.InboxAsync(session.Context)).Items);
    }

    [Theory, MemberData(nameof(Sources))]
    public async Task Menu_shows_what_the_user_may_open(Source source)
    {
        await using var session = await Session.OpenAsync(databases, source, panel => panel
            .AddResource<Customers>().AddResource<Waiting>().AddDashboard<Empty>()
            .AddPage("Tools", "tools", page => page.Policy = "Managers")
            .Menu(menu => menu.Group("Work").Link("Help", "https://example.com", link => link.Group = "More").Link("Secret", "/secret", link => link.Policy = "Managers")));

        var menu = await session.Engine.MenuAsync(session.Context);
        var badge = Assert.Single(await session.Engine.BadgesAsync(session.Context));
        var pending = await session.Services.GetRequiredService<ShopDb>().Orders.CountAsync(o => o.Status == OrderStatus.Pending, TestContext.Current.CancellationToken);

        Assert.Equal(["Start", "Customers", "Orders", "Help"], menu.Select(item => item.Label));
        Assert.Equal("", menu[0].Name);
        Assert.Contains(await session.Engine.MenuAsync(session.As("Managers")), item => item.Name == "-/pages/tools");
        Assert.Equal(pending > 99 ? "99+" : $"{pending}", badge.Text);
        await Assert.ThrowsAsync<KalvatoException>(() => session.Engine.PageAsync(session.Context, "tools"));
    }

    [Fact]
    public async Task Two_pages_or_dashboards_cannot_share_an_address()
    {
        static Task<Panel> Build(Action<PanelBuilder> configure)
        {
            var panel = new PanelBuilder("test");
            configure(panel);
            return Panel.BuildAsync(panel, new ServiceCollection().BuildServiceProvider(), TestContext.Current.CancellationToken);
        }

        var pages = await Assert.ThrowsAsync<KalvatoConfigurationException>(() => Build(panel => panel.AddPage("Sales map", "a").AddPage("Sales Map", "b")));
        Assert.Contains("'sales-map'", pages.Message, StringComparison.Ordinal);
        await Assert.ThrowsAsync<KalvatoConfigurationException>(() => Build(panel => panel.AddDashboard<Empty>().AddDashboard<Empty>()));
        await Build(panel => panel.AddPage("Sales map", "a").AddPage("Stock map", "a").AddDashboard<Empty>());
    }

    private sealed class Empty : Dashboard
    {
        public override void Configure(DashboardBuilder d) => d.Title("Start");
    }

    private sealed class Waiting : Resource<Order>
    {
        public override void Configure(ResourceBuilder<Order> r) => r.Menu("Work").MenuBadge(o => o.Status == OrderStatus.Pending, Tone.Warning);
    }

    private static decimal Read(object? value) => Convert.ToDecimal(value, System.Globalization.CultureInfo.InvariantCulture);
}
