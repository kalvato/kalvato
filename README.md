# Kalvato

An open-source admin panel and business-app framework for ASP.NET Core.

Kalvato is in early development. There is no public release yet, and the API will change.

## A panel in a few lines

```csharp
builder.Services.AddKalvato(panel => panel
    .AddEntityFramework<ShopDb>()
    .AddResource<OrderResource>());

app.MapKalvato("/admin").RequireAuthorization("Admins");
```

A resource describes one entity. Anything you leave out gets a sensible default.

```csharp
public sealed class OrderResource : Resource<Order>
{
    public override void Configure(ResourceBuilder<Order> r)
    {
        r.Menu("Sales").Icon("shopping-cart");
        r.Table(t => t
            .Column(o => o.Number).Searchable().Sortable()
            .Column(o => o.Customer.Name).Searchable()
            .Column(o => o.Status).Badge()
            .Column(o => o.Total).Money("USD").Total()
            .Filter(o => o.Status)
            .DefaultSort(o => o.PlacedAt, descending: true));

        r.Form(f => f
            .Field(o => o.Number).Unique()
            .Field(o => o.Customer).Select(canCreate: true)
            .Field(o => o.PaidAt).VisibleWhen(o => o.Get(x => x.Status) == OrderStatus.Paid)
            .Repeater(o => o.Lines, line => line.Field(l => l.Product).Field(l => l.Quantity)));

        r.Action("Mark as paid", a => a.Icon("credit-card").When(_ => o => o.Status == OrderStatus.Pending).Run(async run =>
        {
            foreach (var order in run.Records)
            {
                await order.UpdateAsync(o => o.Set(x => x.Status, OrderStatus.Paid));
            }
        }));
    }
}
```

Forms check your data annotations and database limits, on the server and in the browser. When two people change the same field, the second one sees both values and picks. Uploads go to a folder or to any S3-compatible storage. All rules are plain C#, and every request checks them again.

No EF Core? Use `panel.AddSql(_ => new NpgsqlConnection(connection))`. Kalvato then reads the tables from the database itself. It works with PostgreSQL and SQL Server.

## Build from source

You need the .NET 11 SDK and Node.js 22.12 or newer. To run the tests on every supported version, you also need the ASP.NET Core runtimes for .NET 8, 9 and 10.

```
cd ui
npm ci
npm run build
cd ..
dotnet build
dotnet test
```

The database tests need PostgreSQL and SQL Server. Put the connection strings in `KALVATO_TEST_POSTGRES` and `KALVATO_TEST_SQLSERVER`. Tests for a database without a connection string are skipped. The tests create and delete their own databases, called `kalvato_test_net8` and so on.

The browser tests need a running sample. `KALVATO_BROWSER` names an installed browser, such as `msedge` or `chrome`:

```
cd ui
KALVATO_BROWSER=chrome npm run e2e
```

Start a database for the sample with `docker compose up -d`. Then start the sample and open http://localhost:5080/admin:

```
dotnet run --project samples/Kalvato.Sample.Shop
```

## License

MIT
