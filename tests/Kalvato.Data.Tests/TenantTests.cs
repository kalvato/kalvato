using System.Text;
using System.Text.Json;
using Kalvato.Dashboards;
using Kalvato.Data;
using Kalvato.Engine;
using Kalvato.Resources;
using Kalvato.Sample.Shop.Data;
using Kalvato.Storage;
using Kalvato.Tenants;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Kalvato.Data.Tests;

/// <summary>Customers stand for tenants here: their orders are their own, and the products belong to everybody.</summary>
public class TenantTests(Databases databases)
{
    public static readonly TheoryData<Source> Sources = Server.Sources();

    private static CancellationToken Stop => TestContext.Current.CancellationToken;

    private sealed class TenantOrders : Resource<Order>
    {
        public override void Configure(ResourceBuilder<Order> r)
        {
            r.Title(o => o.Number);
            r.Table(t => t.Column(o => o.Number).Searchable().Column(o => o.Total).Total().Column(o => o.Lines.Count).Filter(o => o.Status));
            r.Form(f => f.Field(o => o.Number).Field(o => o.Customer).Field(o => o.Status).Field(o => o.PlacedAt).Field(o => o.Total));
            r.Relation(o => o.Lines);
        }
    }

    private sealed class Lines : Resource<OrderLine>
    {
        public override void Configure(ResourceBuilder<OrderLine> r)
        {
            r.Table(t => t.Column(l => l.Quantity).Column(l => l.Product.Name).Filter(l => l.Order));
            r.Form(f => f.Field(l => l.Order).Field(l => l.Product).Field(l => l.Quantity).Field(l => l.UnitPrice));
        }
    }

    private sealed class Sales : Dashboard
    {
        public override void Configure(DashboardBuilder d) => d.Number<Order>("Orders", w => { });
    }

    private Task<Session> OpenAsync(Source source, Action<PanelBuilder>? more = null, Action<TenantOptions<Customer>>? tenants = null) => Session.OpenAsync(databases, source, panel =>
    {
        panel.AddResource<TenantOrders>().AddResource<Lines>().AddResource<Customers>().AddResource<Products>().AddDashboard<Sales>()
            .UseTenants<Customer>(ctx => c => c.Id <= 2, tenants ?? (t => t.Share<Product>().Share<Category>().Share<Tag>()));
        more?.Invoke(panel);
    });

    /// <summary>Two customers with orders, and an order of each.</summary>
    private static async Task<(Order Mine, Order Theirs)> PrepareAsync(Session session)
    {
        var db = await session.ShopAsync();
        foreach (var customer in new[] { 1, 2 })
        {
            var product = await db.Products.OrderBy(p => p.Id).FirstAsync(Stop);
            db.Orders.Add(new Order { Number = $"T{customer}-{Guid.NewGuid():N}"[..20], CustomerId = customer, PlacedAt = new DateTime(2001, 1, 1, 0, 0, 0, DateTimeKind.Utc), Total = 5, Lines = [new() { ProductId = product.Id, Quantity = 1, UnitPrice = 5 }] });
        }

        await db.SaveChangesAsync(Stop);
        await Session.StoreAsync(db);
        db.ChangeTracker.Clear();
        return (await Newest(1), await Newest(2));

        Task<Order> Newest(int customer) => db.Orders.AsNoTracking().Include(o => o.Lines).Where(o => o.CustomerId == customer).OrderByDescending(o => o.Id).FirstAsync(Stop);
    }

    [Theory, MemberData(nameof(Sources))]
    public async Task Everything_that_is_read_belongs_to_the_tenant(Source source)
    {
        await using var session = await OpenAsync(source);
        var (mine, theirs) = await PrepareAsync(session);
        await session.Engine.EnterAsync(session.Context, "1");
        var db = await session.ShopAsync();
        var numbers = await db.Orders.Where(o => o.CustomerId == 1).Select(o => o.Number).ToListAsync(Stop);
        var orders = await session.ViewAsync("orders");

        // Lists, totals, search and single records.
        var list = await session.ListAsync("orders", new() { PageSize = 200 });
        Assert.Equal(numbers.Order(), list.Rows.Select(row => (string)row.Values["Number"]!).Order());
        Assert.Empty((await session.ListAsync("orders", new() { Search = theirs.Number })).Rows);
        await Assert.ThrowsAsync<KalvatoException>(() => session.Engine.GetAsync(session.Context, orders, theirs.Id.ToString()));

        // Rows that reach their tenant through another row, and linked records of a record.
        var lines = await session.ListAsync("order-lines", new() { PageSize = 200 });
        Assert.Equal(await db.OrderLines.CountAsync(l => l.Order.CustomerId == 1, Stop), lines.Total.Value);
        await Assert.ThrowsAsync<KalvatoException>(() => session.Engine.OpenAsync(session.Context, "orders", theirs.Id.ToString(), "Lines"));

        // Choices, the tenant itself, numbers on a dashboard and files.
        var lineResource = session.Engine.Panel.Find("order-lines")!;
        var link = lineResource.Entity.FindNavigation("Order")!;
        Assert.Empty(await session.Engine.OptionsAsync(session.Context, lineResource, link, theirs.Number));
        Assert.Single(await session.Engine.OptionsAsync(session.Context, lineResource, link, mine.Number));
        Assert.Empty(await session.Engine.OptionsAsync(session.Context, lineResource, link, null, [theirs.Id.ToString()]));
        Assert.Single((await session.ListAsync("customers")).Rows);
        Assert.NotEmpty((await session.ListAsync("products")).Rows);
        var dashboard = await session.Engine.DashboardAsync(session.Context, "sales");
        var number = JsonSerializer.SerializeToElement(await session.Engine.WidgetAsync(session.Context, "sales", dashboard.Widgets[0].Name, new()));
        Assert.Equal(numbers.Count, int.Parse(number.GetProperty("Value").ToString()));

        // Questions, and the questions that people keep.
        var answer = await session.Engine.AnswerAsync(session.Context, new() { Resource = "orders", Show = AnswerKind.Number });
        Assert.Equal(numbers.Count, int.Parse(((NumberResult)answer.Data).Value!.ToString()!, System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(lines.Total.Value, (await session.Engine.AnswerAsync(session.Context, new() { Resource = "order-lines" })).Total!.Value);
        var saved = await session.Engine.SaveQuestionAsync(session.Context, new("Tenant " + source, new() { Resource = "orders" }, null, false));
        var other = session.As();
        await session.Engine.EnterAsync(other, "2");
        Assert.DoesNotContain(await session.Engine.SavedQuestionsAsync(other), item => item.Id == saved.Id);
        await Assert.ThrowsAsync<KalvatoException>(() => session.Engine.RemoveQuestionAsync(other, saved.Id));
        await session.Engine.RemoveQuestionAsync(session.Context, saved.Id);

        using var file = new MemoryStream();
        Assert.Equal(numbers.Count, await session.Engine.ExportAsync(session.Context, orders, new() { Columns = ["Number"] }, file));
        Assert.DoesNotContain(theirs.Number, Encoding.UTF8.GetString(file.ToArray()));
    }

    [Theory, MemberData(nameof(Sources))]
    public async Task History_and_search_stay_inside_the_tenant(Source source)
    {
        await using var session = await OpenAsync(source);
        var (mine, theirs) = await PrepareAsync(session);
        var other = session.As();
        await session.Engine.EnterAsync(session.Context, "1");
        await session.Engine.EnterAsync(other, "2");
        var orders = await session.ViewAsync("orders");
        var theirOrders = await session.ViewAsync("orders", other);
        var theirKey = theirs.Id.ToString();
        await session.Engine.SaveAsync(other, theirOrders, theirKey, new() { Values = new Dictionary<string, JsonElement> { ["Total"] = JsonSerializer.SerializeToElement("6") } });

        // A record that is there, then the same record after it was removed.
        await Assert.ThrowsAsync<KalvatoException>(() => session.Engine.HistoryAsync(session.Context, orders, theirKey));
        Assert.DoesNotContain((await session.Engine.ListHistoryAsync(session.Context, orders, new())).Entries, entry => entry.Key == theirKey);
        Assert.Empty((await session.Engine.SearchAsync(session.Context, theirs.Number)).Groups);
        Assert.NotEmpty((await session.Engine.SearchAsync(session.Context, mine.Number)).Groups);
        await session.Engine.ChangeAsync(other, theirOrders, Ability.Delete, new() { Keys = [theirKey] });
        var removed = (await session.Engine.ListHistoryAsync(other, theirOrders, new())).Entries.First(entry => entry.Key == theirKey);
        Assert.DoesNotContain((await session.Engine.ListHistoryAsync(session.Context, orders, new())).Entries, entry => entry.Key == theirKey);
        await Assert.ThrowsAsync<KalvatoException>(() => session.Engine.RestoreRemovedAsync(session.Context, orders, removed.Id));
        Assert.Equal(theirKey, (await session.Engine.RestoreRemovedAsync(other, theirOrders, removed.Id)).Key);
    }

    [Theory, MemberData(nameof(Sources))]
    public async Task Everything_that_is_written_belongs_to_the_tenant(Source source)
    {
        await using var session = await OpenAsync(source);
        var (mine, theirs) = await PrepareAsync(session);
        await session.Engine.EnterAsync(session.Context, "1");
        var db = await session.ShopAsync();
        var (orders, lines) = (await session.ViewAsync("orders"), await session.ViewAsync("order-lines"));

        // The tenant is filled in. Nobody can send another one.
        var form = await session.Engine.FormAsync(session.Context, orders, new());
        Assert.DoesNotContain("Customer", JsonSerializer.Serialize(form));
        var number = Guid.NewGuid().ToString("N")[..12];
        var key = await SaveAsync(orders, null, new { Number = number, Status = "Pending", PlacedAt = "2001-01-01T10:00:00Z", Total = "7" });
        await SaveAsync(orders, key, new { Total = "8" });
        await Assert.ThrowsAsync<KalvatoException>(() => SaveAsync(orders, key, new { Customer = "2" }));
        await Assert.ThrowsAsync<KalvatoException>(() => SaveAsync(orders, null, new { Number = number + "x", Customer = "2", Status = "Pending", PlacedAt = "2001-01-01T10:00:00Z", Total = "7" }));
        var saved = await (await session.ShopAsync()).Orders.AsNoTracking().SingleAsync(o => o.Number == number, Stop);
        Assert.Equal((1, 8m), (saved.CustomerId, saved.Total));

        // Records of another tenant cannot be changed, deleted or linked.
        await Assert.ThrowsAsync<KalvatoException>(() => SaveAsync(orders, theirs.Id.ToString(), new { Total = "1" }));
        await Assert.ThrowsAsync<KalvatoException>(() => session.Engine.ChangeAsync(session.Context, orders, Ability.Delete, new() { Keys = [theirs.Id.ToString()] }));
        var product = mine.Lines[0].ProductId;
        await Assert.ThrowsAsync<KalvatoException>(() => SaveAsync(lines, null, new { Order = theirs.Id.ToString(), Product = product.ToString(), Quantity = 1, UnitPrice = "1" }));
        await Assert.ThrowsAsync<KalvatoException>(() => SaveAsync(lines, mine.Lines[0].Id.ToString(), new { Order = theirs.Id.ToString() }));
        await SaveAsync(lines, null, new { Order = mine.Id.ToString(), Product = product.ToString(), Quantity = 1, UnitPrice = "1" });
        Assert.Equal(5, (await (await session.ShopAsync()).Orders.AsNoTracking().SingleAsync(o => o.Id == theirs.Id, Stop)).Total);

        // An import cannot reach another tenant either.
        var content = Encoding.UTF8.GetBytes($"Order,Product,Quantity,Unit price\n{theirs.Number},{product},1,1\n{mine.Number},{product},1,1\n");
        var plan = await session.Engine.PlanImportAsync(session.Context, lines, content);
        using var problems = new MemoryStream();
        Assert.Equal(new(1, 1), await session.Engine.ImportAsync(session.Context, lines, new() { Mapping = plan.Mapping }, content, problems));
        Assert.DoesNotContain((await session.Engine.PlanImportAsync(session.Context, orders, content)).Fields, field => field.Name == "Customer");

        // Tenants are not added or removed from inside one.
        await Assert.ThrowsAsync<KalvatoException>(async () => await session.Engine.ChangeAsync(session.Context, await session.ViewAsync("customers"), Ability.Delete, new() { Keys = ["1"] }));

        Task<string> SaveAsync(ResourceView view, string? id, object values) => session.Engine.SaveAsync(
            session.Context, view, id, new SaveRequest { Values = JsonSerializer.SerializeToElement(values).EnumerateObject().ToDictionary(item => item.Name, item => item.Value) });
    }

    [Theory, MemberData(nameof(Sources))]
    public async Task Nothing_opens_without_a_tenant_of_the_user(Source source)
    {
        await using var session = await OpenAsync(source);

        Assert.Equal(["1", "2"], (await session.Engine.TenantsAsync(session.Context)).Select(tenant => tenant.Key).Order());
        Assert.Empty(await session.Engine.ResourcesAsync(session.Context));
        await Assert.ThrowsAsync<KalvatoException>(() => session.ViewAsync("orders"));
        await Assert.ThrowsAsync<KalvatoException>(() => session.ViewAsync("products"));

        await session.Engine.EnterAsync(session.Context, "2");
        Assert.NotEmpty((await session.ListAsync("orders")).Rows);

        // A failed switch does not leave the user in the tenant from before.
        await Assert.ThrowsAsync<KalvatoException>(() => session.Engine.EnterAsync(session.Context, "3"));
        Assert.Null(session.Context.TenantKey);
        await Assert.ThrowsAsync<KalvatoException>(() => session.Engine.EnterAsync(session.Context, "x"));
        await Assert.ThrowsAsync<KalvatoException>(() => session.ViewAsync("orders"));
    }

    [Fact]
    public async Task Setup_stops_when_the_owner_of_a_table_is_not_clear()
    {
        var missing = await Assert.ThrowsAsync<KalvatoConfigurationException>(() => OpenAsync(Source.PostgresEf, tenants: _ => { }));
        Assert.Contains("Share<Product>()", missing.Message);

        // Order lines of a shared product come from every tenant.
        var mixed = await Assert.ThrowsAsync<KalvatoConfigurationException>(() => OpenAsync(
            Source.PostgresEf, tenants: t => t.Share<Product>().Share<Category>().Share<Tag>().Share<Order>()));
        Assert.Contains("mixes", mixed.Message);

        var wrong = await Assert.ThrowsAsync<KalvatoConfigurationException>(() => OpenAsync(Source.PostgresEf, tenants: t => t.Share<Product>().Owner<Order>(o => o.Number)));
        Assert.Contains("does not lead to", wrong.Message);

        await using var byValue = await OpenAsync(Source.PostgresEf, tenants: t => t.Share<Product>().Share<Category>().Share<Tag>().Owner<Order>(o => o.CustomerId));
        await byValue.Engine.EnterAsync(byValue.Context, "1");
        Assert.NotEmpty((await byValue.ListAsync("orders")).Rows);
    }
}
