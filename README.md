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
    }
}
```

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

Start a database for the sample with `docker compose up -d`. Then start the sample and open http://localhost:5080/admin:

```
dotnet run --project samples/Kalvato.Sample.Shop
```

## License

MIT
