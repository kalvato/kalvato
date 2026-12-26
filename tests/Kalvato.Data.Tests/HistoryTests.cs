using System.Text.Json;
using Kalvato.Engine;
using Kalvato.History;
using Kalvato.Resources;
using Kalvato.Sample.Shop.Data;
using Kalvato.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Kalvato.Data.Tests;

/// <summary>What is recorded, who can read it, and what can come back.</summary>
public sealed class HistoryTests(Databases databases)
{
    public static readonly TheoryData<Source> Sources = Server.Sources();

    private static CancellationToken Stop => TestContext.Current.CancellationToken;

    [Theory, MemberData(nameof(Sources))]
    public async Task Every_change_is_kept_and_an_earlier_version_comes_back(Source source)
    {
        await using var session = await OpenAsync(source);
        var view = await session.ViewAsync("customers");
        var email = Unique() + "@example.com";
        var key = await SaveAsync(session, view, null, new { Name = "Ada", Email = email, CreditLimit = "100" });
        await SaveAsync(session, view, key, new { Name = "Ada Byron", Country = "Norway", CreditLimit = "250.50" });
        await SaveAsync(session, view, key, new { Name = "Ada Lovelace" });

        var history = await session.Engine.HistoryAsync(session.Context, view, key);
        Assert.Equal([HistoryKind.Updated, HistoryKind.Updated, HistoryKind.Created], history.Entries.Select(entry => entry.Kind));
        Assert.All(history.Entries, entry => Assert.Equal((Origin.Panel, "Test user", key), (entry.Origin, entry.User, entry.Key)));
        Assert.Equal([false, true, true], history.Entries.Select(entry => entry.CanRestore));
        Assert.Equal(["Name"], history.Entries[0].Fields.Select(field => field.Name));
        Assert.Equal(("Ada Byron", "Ada Lovelace"), Sides(history.Entries[0], "Name"));
        var (before, now) = Sides(history.Entries[1], "CreditLimit");
        Assert.Equal((100m, 250.50m), (decimal.Parse((string)before!, System.Globalization.CultureInfo.InvariantCulture), decimal.Parse((string)now!, System.Globalization.CultureInfo.InvariantCulture)));

        var back = await session.Engine.RestoreVersionAsync(session.Context, view, key, history.Entries[2].Id, history.Entries[0].Id);
        var values = (await session.Engine.GetAsync(session.Context, view, key)).Values;
        Assert.Empty(back.Left);
        Assert.Equal(("Ada", null, 100m), (values["Name"], values["Country"], decimal.Parse((string)values["CreditLimit"]!, System.Globalization.CultureInfo.InvariantCulture)));

        // Coming back is a change of its own, and what the user saw before is out of date now.
        var after = await session.Engine.HistoryAsync(session.Context, view, key);
        Assert.Equal((4, HistoryKind.Restored), (after.Entries.Count, after.Entries[0].Kind));
        var late = await FailAsync(() => session.Engine.RestoreVersionAsync(session.Context, view, key, history.Entries[1].Id, history.Entries[0].Id));
        Assert.Equal(FailureReason.Conflict, late.Reason);
        await FailAsync(() => session.Engine.RestoreVersionAsync(session.Context, view, "1", history.Entries[1].Id, null));
    }

    [Theory, MemberData(nameof(Sources))]
    public async Task Order_comes_back_with_its_lines(Source source)
    {
        await using var session = await OpenAsync(source);
        var view = await session.ViewAsync("orders");
        var products = (await session.ListAsync("products", new() { PageSize = 3 })).Rows;
        var number = Unique();
        var key = await SaveAsync(session, view, null, new
        {
            Number = number,
            Customer = "3",
            PlacedAt = "2001-03-01T10:00:00Z",
            Total = "25",
            Lines = new object[]
            {
                new { values = new { Product = products[0].Key, Quantity = 2, UnitPrice = "10.50" } },
                new { values = new { Product = products[1].Key, Quantity = 1, UnitPrice = "4" } },
            },
        });
        var first = await LinesAsync();
        await SaveAsync(session, view, key, new
        {
            Total = "50",
            Lines = new object[]
            {
                new { key = first[0].Key, values = new { Quantity = 5 } },
                new { values = new { Product = products[2].Key, Quantity = 7, UnitPrice = "1.25" } },
            },
        });

        var history = await session.Engine.HistoryAsync(session.Context, view, key);
        Assert.Equal(2, history.Entries.Count);
        Assert.Equal([HistoryKind.Created, HistoryKind.Updated, HistoryKind.Removed], history.Entries[0].Items.Select(item => item.Kind).Order());
        Assert.Contains(history.Entries[0].Items.SelectMany(item => item.Fields), field => field.Label == "Product" && Equals(field.New, products[2].Values["Name"]));

        await session.Engine.RestoreVersionAsync(session.Context, view, key, history.Entries[1].Id, null);
        Assert.Equal(first.Select(line => (line.Product, line.Quantity, line.Price)).Order(), (await LinesAsync()).Select(line => (line.Product, line.Quantity, line.Price)).Order());

        // The whole order goes, with every line, and comes back under the same key.
        var before = await LinesAsync();
        await session.Engine.ChangeAsync(session.Context, view, Ability.Delete, new() { Keys = [key] });
        await FailAsync(() => session.Engine.HistoryAsync(session.Context, view, key));
        var removed = (await session.Engine.ListHistoryAsync(session.Context, view, new(Kind: HistoryKind.Removed))).Entries.First(entry => entry.Key == key);
        Assert.Equal((number, true), (removed.Title, removed.CanRestore));
        var back = await session.Engine.RestoreRemovedAsync(session.Context, view, removed.Id);
        Assert.Equal(key, back.Key);
        Assert.Equal(before, await LinesAsync());
        Assert.Equal(HistoryKind.Restored, (await session.Engine.HistoryAsync(session.Context, view, key)).Entries[0].Kind);
        Assert.Equal(FailureReason.Conflict, (await FailAsync(() => session.Engine.RestoreRemovedAsync(session.Context, view, removed.Id))).Reason);

        async Task<List<(string Key, Guid Product, int Quantity, decimal Price)>> LinesAsync()
        {
            var id = int.Parse(key, System.Globalization.CultureInfo.InvariantCulture);
            var lines = await session.Services.GetRequiredService<ShopDb>().OrderLines.AsNoTracking().Where(line => line.OrderId == id).OrderBy(line => line.Id).ToListAsync(Stop);
            return lines.ConvertAll(line => (line.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), line.ProductId, line.Quantity, line.UnitPrice));
        }
    }

    [Theory, MemberData(nameof(Sources))]
    public async Task Rows_inside_a_record_keep_their_rules_when_an_earlier_version_comes_back(Source source)
    {
        await using var session = await Session.OpenAsync(databases, source, panel => panel.AddResource<PlainOrders>().AddResource<PricedLines>().AddResource<Products>(), "PriceEditor");
        var view = await session.ViewAsync("orders");
        var products = await session.Services.GetRequiredService<ShopDb>().Products.AsNoTracking().OrderBy(p => p.Sku).Take(2).ToListAsync(Stop);
        var key = await SaveAsync(session, view, null, new
        {
            Number = Unique(),
            Customer = "3",
            PlacedAt = "2001-04-01T10:00:00Z",
            Total = "25",
            Lines = new object[]
            {
                new { values = new { Product = products[0].Id, Quantity = 2, UnitPrice = "10.50" } },
                new { values = new { Product = products[1].Id, Quantity = 1, UnitPrice = "4" } },
            },
        });
        var id = int.Parse(key, System.Globalization.CultureInfo.InvariantCulture);
        var first = (await LinesAsync())[0].Id.ToString(System.Globalization.CultureInfo.InvariantCulture);
        await SaveAsync(session, view, key, new { Lines = new object[] { new { key = first, values = new { Quantity = 5, UnitPrice = "99" } } } });

        // This user may change lines, but not their prices. The second line cannot come back without its price, so it stays away.
        var clerk = session.As("Clerk");
        var history = await session.Engine.HistoryAsync(clerk, view, key);
        var result = await session.Engine.RestoreVersionAsync(clerk, view, key, history.Entries[1].Id, null);
        var line = Assert.Single(await LinesAsync());
        Assert.Equal((2, 99m), (line.Quantity, line.UnitPrice));
        Assert.Contains("Unit price", result.Left);

        async Task<List<OrderLine>> LinesAsync() =>
            await session.Services.GetRequiredService<ShopDb>().OrderLines.AsNoTracking().Where(line => line.OrderId == id).OrderBy(line => line.Id).ToListAsync(Stop);
    }

    [Theory, MemberData(nameof(Sources))]
    public async Task Links_come_back_and_a_missing_record_is_explained(Source source)
    {
        await using var session = await OpenAsync(source);
        var products = await session.ViewAsync("products");
        var categories = await session.ViewAsync("categories");
        var category = await SaveAsync(session, categories, null, new { Name = "Short lived" });
        var key = await SaveAsync(session, products, null, new { Name = "Lamp", Sku = Unique()[..12], Price = "5", Stock = 1, Category = category, Tags = new[] { "1", "2" } });
        await SaveAsync(session, products, key, new { Tags = new[] { "2", "3" } });
        var history = await session.Engine.HistoryAsync(session.Context, products, key);
        await session.Engine.RestoreVersionAsync(session.Context, products, key, history.Entries[1].Id, null);
        Assert.Equal(["1", "2"], await TagsAsync());

        await session.Engine.ChangeAsync(session.Context, products, Ability.Delete, new() { Keys = [key] });
        await session.Engine.ChangeAsync(session.Context, categories, Ability.Delete, new() { Keys = [category] });
        var product = (await session.Engine.ListHistoryAsync(session.Context, products, new())).Entries.First(entry => entry.Key == key);
        Assert.Contains("Category", (await FailAsync(() => session.Engine.RestoreRemovedAsync(session.Context, products, product.Id))).Message);

        var gone = (await session.Engine.ListHistoryAsync(session.Context, categories, new())).Entries.First(entry => entry.Key == category);
        await session.Engine.RestoreRemovedAsync(session.Context, categories, gone.Id);
        await session.Engine.RestoreRemovedAsync(session.Context, products, product.Id);
        Assert.Equal(["1", "2"], await TagsAsync());

        async Task<IEnumerable<string>> TagsAsync() =>
            ((IEnumerable<object?>)(await session.Engine.FormAsync(session.Context, products, new() { Key = key })).Values["Tags"]!).Cast<string>().Order();
    }

    [Theory, MemberData(nameof(Sources))]
    public async Task Nobody_reads_or_restores_more_than_they_may(Source source)
    {
        await using var session = await OpenAsync(source);
        var view = await session.ViewAsync("customers");
        var key = await SaveAsync(session, view, null, new { Name = "Bo", Email = Unique() + "@example.com", Country = "Norway", CreditLimit = "100" });
        await SaveAsync(session, view, key, new { CreditLimit = "900" });
        await SaveAsync(session, view, key, new { CreditLimit = "950", Name = "Bo B" });
        var all = await session.Engine.HistoryAsync(session.Context, view, key);

        // Without the right to see the limit, a change of only the limit is not there at all.
        var clerk = session.As("Restorer");
        var seen = await session.Engine.HistoryAsync(clerk, await session.ViewAsync("customers", clerk), key);
        Assert.Equal((3, 2), (all.Entries.Count, seen.Entries.Count));
        Assert.DoesNotContain("CreditLimit", JsonSerializer.Serialize(seen));
        var back = await session.Engine.RestoreVersionAsync(clerk, await session.ViewAsync("customers", clerk), key, all.Entries[2].Id, null);
        Assert.Equal(["Credit limit"], back.Left);
        var values = (await session.Engine.GetAsync(session.Context, view, key)).Values;
        Assert.Equal(("Bo", 950m), (values["Name"], decimal.Parse((string)values["CreditLimit"]!, System.Globalization.CultureInfo.InvariantCulture)));

        // Rules of the resource also hold for records that are gone.
        var reader = session.As("Reader");
        Assert.All((await session.Engine.HistoryAsync(reader, await session.ViewAsync("customers", reader), key)).Entries, entry => Assert.False(entry.CanRestore));
        await FailAsync(async () => await session.Engine.RestoreVersionAsync(reader, await session.ViewAsync("customers", reader), key, all.Entries[2].Id, null));
        await session.Engine.ChangeAsync(session.Context, view, Ability.Delete, new() { Keys = [key] });
        var removed = (await session.Engine.ListHistoryAsync(session.Context, view, new(Kind: HistoryKind.Removed))).Entries.First(entry => entry.Key == key);
        var local = session.As("Local", "Restorer", "Editor");
        var localView = await session.ViewAsync("customers", local);
        Assert.DoesNotContain((await session.Engine.ListHistoryAsync(local, localView, new())).Entries, entry => entry.Key == key);
        await FailAsync(() => session.Engine.RestoreRemovedAsync(local, localView, removed.Id));
        var outsider = session.As("NoHistory");
        await FailAsync(async () => await session.Engine.ListHistoryAsync(outsider, await session.ViewAsync("customers", outsider), new()));
    }

    [Theory, MemberData(nameof(Sources))]
    public async Task Another_panel_only_tells_what_its_own_pages_show(Source source)
    {
        await using var office = await Session.OpenPanelAsync(databases, source, "office", panel => panel.AddResource<AllOfProduct>());
        await using var shop = await Session.OpenPanelAsync(databases, source, "shop", panel => panel.AddResource<PublicProduct>());
        var view = await office.ViewAsync("products");
        var sku = Unique()[..12];
        var key = await SaveAsync(office, view, null, new { Name = "Lamp", Sku = sku, Price = "5", CostPrice = "111.11", Stock = 7, Category = "3", Photo = "photos/lamp.png", IsPublished = true });
        await SaveAsync(office, view, key, new { CostPrice = "222.22" });
        await SaveAsync(office, view, key, new { Price = "6", Stock = 8 });
        await SaveAsync(office, view, key, new { CostPrice = "333.33" });

        // The office sees everything, under its own name for the record.
        var all = await office.Engine.HistoryAsync(office.Context, view, key);
        Assert.Equal((4, sku), (all.Entries.Count, all.Entries[0].Title));
        Assert.Equal(("222.22", "333.33"), Sides(all.Entries[0], "CostPrice"));

        // Whoever only reads the shop sees the values of its table and its view.
        var products = await shop.ViewAsync("products");
        var read = await shop.Engine.HistoryAsync(shop.Context, products, key);
        var listed = (await shop.Engine.ListHistoryAsync(shop.Context, products, new())).Entries.Where(entry => entry.Key == key).ToList();
        Assert.Equal<string[]>([["Price"], ["Name", "Photo", "Price"]], read.Entries.Select(entry => entry.Fields.Select(field => field.Name).Order().ToArray()));
        Assert.Equal(JsonSerializer.Serialize(read.Entries.Select(entry => entry.Fields)), JsonSerializer.Serialize(listed.Select(entry => entry.Fields)));
        Assert.All(read.Entries.Concat(listed), entry => Assert.Equal("Lamp", entry.Title));

        // Whoever may change the record also sees what is on the form, as long as that form opens.
        var editor = shop.As("Editor");
        var seen = await shop.Engine.HistoryAsync(editor, products, key);
        Assert.Equal(["Price", "Stock"], seen.Entries[0].Fields.Select(field => field.Name).Order());
        Assert.DoesNotContain("CostPrice", JsonSerializer.Serialize(seen));
        Assert.DoesNotContain(sku, JsonSerializer.Serialize(seen));
        Assert.Equal([false, true], seen.Entries.Select(entry => entry.CanRestore));

        // A hidden change is newer than what the editor saw. It is no reason to refuse, and it stays as it is.
        var back = await shop.Engine.RestoreVersionAsync(editor, products, key, seen.Entries[1].Id, seen.Entries[0].Id);
        Assert.Empty(back.Left);
        var stored = await office.Services.GetRequiredService<ShopDb>().Products.AsNoTracking().SingleAsync(product => product.Sku == sku, Stop);
        Assert.Equal((5m, 7, 333.33m), (stored.Price, stored.Stock, stored.CostPrice));

        await SaveAsync(office, view, key, new { IsPublished = false });
        Assert.DoesNotContain("Stock", JsonSerializer.Serialize(await shop.Engine.HistoryAsync(editor, products, key)));
        Assert.DoesNotContain((await shop.Engine.ListHistoryAsync(editor, products, new())).Entries.Where(entry => entry.Key == key), entry => entry.Fields.Any(field => field.Name == "Stock"));

        // A removed record keeps the same silence, and still comes back whole.
        await office.Engine.ChangeAsync(office.Context, view, Ability.Delete, new() { Keys = [key] });
        var gone = (await shop.Engine.ListHistoryAsync(editor, products, new(Kind: HistoryKind.Removed))).Entries.First(entry => entry.Key == key);
        Assert.Equal("Lamp", gone.Title);
        Assert.Equal(["Name", "Photo", "Price"], gone.Fields.Select(field => field.Name).Order());
        await shop.Engine.RestoreRemovedAsync(editor, products, gone.Id);
        Assert.Equal(333.33m, (await office.Services.GetRequiredService<ShopDb>().Products.AsNoTracking().SingleAsync(product => product.Sku == sku, Stop)).CostPrice);
    }

    [Theory, MemberData(nameof(Sources))]
    public async Task A_file_opens_from_every_page_that_shows_it(Source source)
    {
        await using var office = await Session.OpenPanelAsync(databases, source, "office", panel => panel.AddResource<AllOfProduct>());
        await using var shop = await Session.OpenPanelAsync(databases, source, "shop", panel => panel.AddResource<PublicProduct>());
        await using var form = await Session.OpenPanelAsync(databases, source, "form", panel => panel.AddResource<UploadedProduct>());
        var key = await SaveAsync(office, await office.ViewAsync("products"), null, new { Name = "Lamp", Sku = Unique()[..12], Price = "5", Stock = 1, Category = "3", Photo = "photos/lamp.png" });

        // The form of the shop has no field for the photo, but its view shows it.
        Assert.Equal("photos/lamp.png", await shop.Engine.FileAsync(shop.Context, await shop.ViewAsync("products"), key, "Photo"));
        await FailAsync(async () => await shop.Engine.FileAsync(shop.Context, await shop.ViewAsync("products"), key, "Sku"));
        await FailAsync(async () => await shop.Engine.FileAsync(shop.Context, await shop.ViewAsync("products"), key, "Name"));

        // Here only the form shows it, so the file is for whoever can open that form.
        var editor = form.As("Editor");
        Assert.Equal("photos/lamp.png", await form.Engine.FileAsync(editor, await form.ViewAsync("products"), key, "Photo"));
        await FailAsync(async () => await form.Engine.FileAsync(form.Context, await form.ViewAsync("products"), key, "Photo"));
    }

    [Fact]
    public async Task A_cancelled_first_request_does_not_close_the_tables()
    {
        var store = new PanelStore(new PanelBuilder("test"));
        using var request = new CancellationTokenSource();
        var provider = new BusyProvider(request);
        await using var services = new ServiceCollection().BuildServiceProvider();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.PrepareAsync(provider, services, request.Token));
        await store.PrepareAsync(provider, services, Stop);

        // The second request looks at the tables, and then creates them.
        Assert.Equal(3, provider.Runs);

        // A real problem is remembered, so that not every request waits for it.
        var broken = new PanelStore(new PanelBuilder("test"));
        var closed = new BusyProvider(null);
        await Assert.ThrowsAsync<KalvatoConfigurationException>(() => broken.PrepareAsync(closed, services, Stop));
        await Assert.ThrowsAsync<KalvatoConfigurationException>(() => broken.PrepareAsync(closed, services, Stop));
        Assert.Equal(1, closed.Runs);
    }

    /// <summary>A database that fails the first time, the way SQL Server reports a cancelled statement.</summary>
    private sealed class BusyProvider(CancellationTokenSource? request) : IDataProvider
    {
        public int Runs { get; private set; }

        public Task<DataModel> GetModelAsync(IServiceProvider services, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<T> RunAsync<T>(IServiceProvider services, bool transaction, Func<IDataSession, Task<T>> work, CancellationToken cancellationToken)
        {
            request?.Cancel();
            return ++Runs == 1 ? throw new StatementException() : Task.FromResult(default(T)!);
        }

        private sealed class StatementException() : System.Data.Common.DbException("Operation cancelled by user.");
    }

    [Theory, MemberData(nameof(Sources))]
    public async Task A_change_that_fails_leaves_no_trace_and_hidden_values_are_not_kept(Source source)
    {
        await using var session = await OpenAsync(source);
        var view = await session.ViewAsync("customers");
        var email = Unique() + "@example.com";
        await FailAsync(() => SaveAsync(session, view, null, new { Name = "Refused", Email = email }));
        Assert.Empty(await RowsAsync(email));

        var key = await SaveAsync(session, view, null, new { Name = "Cy", Email = email, BirthDate = "1990-05-06" });
        await SaveAsync(session, view, key, new { BirthDate = "1991-07-08" });
        var history = await session.Engine.HistoryAsync(session.Context, view, key);
        Assert.Equal((true, null, null), (history.Entries[0].Fields.Single().IsHidden, history.Entries[0].Fields.Single().Old, history.Entries[0].Fields.Single().New));
        Assert.DoesNotContain(await RowsAsync(email), row => row.Contains("1990-05-06", StringComparison.Ordinal));
        Assert.Equal(["Birth date"], (await session.Engine.RestoreVersionAsync(session.Context, view, key, history.Entries[1].Id, null)).Left);

        // Tags are set up without a history.
        var tags = await session.ViewAsync("tags");
        var tag = await SaveAsync(session, tags, null, new { Name = Unique() });
        await FailAsync(() => session.Engine.HistoryAsync(session.Context, tags, tag));

        Task<List<string>> RowsAsync(string text) => session.Engine.Store.RunAsync(session.Services, false, store => store.ListAsync(
            "select data from kalvato.history where data like @p0", row => row.Text("data"), $"%{text}%"), Stop);
    }

    [Theory, MemberData(nameof(Sources))]
    public async Task Old_entries_are_removed_when_the_app_asks_for_it(Source source)
    {
        string key;
        await using (var session = await OpenAsync(source))
        {
            key = await SaveAsync(session, await session.ViewAsync("customers"), null, new { Name = "Di", Email = Unique() + "@example.com" });
            await session.Engine.Store.RunAsync(session.Services, false, store => store.ExecuteAsync(
                "update kalvato.history set created_at = @p0 where entity = 'customers' and record_key = @p1", DateTime.UtcNow.AddDays(-40), key), Stop);
        }

        await using var next = await OpenAsync(source, panel => panel.Storage.KeepHistory = TimeSpan.FromDays(30));
        var view = await next.ViewAsync("customers");
        await SaveAsync(next, view, key, new { Name = "Di Di" });
        Assert.Equal([HistoryKind.Updated], (await next.Engine.HistoryAsync(next.Context, view, key)).Entries.Select(entry => entry.Kind));
    }

    public static readonly TheoryData<Source> EfSources = Server.Sources(onlyEf: true);

    [Theory, MemberData(nameof(EfSources))]
    public async Task Changes_of_the_host_app_are_recorded_when_it_asks_for_it(Source source)
    {
        await using var session = await OpenAsync(source);
        await using var db = OpenRecorded(session);
        var (customers, orders, products) = (await session.ViewAsync("customers"), await session.ViewAsync("orders"), await session.ViewAsync("products"));
        var tags = await db.Tags.OrderBy(tag => tag.Id).Take(2).ToListAsync(Stop);

        // Adding, changing and linking, with and without async.
        var customer = new Customer { Name = "Eve", Email = Unique() + "@example.com", CreatedAt = DateTime.UtcNow };
        var product = new Product { Name = "Vase", Sku = Unique()[..12], Price = 3, CategoryId = 3, Tags = [tags[0]] };
        db.AddRange(customer, product);
        await db.SaveChangesAsync(Stop);
        customer.Country = "Italy";
        customer.BirthDate = new DateOnly(1970, 1, 2);
        product.Tags.Add(tags[1]);
        db.SaveChanges();

        var key = customer.Id.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var history = (await session.Engine.HistoryAsync(session.Context, customers, key)).Entries;
        Assert.Equal([(HistoryKind.Updated, Origin.System), (HistoryKind.Created, Origin.System)], history.Select(entry => (entry.Kind, entry.Origin)));
        Assert.Equal(("", "Italy"), Sides(history[0], "Country"));
        Assert.True(history[0].Fields.Single(field => field.Name == "BirthDate").IsHidden);
        var links = (await session.Engine.HistoryAsync(session.Context, products, product.Id.ToString())).Entries;
        Assert.Equal([1, 1], links.Select(entry => ((List<object?>)entry.Fields.Single(field => field.Name == "Tags").New!).Count));

        // A removed record comes back with everything that went with it, also when EF had loaded those records.
        var order = new Order { Number = Unique(), CustomerId = 3, PlacedAt = new DateTime(2001, 1, 1, 0, 0, 0, DateTimeKind.Utc), Lines = [new() { ProductId = product.Id, Quantity = 2, UnitPrice = 3 }] };
        db.Add(order);
        await db.SaveChangesAsync(Stop);
        db.Remove(order);
        await db.SaveChangesAsync(Stop);
        var removed = (await session.Engine.ListHistoryAsync(session.Context, orders, new(Origin: Origin.System))).Entries[0];
        Assert.Equal((HistoryKind.Removed, order.Number), (removed.Kind, removed.Title));
        await session.Engine.RestoreRemovedAsync(session.Context, orders, removed.Id);
        Assert.Equal(1, await db.OrderLines.CountAsync(line => line.OrderId == order.Id, Stop));

        // A save that fails, or a transaction that is rolled back, leaves nothing behind.
        var email = Unique() + "@example.com";
        db.ChangeTracker.Clear();
        db.Add(new Customer { Name = "Twice", Email = customer.Email });
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync(Stop));
        db.ChangeTracker.Clear();
        Assert.Null(db.Database.CurrentTransaction);
        await using (await db.Database.BeginTransactionAsync(Stop))
        {
            db.Add(new Customer { Name = "Gone", Email = email });
            await db.SaveChangesAsync(Stop);
        }

        Assert.Equal(0, await session.Engine.Store.RunAsync(session.Services, false, async store => (await store.ListAsync(
            "select data from kalvato.history where data like @p0", row => row.Text("data"), $"%{email}%")).Count, Stop));
    }

    [Theory, MemberData(nameof(EfSources))]
    public async Task A_change_in_the_panel_is_recorded_once(Source source)
    {
        await using var plain = await OpenAsync(source);
        await using var db = OpenRecorded(plain);
        var services = new ServiceCollection().AddSingleton(db).AddSingleton(plain.Services.GetRequiredService<IPolicyEvaluator>()).BuildServiceProvider();
        await using (services)
        {
            var context = new KalvatoContext(plain.Context.User, services, Stop);
            var view = await plain.Engine.OpenAsync(context, "customers");
            var key = await plain.Engine.SaveAsync(context, view, null, new()
            {
                Values = new Dictionary<string, JsonElement>
                {
                    ["Name"] = JsonSerializer.SerializeToElement("Fay"),
                    ["Email"] = JsonSerializer.SerializeToElement(Unique() + "@example.com"),
                }
            });
            Assert.Equal([Origin.Panel], (await plain.Engine.HistoryAsync(context, view, key)).Entries.Select(entry => entry.Origin));
        }
    }

    private static ShopDb OpenRecorded(Session session)
    {
        var options = new DbContextOptionsBuilder<ShopDb>(session.Services.GetRequiredService<DbContextOptions<ShopDb>>());
        options.UseKalvatoHistory(new HostServices(session));
        return new ShopDb(options.Options);
    }

    /// <summary>The services of an app that has a panel.</summary>
    private sealed class HostServices(Session session) : IServiceProvider
    {
        public object? GetService(Type serviceType) => serviceType == typeof(IPanelSource) ? new PanelSource(session) : session.Services.GetService(serviceType);
    }

    private sealed class PanelSource(Session session) : IPanelSource
    {
        public System.Security.Claims.ClaimsPrincipal? User => session.Context.User;

        public ValueTask<PanelEngine> FindAsync(string panel, CancellationToken cancellationToken) => new(session.Engine);
    }

    private Task<Session> OpenAsync(Source source, Action<PanelBuilder>? more = null) => Session.OpenAsync(databases, source, panel =>
    {
        panel.AddResource<PlainOrders>().AddResource<Customers>().AddResource<Products>().AddResource<Categories>().AddResource<Tags>();
        more?.Invoke(panel);
    }, "Editor", "Restorer");

    private static (object? Old, object? New) Sides(HistoryEntry entry, string name)
    {
        var field = entry.Fields.Single(field => field.Name == name);
        return (field.Old?.ToString(), field.New?.ToString());
    }

    private static string Unique() => Guid.NewGuid().ToString("N")[..16];

    private static Task<string> SaveAsync(Session session, ResourceView view, string? key, object values) => session.Engine.SaveAsync(
        session.Context, view, key, new() { Values = JsonSerializer.SerializeToElement(values).EnumerateObject().ToDictionary(item => item.Name, item => item.Value) });

    private static Task<KalvatoException> FailAsync(Func<Task> run) => Assert.ThrowsAsync<KalvatoException>(run);

    private sealed class PlainOrders : Resource<Order>
    {
        public override string? Name => "orders";

        public override void Configure(ResourceBuilder<Order> r)
        {
            r.Title(o => o.Number);
            r.Form(f => f.Field(o => o.Number).Field(o => o.Customer).Field(o => o.PlacedAt).Field(o => o.Total)
                .Repeater(o => o.Lines, line => line.Field(l => l.Product).Field(l => l.Quantity).Field(l => l.UnitPrice)));
        }
    }

    private sealed class AllOfProduct : Resource<Product>
    {
        public override string? Name => "products";

        public override void Configure(ResourceBuilder<Product> r) => r.Title(p => p.Sku);
    }

    private sealed class PublicProduct : Resource<Product>
    {
        public override string? Name => "products";

        public override void Configure(ResourceBuilder<Product> r)
        {
            r.Title(p => p.Name);
            r.Policy(Ability.Update, "Editor");
            r.AllowWhen(Ability.Update, _ => p => p.IsPublished);
            r.Table(t => t.Column(p => p.Name).Column(p => p.Price));
            r.View(v => v.Entry(p => p.Name).Entry(p => p.Photo, e => e.Image()));
            r.Form(f => f.Field(p => p.Name).Field(p => p.Stock));
        }
    }

    private sealed class UploadedProduct : Resource<Product>
    {
        public override string? Name => "products";

        public override void Configure(ResourceBuilder<Product> r)
        {
            r.Policy(Ability.Update, "Editor");
            r.Table(t => t.Column(p => p.Name));
            r.View(v => v.Entry(p => p.Name));
            r.Form(f => f.Field(p => p.Name).Field(p => p.Photo).Image());
        }
    }

    private sealed class PricedLines : Resource<OrderLine>
    {
        public override void Configure(ResourceBuilder<OrderLine> r) => r.RestrictEdit(l => l.UnitPrice, "PriceEditor");
    }

    private sealed class Customers : Resource<Customer>
    {
        public override void Configure(ResourceBuilder<Customer> r)
        {
            r.Restrict(c => c.CreditLimit, "Editor");
            r.Policy(Ability.Restore, "Restorer");
            r.Allow(Ability.History, ctx => !ctx.User.IsInRole("NoHistory"));
            r.Scope(ctx => ctx.User.IsInRole("Local") ? c => c.Country == "South Africa" : c => true);
            r.HideFromHistory(c => c.BirthDate);
            r.AfterSave(change => change.Get(c => c.Name) == "Refused" ? throw change.Refuse("No.") : Task.CompletedTask);
        }
    }

    private sealed class Products : Resource<Product>
    {
        public override void Configure(ResourceBuilder<Product> r) =>
            r.Form(f => f.Field(p => p.Name).Field(p => p.Sku).Field(p => p.Price).Field(p => p.Stock).Field(p => p.Category).Field(p => p.Tags));
    }

    private sealed class Categories : Resource<Category>
    {
        public override void Configure(ResourceBuilder<Category> r) => r.Form(f => f.Field(c => c.Name).Field(c => c.Parent));
    }

    private sealed class Tags : Resource<Tag>
    {
        public override void Configure(ResourceBuilder<Tag> r) => r.NoHistory();
    }
}
