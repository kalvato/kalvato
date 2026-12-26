<p align="center">
    <img src="assets/readme/banner.png" alt="Kalvato: admin panels in plain C#" width="100%">
</p>

<p align="center">
    <a href="https://www.nuget.org/packages/Kalvato"><img alt="NuGet version" src="https://img.shields.io/nuget/v/Kalvato?style=for-the-badge&logo=nuget&label=NuGet&color=5A2BCC"></a>
    <a href="https://github.com/kalvato/kalvato/actions/workflows/ci.yml"><img alt="Tests" src="https://img.shields.io/github/actions/workflow/status/kalvato/kalvato/ci.yml?branch=main&style=for-the-badge&logo=github&label=Tests"></a>
    <a href="https://dotnet.microsoft.com"><img alt=".NET 8 and newer" src="https://img.shields.io/badge/.NET-8%2B-512BD4?style=for-the-badge&logo=dotnet"></a>
    <a href="LICENSE"><img alt="MIT license" src="https://img.shields.io/badge/License-MIT-3B25AD?style=for-the-badge"></a>
    <a href="https://sitejar.app/badge/f6a9198b47dfc2b464f3b7a884f93def7c89f4491af8c2ab"><picture><source media="(prefers-color-scheme: dark)" srcset="https://api.sitejar.app/v1/badge/f6a9198b47dfc2b464f3b7a884f93def7c89f4491af8c2ab.svg?theme=dark&size=compact"><img alt="Sitejar score of kalvato.com" src="https://api.sitejar.app/v1/badge/f6a9198b47dfc2b464f3b7a884f93def7c89f4491af8c2ab.svg?theme=light&size=compact" height="28"></picture></a>
</p>

**Kalvato is an open-source framework for admin panels and business apps on ASP.NET Core.**

Describe your records in C#, and Kalvato gives you the lists, forms, dashboards and rules around them. It works inside the app that you already have, with EF Core or without it, on PostgreSQL, SQL Server, MySQL, MariaDB, Oracle, SQLite and MongoDB. None of this needs JavaScript, and there is no code to copy.

**[Try the live demo](https://demo.kalvato.com)** (no sign-up, you get your own shop to play with) or read more on **[kalvato.com](https://kalvato.com)**.

- **Lists**: search, filter, sort and group records, and show them as a table, cards, a board, a calendar or a tree.
- **Forms**: more than twenty kinds of fields, with sections, tabs, steps, repeating rows and rules that depend on each other.
- **Dashboards**: numbers with goals, charts, heat maps and tables, each with the rights of the person who looks.
- **Actions**: buttons for one record or many, with a question or a form before they run.
- **History**: who changed what and when, and a way back to every earlier version.
- **Import and export**: CSV and Excel, with the same checks as the form.
- **Sign-in and users**: your own sign-in, or ready pages with two-step sign-in, invitations and roles.
- **Tenants**: one line keeps companies in a shared database apart.
- **Questions**: people ask in plain language, and the language model of your choice never sees the records.
- **Agents**: tools for agents over the Model Context Protocol, limited to the rights of a real user.
- **Databases**: PostgreSQL, SQL Server, MySQL, MariaDB, Oracle, SQLite and MongoDB, and also Supabase, CockroachDB, YugabyteDB and TiDB. The tests run on real servers of each.
- **Languages**: sixteen of them, including right-to-left layouts.

<a href="https://kalvato.com/guide/video"><img src="https://kalvato.com/video/step-by-step-play.jpg" alt="Watch the step by step video: from an empty folder to a working panel" width="100%"></a>

[Guide](docs/guide.md) • [NuGet](https://www.nuget.org/packages/Kalvato) • [Sample shop](samples/Kalvato.Sample.Shop) • [Discussions](https://github.com/kalvato/kalvato/discussions)

<picture>
    <source media="(prefers-color-scheme: dark)" srcset="assets/readme/orders-dark.webp">
    <img src="assets/readme/orders.webp" alt="A list of orders with tabs, filters and totals" width="100%">
</picture>

<table>
    <tr>
        <td width="50%"><img src="assets/readme/board.webp" alt="Orders on a board, one column for each status"></td>
        <td width="50%"><img src="assets/readme/form.webp" alt="A form for an order with repeating rows"></td>
    </tr>
    <tr>
        <td><img src="assets/readme/calendar.webp" alt="Orders in a calendar"></td>
        <td><img src="assets/readme/ar.webp" alt="The same list in Arabic, from right to left"></td>
    </tr>
</table>

## A panel in a few lines

```
dotnet add package Kalvato
```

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

No EF Core? Use `panel.AddSql(_ => new NpgsqlConnection(connection))`. Kalvato then reads the tables from the database itself. For MongoDB, add the package `Kalvato.MongoDB` and use `panel.AddMongoDB(...)`. The guide lists [every database](docs/guide.md#databases) and what is different about each.

The [guide](docs/guide.md) covers everything else.

## A panel without a project

Look at your own database first. The command line tool reads its tables and opens a panel that only your computer can reach, and that changes nothing until you add `--write`:

```
dotnet tool install -g Kalvato.Cli
export KALVATO_CONNECTION="Host=localhost;Database=shop;Username=me;Password=..."
dotnet kalvato serve
```

## Packages

| Package | What it is for |
| --- | --- |
| [Kalvato](https://www.nuget.org/packages/Kalvato) | The panel, with EF Core and SQL |
| [Kalvato.MongoDB](https://www.nuget.org/packages/Kalvato.MongoDB) | Panels on MongoDB |
| [Kalvato.Identity](https://www.nuget.org/packages/Kalvato.Identity) | Sign-in pages, users and roles |
| [Kalvato.Ask](https://www.nuget.org/packages/Kalvato.Ask) | Questions in plain language |
| [Kalvato.Mcp](https://www.nuget.org/packages/Kalvato.Mcp) | Tools for agents |
| [Kalvato.Testing](https://www.nuget.org/packages/Kalvato.Testing) | Tests without a browser |
| [Kalvato.Cli](https://www.nuget.org/packages/Kalvato.Cli) | A panel on any database, and code from its tables |

Kalvato is young. Until version 1.0, the API can still change.

## Contributing

Reports, ideas and pull requests are welcome. [CONTRIBUTING.md](CONTRIBUTING.md) explains how to build Kalvato and run its tests.

## Need help?

- Something is broken: [open an issue](https://github.com/kalvato/kalvato/issues/new/choose).
- A question or an idea: [start a discussion](https://github.com/kalvato/kalvato/discussions).
- A security problem: please read the [security policy](SECURITY.md) first, and do not open a public issue.

## License

Kalvato is free to use under the [MIT license](LICENSE), also in commercial work.
