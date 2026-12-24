using Kalvato.Dashboards;
using Kalvato.Engine;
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
        .Number("Own", _ => Task.FromResult(42m));
}

public class DashboardTests(Databases databases)
{
    public static readonly TheoryData<Source> Sources = [.. Enum.GetValues<Source>()];

    private static readonly DateOnly To = DateOnly.FromDateTime(SampleData.LastDay);

    private static PeriodRequest Days(int days) => new(To.AddDays(1 - days), To);

    private Task<Session> OpenAsync(Source source, params string[] roles) => Session.OpenAsync(databases, source, panel => panel.AddResource<Orders>().AddResource<Customers>().AddResource<Products>().AddResource<Categories>().AddResource<ClosedTags>().AddDashboard<Overview>(), roles);

    private static async Task<T> LoadAsync<T>(Session session, string widget, int days = 30, KalvatoContext? context = null) =>
        (T)(await session.Engine.WidgetAsync(context ?? session.Context, "overview", widget, Days(days)))!;

    [Theory, MemberData(nameof(Sources))]
    public async Task Numbers_match_the_database(Source source)
    {
        await using var session = await OpenAsync(source);
        var (from, end) = (SampleData.LastDay.Date.AddDays(-29), SampleData.LastDay.Date.AddDays(1));
        var orders = session.Services.GetRequiredService<ShopDb>().Orders;
        var expected = await orders.Where(o => o.Status != OrderStatus.Cancelled && o.PlacedAt >= from && o.PlacedAt < end).SumAsync(o => o.Total, TestContext.Current.CancellationToken);
        var before = await orders.Where(o => o.Status != OrderStatus.Cancelled && o.PlacedAt >= from.AddDays(-30) && o.PlacedAt < from).SumAsync(o => o.Total, TestContext.Current.CancellationToken);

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
