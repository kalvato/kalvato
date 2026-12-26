![Kalvato: admin panels in plain C#](https://raw.githubusercontent.com/kalvato/kalvato/main/assets/readme/banner.png)

# Kalvato

**An open-source framework for admin panels and business apps on ASP.NET Core.**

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
- **Languages**: sixteen of them, including right-to-left layouts.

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

No EF Core? Use `panel.AddSql(_ => new NpgsqlConnection(connection))`. Kalvato then reads the tables from the database itself.

It works with PostgreSQL, SQL Server, MySQL, MariaDB, Oracle and SQLite, and with MongoDB through the package `Kalvato.MongoDB`. The guide lists [every database](https://github.com/kalvato/kalvato/blob/main/docs/guide.md#databases) and what is different about each.

[Website](https://kalvato.com) | [Guide](https://github.com/kalvato/kalvato/blob/main/docs/guide.md) | [Source](https://github.com/kalvato/kalvato) | [Report a problem](https://github.com/kalvato/kalvato/issues)

Kalvato is young. Until version 1.0, the API can still change. It is free to use under the MIT license.
