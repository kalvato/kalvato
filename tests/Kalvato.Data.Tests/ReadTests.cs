using System.Text.Json;
using Kalvato.Engine;
using Kalvato.Sample.Shop.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Kalvato.Data.Tests;

public class ReadTests(Databases databases)
{
    public static readonly TheoryData<Source> Sources = Server.Sources(onlyReads: true);

    private Task<Session> OpenAsync(Source source, params string[] roles) =>
        Session.OpenAsync(databases, source, panel => panel.AddResource<Orders>().AddResource<Customers>().AddResource<Products>().AddResource<Categories>().AddResource<ClosedTags>(), roles);

    private static Dictionary<string, JsonElement> Filters(string json) => JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json)!;

    [Theory, MemberData(nameof(Sources))]
    public async Task A_cancelled_statement_is_not_an_error_of_the_database(Source source)
    {
        await using var session = await Session.OpenAsync(databases, source, panel => panel.AddResource<Customers>());
        var customers = (await session.ViewAsync("customers")).Resource;
        using var request = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => customers.Provider.RunAsync(session.Services, true, async work =>
        {
            await request.CancelAsync();
            return await work.CountAsync(new EntityQuery(customers.Entity), 10, request.Token);
        }, request.Token));
    }

    [Theory, MemberData(nameof(Sources))]
    public async Task List_returns_a_page_in_the_default_order(Source source)
    {
        await using var session = await OpenAsync(source);

        var first = await session.ListAsync("orders", new() { PageSize = 10 });
        var second = await session.ListAsync("orders", new() { PageSize = 10, Page = 2 });

        Assert.Equal(10, first.Rows.Count);
        Assert.Equal("SO-1200", first.Rows[0].Title);
        Assert.Equal("SO-1190", second.Rows[0].Title);
        Assert.True(first.HasMore);
        // Other tests in this database add orders of their own.
        Assert.True(first.Total is { IsExact: true, Value: >= 200 });
        Assert.Empty(first.Rows.Select(row => row.Key).Intersect(second.Rows.Select(row => row.Key)));
    }

    [Theory, MemberData(nameof(Sources))]
    public async Task Values_match_the_database(Source source)
    {
        await using var session = await OpenAsync(source, "Finance");
        var expected = await session.Services.GetRequiredService<ShopDb>().Orders.Include(o => o.Customer).Include(o => o.Lines)
            .SingleAsync(o => o.Number == "SO-1150", TestContext.Current.CancellationToken);

        var row = Assert.Single((await session.ListAsync("orders", new() { Search = "SO-1150" })).Rows);

        Assert.Equal(expected.Customer.Name, row.Values["Customer.Name"]);
        Assert.Equal(expected.Status.ToString(), row.Values["Status"]);
        Assert.Equal(expected.Total, decimal.Parse((string)row.Values["Total"]!, System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(expected.Total * 2, decimal.Parse((string)row.Values["Double"]!, System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(expected.Lines.Count, row.Values["Lines.Count"]);
        Assert.Equal(ValueCodec.ToJson(expected.Customer.CreditLimit), row.Values["Customer.CreditLimit"]);
        Assert.StartsWith(expected.PlacedAt.ToString("yyyy-MM-ddTHH:mm:ss", System.Globalization.CultureInfo.InvariantCulture), (string)row.Values["PlacedAt"]!);
        Assert.Equal(expected.CustomerId.ToString(System.Globalization.CultureInfo.InvariantCulture), row.Related!["Customer.Name"]);
    }

    [Theory, MemberData(nameof(Sources))]
    public async Task Search_ignores_case_and_needs_every_word(Source source)
    {
        await using var session = await OpenAsync(source);

        var found = await session.ListAsync("customers", new() { Search = "AMARA okaf" });

        Assert.NotEmpty(found.Rows);
        Assert.All(found.Rows, row => Assert.Equal("Amara Okafor", row.Title));
        Assert.Empty((await session.ListAsync("customers", new() { Search = "amara nobody" })).Rows);
    }

    [Theory, MemberData(nameof(Sources))]
    public async Task Search_treats_wildcards_as_plain_text(Source source)
    {
        await using var session = await OpenAsync(source);

        foreach (var text in new[] { "%", "_", "[a-z]", "'; drop table orders; --", "\\" })
        {
            Assert.Empty((await session.ListAsync("customers", new() { Search = text })).Rows);
        }
    }

    [Theory, MemberData(nameof(Sources))]
    public async Task Filters_limit_the_list(Source source)
    {
        await using var session = await OpenAsync(source);
        var db = session.Services.GetRequiredService<ShopDb>();
        var customer = await db.Orders.Select(o => o.CustomerId).FirstAsync(TestContext.Current.CancellationToken);
        var from = Databases.LastDay.AddDays(-20).Date;
        (string Json, IQueryable<Order> Expected)[] cases =
        [
            ("""{"Status":"Cancelled"}""", db.Orders.Where(o => o.Status == OrderStatus.Cancelled)),
            ("""{"Status":["Pending","Paid"]}""", db.Orders.Where(o => o.Status == OrderStatus.Pending || o.Status == OrderStatus.Paid)),
            ($$"""{"Customer":"{{customer}}"}""", db.Orders.Where(o => o.CustomerId == customer)),
            ($$$"""{"PlacedAt":{"from":"{{{from:yyyy-MM-dd}}}","to":"{{{from.AddDays(3):yyyy-MM-dd}}}"}}""",
                db.Orders.Where(o => o.PlacedAt >= DateTime.SpecifyKind(from, DateTimeKind.Utc) && o.PlacedAt < DateTime.SpecifyKind(from.AddDays(4), DateTimeKind.Utc))),
            ("""{"Total":{"from":100,"to":"200.50"}}""", db.Orders.Where(o => o.Total >= 100 && o.Total <= 200.50m)),
            ("""{"large":true}""", db.Orders.Where(o => o.Total >= 300 && o.Status != OrderStatus.Cancelled)),
            ("""{"large":true,"Status":"Pending"}""", db.Orders.Where(o => o.Total >= 300 && o.Status == OrderStatus.Pending)),
        ];

        foreach (var (json, expected) in cases)
        {
            var count = await expected.CountAsync(TestContext.Current.CancellationToken);
            Assert.InRange(count, 1, 199);
            Assert.Equal(count, (await session.ListAsync("orders", new() { Filters = Filters(json) })).Total.Value);
        }
    }

    [Theory, MemberData(nameof(Sources))]
    public async Task Filter_on_many_to_many_works(Source source)
    {
        await using var session = await OpenAsync(source);
        var db = session.Services.GetRequiredService<ShopDb>();
        var tag = await db.Tags.SingleAsync(t => t.Name == "Sale", TestContext.Current.CancellationToken);

        var sale = await session.ListAsync("products", new() { Filters = Filters($$"""{"Tags":["{{tag.Id}}"]}""") });
        var tagged = await session.ListAsync("products", new() { Filters = Filters("""{"has-tags":true}""") });

        Assert.Equal(await db.Products.CountAsync(p => p.Tags.Any(t => t.Id == tag.Id), TestContext.Current.CancellationToken), sale.Total.Value);
        Assert.Equal(await db.Products.CountAsync(p => p.Tags.Any(), TestContext.Current.CancellationToken), tagged.Total.Value);
        Assert.NotEqual(sale.Total.Value, tagged.Total.Value);
    }

    [Theory, MemberData(nameof(Sources))]
    public async Task Built_condition_joins_with_and_and_or(Source source)
    {
        await using var session = await OpenAsync(source);
        var where = JsonSerializer.Deserialize<ConditionRequest>(
            """{"any":true,"items":[{"path":"Status","operator":0,"value":"Pending"},{"items":[{"path":"Total","operator":4,"value":400},{"path":"Customer.Name","operator":6,"value":"smith"}]}]}""",
            new JsonSerializerOptions(JsonSerializerDefaults.Web));

        var count = await session.Services.GetRequiredService<ShopDb>().Orders
            .CountAsync(o => o.Status == OrderStatus.Pending || (o.Total > 400 && o.Customer.Name.Contains("Smith")), TestContext.Current.CancellationToken);

        Assert.InRange(count, 1, 199);
        Assert.Equal(count, (await session.ListAsync("orders", new() { Where = where })).Total.Value);
    }

    [Theory, MemberData(nameof(Sources))]
    public async Task Sorting_by_a_linked_value_and_a_count_works(Source source)
    {
        await using var session = await OpenAsync(source);

        var names = (await session.ListAsync("orders", new() { Sort = [new("Customer.Name")], PageSize = 200 })).Rows.Select(row => (string)row.Values["Customer.Name"]!).ToList();
        var counts = (await session.ListAsync("orders", new() { Sort = [new("Lines.Count", true)], PageSize = 200 })).Rows.Select(row => (int)row.Values["Lines.Count"]!).ToList();

        Assert.Equal(names.Order(StringComparer.Ordinal), names);
        Assert.Equal(counts.OrderDescending(), counts);
        await Assert.ThrowsAsync<KalvatoException>(() => session.ListAsync("orders", new() { Sort = [new("Double")] }));
    }

    [Theory, MemberData(nameof(Sources))]
    public async Task Totals_cover_the_whole_list(Source source)
    {
        await using var session = await OpenAsync(source);
        var orders = session.Services.GetRequiredService<ShopDb>().Orders.Where(o => o.Status == OrderStatus.Delivered);

        var list = await session.ListAsync("orders", new() { PageSize = 5, Filters = Filters("""{"Status":"Delivered"}""") });

        Assert.Equal((await orders.Select(o => o.Total).ToListAsync(TestContext.Current.CancellationToken)).Sum(), decimal.Parse((string)list.Totals["Total"]["sum"]!, System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal((await orders.Select(o => o.Total).ToListAsync(TestContext.Current.CancellationToken)).Max(), decimal.Parse((string)list.Totals["Total"]["max"]!, System.Globalization.CultureInfo.InvariantCulture));
    }

    [Theory, MemberData(nameof(Sources))]
    public async Task Restricted_value_never_leaves_the_server(Source source)
    {
        await using var session = await OpenAsync(source);
        var finance = session.As("Finance");

        var schema = await session.Engine.DescribeAsync(session.Context, await session.ViewAsync("customers"));
        var list = await session.ListAsync("customers");
        var record = await session.Engine.GetAsync(session.Context, await session.ViewAsync("customers"), list.Rows[0].Key);
        var orders = await session.ListAsync("orders");

        Assert.DoesNotContain("CreditLimit", JsonSerializer.Serialize(schema));
        Assert.DoesNotContain("CreditLimit", JsonSerializer.Serialize(list));
        Assert.DoesNotContain("CreditLimit", JsonSerializer.Serialize(record));
        Assert.DoesNotContain("CreditLimit", JsonSerializer.Serialize(orders));

        // Sorting or filtering by a hidden value would reveal it.
        await Assert.ThrowsAsync<KalvatoException>(() => session.ListAsync("customers", new() { Sort = [new("CreditLimit")] }));
        await Assert.ThrowsAsync<KalvatoException>(() => session.ListAsync("customers", new() { Filters = Filters("""{"CreditLimit":{"from":1}}""") }));
        await Assert.ThrowsAsync<KalvatoException>(() => session.ListAsync("customers", new() { Where = new() { Path = "CreditLimit", Operator = FilterOperator.IsNull } }));

        Assert.Contains("CreditLimit", JsonSerializer.Serialize(await session.ListAsync("customers", null, finance)));
        Assert.Contains("Customer.CreditLimit", JsonSerializer.Serialize(await session.ListAsync("orders", null, finance)));
    }

    [Theory, MemberData(nameof(Sources))]
    public async Task Scope_hides_records_everywhere(Source source)
    {
        await using var session = await OpenAsync(source);
        var local = session.As("Local");
        var all = await session.ListAsync("customers", new() { PageSize = 200 });
        var visible = await session.ListAsync("customers", new() { PageSize = 200 }, local);
        var hidden = all.Rows.First(row => (string?)row.Values["Country"] != "South Africa");

        Assert.InRange(visible.Rows.Count, 1, all.Rows.Count - 1);
        Assert.All(visible.Rows, row => Assert.Equal("South Africa", row.Values["Country"]));

        var error = await Assert.ThrowsAsync<KalvatoException>(async () => await session.Engine.GetAsync(local, await session.ViewAsync("customers", local), hidden.Key));
        Assert.Equal(FailureReason.NotFound, error.Reason);

        var orders = (await session.ViewAsync("orders")).Resource;
        var options = await session.Engine.OptionsAsync(local, orders, orders.Entity.FindNavigation("Customer")!, null, [hidden.Key]);
        Assert.Empty(options);
    }

    [Theory, MemberData(nameof(Sources))]
    public async Task Record_rules_decide_what_can_be_done(Source source)
    {
        await using var session = await OpenAsync(source);

        var rows = (await session.ListAsync("orders", new() { PageSize = 200 })).Rows;
        var customer = (await session.ListAsync("customers")).Rows[0];
        var managed = (await session.ListAsync("customers", null, session.As("Managers"))).Rows[0];

        Assert.All(rows, row => Assert.Equal((string)row.Values["Status"]! != "Cancelled", row.Abilities.Contains("update")));
        Assert.DoesNotContain("delete", customer.Abilities);
        Assert.Contains("delete", managed.Abilities);
    }

    [Theory, MemberData(nameof(Sources))]
    public async Task Linked_records_belong_to_the_parent(Source source)
    {
        await using var session = await OpenAsync(source);
        var db = session.Services.GetRequiredService<ShopDb>();
        var order = await db.Orders.Include(o => o.Lines).FirstAsync(o => o.Lines.Count > 2, TestContext.Current.CancellationToken);
        var product = await db.Products.Include(p => p.Tags).FirstAsync(p => p.Tags.Count > 1, TestContext.Current.CancellationToken);

        var lines = await session.Engine.OpenAsync(session.Context, "orders", ValueCodec.WriteKey([order.Id]), "Lines");
        var tags = await session.Engine.OpenAsync(session.Context, "products", ValueCodec.WriteKey([product.Id]), "Tags");

        Assert.Equal(order.Lines.Select(l => l.Id).Order().Select(id => ValueCodec.WriteKey([id])),
            (await session.Engine.ListAsync(session.Context, lines, new())).Rows.Select(row => row.Key).OrderBy(int.Parse));
        Assert.Equal(product.Tags.Select(t => t.Name).Order(), (await session.Engine.ListAsync(session.Context, tags, new())).Rows.Select(row => row.Title).Order());
        await Assert.ThrowsAsync<KalvatoException>(() => session.Engine.OpenAsync(session.Context, "orders", "999999", "Lines"));
    }

    [Theory, MemberData(nameof(Sources))]
    public async Task Options_find_records_by_name(Source source)
    {
        await using var session = await OpenAsync(source);
        var orders = (await session.ViewAsync("orders")).Resource;
        var customer = orders.Entity.FindNavigation("Customer")!;

        var found = await session.Engine.OptionsAsync(session.Context, orders, customer, "zanele");
        var named = await session.Engine.OptionsAsync(session.Context, orders, customer, null, [found[0].Value]);

        Assert.All(found, option => Assert.Contains("Zanele", option.Label));
        Assert.Equal(found[0], Assert.Single(named));
    }

    [Theory, MemberData(nameof(Sources))]
    public async Task Search_covers_every_resource_and_respects_every_rule(Source source)
    {
        await using var session = await OpenAsync(source);
        var found = await session.Engine.SearchAsync(session.Context, "amara");
        var customers = found.Groups.Single(group => group.Resource == "customers");
        Assert.True(found.IsComplete);
        Assert.All(customers.Hits, hit => Assert.StartsWith("Amara", hit.Title));
        Assert.Contains("amara", customers.Hits[0].Detail);
        Assert.Contains((await session.Engine.SearchAsync(session.Context, "SO-1001")).Groups, group => group.Resource == "orders" && group.Hits[0].Title == "SO-1001");
        Assert.Empty((await session.Engine.SearchAsync(session.Context, "  ")).Groups);

        // The scope of a resource hides records here too.
        var db = session.Services.GetRequiredService<ShopDb>();
        var foreign = await db.Customers.FirstAsync(c => c.Country == "Germany", TestContext.Current.CancellationToken);
        Assert.Contains((await session.Engine.SearchAsync(session.Context, foreign.Email)).Groups, group => group.Resource == "customers");
        Assert.DoesNotContain((await session.Engine.SearchAsync(session.As("Local"), foreign.Email)).Groups, group => group.Resource == "customers");

        // A table that takes too long is left out, and the answer says so.
        session.Engine.SearchTime = TimeSpan.Zero;
        Assert.False((await session.Engine.SearchAsync(session.Context, "amara")).IsComplete);
        Assert.Contains(await session.Engine.CommandsAsync(session.Context), command => command is { Resource: "customers", Name: null });
    }

    [Theory, MemberData(nameof(Sources))]
    public async Task Panel_without_resources_shows_every_table(Source source)
    {
        await using var session = await Session.OpenAsync(databases, source, _ => { });

        var names = session.Engine.Panel.Resources.Select(resource => resource.Name).Order().ToList();

        Assert.Equal(["categories", "customers", "order-lines", "orders", "products", "supplier-contacts", "suppliers", "tags"], names);
        foreach (var name in names)
        {
            var list = await session.ListAsync(name, new() { PageSize = 3, Search = "e" });
            var view = await session.ViewAsync(name);
            await session.Engine.DescribeAsync(session.Context, view);
            var any = (await session.ListAsync(name, new() { PageSize = 1 })).Rows[0];
            var record = await session.Engine.GetAsync(session.Context, view, any.Key);
            Assert.NotEmpty(record.Values);
            Assert.True(list.Rows.Count <= 3);
            foreach (var relation in view.Resource.Relations)
            {
                await session.Engine.ListAsync(session.Context, await session.Engine.OpenAsync(session.Context, name, any.Key, relation.Name), new());
            }
        }
    }

    [Theory, MemberData(nameof(Sources))]
    public async Task Totals_can_be_grouped_by_value_and_month(Source source)
    {
        await using var session = await OpenAsync(source);
        var orders = (await session.ViewAsync("orders")).Resource;
        var db = session.Services.GetRequiredService<ShopDb>();
        var expected = (await db.Orders.Select(o => new { o.PlacedAt, o.Total }).ToListAsync(TestContext.Current.CancellationToken))
            .GroupBy(o => new DateOnly(o.PlacedAt.Year, o.PlacedAt.Month, 1)).ToDictionary(g => g.Key, g => (g.Count(), g.Sum(o => o.Total)));

        var months = await orders.Provider.RunAsync(session.Services, false, data => data.AggregateAsync(
            new EntityQuery(orders.Entity), [new("PlacedAt", DateUnit.Month)], [new(AggregateFunction.Count), new(AggregateFunction.Sum, "Total")], TestContext.Current.CancellationToken), TestContext.Current.CancellationToken);
        var countries = await orders.Provider.RunAsync(session.Services, false, data => data.AggregateAsync(
            new EntityQuery(orders.Entity), [new("Customer.Country"), new("Status")], [new(AggregateFunction.Average, "Total")], TestContext.Current.CancellationToken), TestContext.Current.CancellationToken);

        Assert.Equal(expected, months.ToDictionary(row => (DateOnly)row[0]!, row => ((int)row[1]!, (decimal)row[2]!)));
        Assert.Contains(countries, row => row[0] is null);
        Assert.Contains(countries, row => row[0] is "Japan" && Equals(row[1]?.ToString(), "Delivered"));
    }
}
