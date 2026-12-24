using System.Text;
using Kalvato.Engine;
using Kalvato.Resources;
using Kalvato.Sample.Shop.Data;
using Kalvato.Transfer;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Kalvato.Data.Tests;

public sealed class Categories : Resource<Category>
{
    public override void Configure(ResourceBuilder<Category> r) => r.Icon("folder");
}

public sealed class ClosedTags : Resource<Tag>
{
    public override void Configure(ResourceBuilder<Tag> r)
    {
        r.Policy(Ability.Create, "Managers");
        r.Policy(Ability.Export, "Managers");
    }
}

public class TransferTests(Databases databases)
{
    public static readonly TheoryData<Source> Sources = [.. Enum.GetValues<Source>()];

    private Task<Session> OpenAsync(Source source, params string[] roles) => Session.OpenAsync(databases, source, panel => panel.AddResource<Orders>().AddResource<Customers>().AddResource<Products>().AddResource<Categories>(), roles);

    private static async Task<List<string>> ExportAsync(Session session, string name, ExportRequest request, KalvatoContext? context = null)
    {
        using var file = new MemoryStream();
        var count = await session.Engine.ExportAsync(context ?? session.Context, await session.ViewAsync(name, context), request, file);
        var lines = Encoding.UTF8.GetString(file.ToArray()).TrimStart('\uFEFF').Split("\r\n", StringSplitOptions.RemoveEmptyEntries).ToList();
        Assert.Equal(count, lines.Count - 1);
        return lines;
    }

    private static async Task<(ImportResult Result, string Problems)> ImportAsync(Session session, string name, string csv, ImportRequest? request = null, KalvatoContext? context = null)
    {
        context ??= session.Context;
        var view = await session.ViewAsync(name, context);
        var content = Encoding.UTF8.GetBytes(csv);
        var plan = await session.Engine.PlanImportAsync(context, view, content);
        using var problems = new MemoryStream();
        request ??= new();
        var result = await session.Engine.ImportAsync(context, view, request.Mapping.Count > 0 ? request : request with { Mapping = plan.Mapping }, content, problems);
        return (result, Encoding.UTF8.GetString(problems.ToArray()));
    }

    [Theory, MemberData(nameof(Sources))]
    public async Task Export_follows_the_list_and_its_rules(Source source)
    {
        await using var session = await OpenAsync(source);
        var list = new ListRequest { Filters = new Dictionary<string, System.Text.Json.JsonElement> { ["Status"] = System.Text.Json.JsonSerializer.SerializeToElement("Paid") } };
        var expected = (await session.ListAsync("orders", list with { PageSize = 200 })).Rows;

        var orders = await ExportAsync(session, "orders", new() { List = list, Columns = ["Number", "Customer.Name", "Status"] });
        var two = await ExportAsync(session, "orders", new() { Keys = [expected[0].Key, expected[1].Key], Columns = ["Number"] });
        var all = await ExportAsync(session, "customers", new());
        var local = await ExportAsync(session, "customers", new(), session.As("Local"));

        Assert.Equal("Number,Customer,Status", orders[0]);
        Assert.Equal(expected.Select(row => $"{row.Values["Number"]},{row.Values["Customer.Name"]},Paid"), orders.Skip(1));
        Assert.Equal(3, two.Count);
        Assert.DoesNotContain("Credit", all[0]);
        Assert.InRange(local.Count, 2, all.Count - 1);
        await Assert.ThrowsAsync<KalvatoException>(() => ExportAsync(session, "customers", new() { Columns = ["CreditLimit"] }));
    }

    [Theory, MemberData(nameof(Sources))]
    public async Task Values_from_other_code_are_loaded_for_many_rows_at_once(Source source)
    {
        var sizes = new List<int>();
        await using var session = await Session.OpenAsync(databases, source, panel => panel.AddResource(new LoadedOrders(sizes)));
        var list = await session.ListAsync("orders", new ListRequest { PageSize = 25 });
        Assert.All(list.Rows, row => Assert.Equal("Order " + row.Key, row.Values["Looked up"]));
        Assert.Equal([list.Rows.Count], sizes);
        var one = await session.Engine.GetAsync(session.Context, await session.ViewAsync("orders"), list.Rows[0].Key);
        Assert.Equal("Order " + one.Key, one.Values["Looked up"]);

        // The file has more rows than one step, and the code uses the same database while the rows are still coming.
        sizes.Clear();
        var lines = await ExportAsync(session, "orders", new() { Columns = ["Id", "Looked up"] });
        Assert.All(lines.Skip(1), line => Assert.Equal("Order " + line.Split(',')[0], line.Split(',')[1]));
        Assert.Equal(lines.Count - 1, sizes.Sum());
        Assert.True(sizes.Count > 1 && sizes.Max() == 100);
    }

    private sealed class LoadedOrders(List<int> sizes) : Resource<Order>
    {
        public override void Configure(ResourceBuilder<Order> r) => r.Table(t => t.Column(o => o.Id).Loaded("Looked up", async (context, rows) =>
        {
            sizes.Add(rows.Count);
            var keys = rows.Select(row => row.Get<int>("Id")).ToList();
            var found = await context.Get<ShopDb>().Orders.IgnoreQueryFilters().Where(o => keys.Contains(o.Id)).Select(o => o.Id).ToListAsync(context.CancellationToken);
            return [.. keys.Select(key => found.Contains(key) ? "Order " + key : null)];
        }, o => o.Id));
    }

    [Theory, MemberData(nameof(Sources))]
    public async Task Import_saves_good_rows_and_explains_the_others(Source source)
    {
        await using var session = await OpenAsync(source);
        var id = Guid.NewGuid().ToString("N")[..8];
        var categories = session.Services.GetRequiredService<ShopDb>().Categories;
        var category = await categories.OrderBy(c => c.Id).Select(c => c.Name).FirstAsync(TestContext.Current.CancellationToken);

        var (result, problems) = await ImportAsync(session, "products", $"""
            Name;SKU;Price;Stock;Category
            Good chair;{id}-1;"1,250.50";4;{category}

            No price;{id}-2;cheap;4;{category}
            No such category;{id}-3;5;4;Nowhere
            Same code;{id}-1;5;4;{category}
            ;{id}-4;5;4;{category}
            """);

        Assert.Equal(new ImportResult(1, 4), result);
        Assert.Contains("Price: Enter a number.", problems);
        Assert.Contains("Category: There is no 'Nowhere'.", problems);
        Assert.Contains("Another record already has this value.", problems);
        Assert.Contains("Name: This field is required.", problems);
        Assert.StartsWith("\uFEFFName,SKU,Price,Stock,Category,Problem", problems);
        var saved = await session.Services.GetRequiredService<ShopDb>().Products.AsNoTracking().SingleAsync(p => p.Sku == id + "-1", TestContext.Current.CancellationToken);
        Assert.Equal(("Good chair", 1250.50m, 4), (saved.Name, saved.Price, saved.Stock));
    }

    [Theory, MemberData(nameof(Sources))]
    public async Task Import_can_change_existing_records(Source source)
    {
        await using var session = await OpenAsync(source);
        var id = Guid.NewGuid().ToString("N")[..8];
        var category = await session.Services.GetRequiredService<ShopDb>().Categories.OrderBy(c => c.Id).Select(c => c.Id).FirstAsync(TestContext.Current.CancellationToken);
        await ImportAsync(session, "products", $"Name,Sku,Price,Stock,Category\nLamp,{id},10,1,{category}");

        // An empty cell keeps what is there.
        var (result, problems) = await ImportAsync(session, "products", $"Name,Sku,Price,Stock,Category\n,{id},12,,\nNew,{id}-n,3,1,{category}\n", new() { MatchBy = "Sku" });

        Assert.Equal((new ImportResult(2, 0), 1), (result, problems.Trim().Split('\n').Length));
        var lamp = await session.Services.GetRequiredService<ShopDb>().Products.AsNoTracking().SingleAsync(p => p.Sku == id, TestContext.Current.CancellationToken);
        Assert.Equal(("Lamp", 12m, 1), (lamp.Name, lamp.Price, lamp.Stock));
    }

    [Fact]
    public async Task Import_follows_the_rules_of_the_form()
    {
        await using var session = await OpenAsync(Source.PostgresEf);
        const string csv = "Name,Email,Credit limit\nEve,eve@example.com,900\n";
        var view = await session.ViewAsync("customers");

        var plan = await session.Engine.PlanImportAsync(session.Context, view, Encoding.UTF8.GetBytes(csv));
        Assert.DoesNotContain(plan.Fields, field => field.Name == "CreditLimit");
        Assert.Equal(["Name", "Email"], plan.Mapping.Keys);
        await Assert.ThrowsAsync<KalvatoException>(() => ImportAsync(session, "customers", csv, new() { Mapping = new Dictionary<string, int> { ["CreditLimit"] = 2 } }));
        await Assert.ThrowsAsync<KalvatoException>(() => session.Engine.PlanImportAsync(session.Context, view, "PK\u0003\u0004\0\0"u8.ToArray()));
        await Assert.ThrowsAsync<KalvatoException>(() => session.Engine.PlanImportAsync(session.Context, view, "Name,Email\n"u8.ToArray()));

        await using var closed = await Session.OpenAsync(databases, Source.PostgresEf, panel => panel.AddResource<ClosedTags>());
        var abilities = (await closed.Engine.DescribeAsync(closed.Context, await closed.ViewAsync("tags"))).Abilities;
        Assert.DoesNotContain("import", abilities);
        Assert.DoesNotContain("export", abilities);
        await Assert.ThrowsAsync<KalvatoException>(() => ExportAsync(closed, "tags", new()));
        await Assert.ThrowsAsync<KalvatoException>(() => ImportAsync(closed, "tags", "Name\nx"));
    }

    [Theory, MemberData(nameof(Sources))]
    public async Task Jobs_belong_to_their_user_and_can_be_stopped(Source source)
    {
        await using var session = await OpenAsync(source);
        var stop = TestContext.Current.CancellationToken;
        var job = await session.Engine.Jobs.AddAsync(session.Services, new Job { Title = "Export", UserId = "7" }, stop);

        Assert.True(await session.Engine.Jobs.UpdateAsync(session.Services, job with { State = JobState.Running, Done = 5, Total = 9 }, stop));
        var found = await session.Engine.Jobs.FindAsync(session.Services, job.Id, "7", stop);
        Assert.Equal((JobState.Running, 5, 9), (found!.State, found.Done, found.Total));
        Assert.Null(await session.Engine.Jobs.FindAsync(session.Services, job.Id, "8", stop));

        await session.Engine.Jobs.UpdateAsync(session.Services, job with { State = JobState.Cancelled }, stop);
        Assert.False(await session.Engine.Jobs.UpdateAsync(session.Services, job with { State = JobState.Done }, stop));
    }
}
