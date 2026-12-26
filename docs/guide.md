# Kalvato guide

- [A panel in a few lines](#a-panel-in-a-few-lines)
- [Databases](#databases)
- [Fields, columns and lists](#fields-columns-and-lists)
- [Dashboards](#dashboards)
- [Import and export](#import-and-export)
- [History and restore](#history-and-restore)
- [Comments, messages and settings](#comments-messages-and-settings)
- [Search and keyboard](#search-and-keyboard)
- [Large tables](#large-tables)
- [Live updates](#live-updates)
- [Agents](#agents)
- [Questions](#questions)
- [More panels and tenants](#more-panels-and-tenants)
- [Languages](#languages)
- [Sign-in](#sign-in)
- [Tests](#tests)
- [What Kalvato stores](#what-kalvato-stores)
- [A panel without a project](#a-panel-without-a-project)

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

## Databases

| Database | Tested with | With EF Core | Without EF Core |
| --- | --- | --- | --- |
| PostgreSQL | 17 | Npgsql.EntityFrameworkCore.PostgreSQL | `NpgsqlConnection` |
| SQL Server | 2022 | Microsoft.EntityFrameworkCore.SqlServer | `SqlConnection` |
| MySQL | 8.4 and 9 | Pomelo.EntityFrameworkCore.MySql, or Microting.EntityFrameworkCore.MySql from .NET 10 | `MySqlConnection` of MySqlConnector |
| MariaDB | 10.11 and 11.8 | The same as MySQL | `MySqlConnection` of MySqlConnector |
| Oracle | 21 and 23 | Oracle.EntityFrameworkCore | `OracleConnection` |
| SQLite | 3 | Microsoft.EntityFrameworkCore.Sqlite | `SqliteConnection` |
| MongoDB | 6 and 8 | | `Kalvato.MongoDB` |

Supabase, YugabyteDB and CockroachDB work like PostgreSQL, and TiDB works like MySQL. The same tests run on them. Services that run one of these databases for you, such as Neon, Amazon Aurora, Azure SQL or PlanetScale, should work the same way, but the tests do not run there.

With EF Core, nothing changes: `AddEntityFramework<ShopDb>()` uses the provider of your DbContext. Without it, give `AddSql` a connection:

```csharp
panel.AddSql(_ => new MySqlConnection(connection));
```

Kalvato then reads the tables, keys and links from the database itself.

### Good to know

- **Supabase**: the tables that Supabase keeps for itself, such as those in `auth` and `storage`, stay hidden. To see one of these schemas, name the schemas that you want: `AddSql(connect, o => o.Schemas.UnionWith(["public", "auth"]))`.
- **MySQL and MariaDB**: a table that Kalvato creates cannot be undone by the database when a later step fails. Kalvato goes on from the last finished step at the next start. Pomelo brings an old version of MySqlConnector with a [known problem](https://github.com/advisories/GHSA-473q-m89c-ghf8), so add a newer `MySqlConnector` to your project yourself.
- **Oracle**: an empty text and no text are the same there, and Kalvato treats them so. The user of the database needs the rights to create tables and sequences for the tables of Kalvato. The Oracle packages bring old versions of `System.Security.Cryptography.Pkcs`, `Microsoft.Bcl.Cryptography` and `System.Text.Json` with known problems, so add newer ones to your project yourself.
- **SQLite**: one change is saved at a time, and others wait for it. That suits small teams and tools on one computer.

### MongoDB

```
dotnet add package Kalvato.MongoDB
```

```csharp
panel.AddMongoDB(services => services.GetRequiredService<IMongoClient>().GetDatabase("shop"));
```

Kalvato reads the newest and oldest documents of each collection to learn its fields, together with your classes and the validation rules of the collection. A document inside a document, such as an address, becomes part of the form. A field such as `customerId`, or a list such as `tagIds`, becomes a link when there is a collection with that name. Say the rest yourself:

```csharp
panel.AddMongoDB(database, mongo => mongo
    .Collection<Order>("shop_orders")                                  // the class of a collection
    .Link("shop_orders", "buyer", "customers")                         // a link with another name
    .Link("order_lines", "orderId", "shop_orders", deletesTogether: true));
```

Lists, forms, dashboards, history, tenants, import, export and questions work as they do on a SQL database. These things are different, because MongoDB is not a relational database:

- It needs MongoDB 5.0 or later.
- Without a replica set, MongoDB has no transactions. Each document is then saved on its own, and Kalvato takes a change back itself when it is refused. When the app stops halfway, the first part of the change stays. Kalvato writes a warning in the log. MongoDB Atlas always has a replica set.
- MongoDB does not guard links. Kalvato refuses to delete a document while others point to it, but only for links that it knows, and only for changes made in the panel.
- Sorting and filtering by a value of a linked document has to read many documents, and is slow on large collections.
- `SourceQuery` and the `Connection` of an action or a hook need SQL. Use your own `IMongoDatabase` there, with the session from `change.GetMongoSession()` or `run.GetMongoSession()`, so that everything is saved together.
- A list of documents inside a document is shown, but cannot be changed in the form.
- An `_id` that is an ObjectId or a UUID is made for you. The form asks for any other `_id`, unless `NumberIds("orders")` lets Kalvato count.
- Times are kept in milliseconds.
- `generate` of the command line tool works with SQL databases only. `serve` opens MongoDB too.

## Fields, columns and lists

There are fields for text, numbers, money, dates, months, date ranges, choices, linked records, files, images, passwords, ratings, sliders, tags, rich text, Markdown, code, colors, key and value pairs, repeating rows and page blocks. A form can have sections, tabs, steps and columns, and fields can depend on each other.

A list can also be shown as cards, a board, a calendar or a tree, with tabs that count their records. Rows can be put in order by dragging:

```csharp
r.Table(t => t
    .Tab("Unpaid", _ => o => o.PaidAt == null)
    .Board(o => o.Status)
    .Calendar(o => o.PlacedAt));
```

The page "All elements" of the sample shop shows every field in one place.

## Dashboards

```csharp
public sealed class SalesDashboard : Dashboard
{
    public override void Configure(DashboardBuilder d) => d
        .Period(30)
        .Number<Order>("Revenue", w => w.Sum(o => o.Total).On(o => o.PlacedAt).Money("USD"))
        .Chart<Order>("Orders by status", w => w.On(o => o.PlacedAt).Series(o => o.Status).Bar())
        .Table<Order>("Newest orders");
}
```

A dashboard can hold numbers with goals, lines, areas, bars, pies, heat maps, tables, the newest records, recent changes and notes. Add it with `panel.AddDashboard<SalesDashboard>()`. Every number follows the rules of its resource, so two people can see different totals. A widget disappears for whoever may not see its values.

## Import and export

Every list can be saved as CSV or Excel, with the columns, filters and order on the screen, or only the picked records. A CSV file can be imported: match its columns to fields, choose whether existing records may change, and start. Each row goes through the same checks as the form. Rows that fail come back in a file that says what is wrong with each one.

Large files are handled in the background, and you can keep working. Close either one with a rule: `r.Policy(Ability.Export, "Managers")`. Finished files older than a day are deleted when the next import or export starts.

## History and restore

Every change made in the panel is recorded: who, when, and the old and new value of each field. The change and its history are saved in one transaction, so there is never one without the other. Open History on a record to go back to an earlier version, or on a list to bring back a deleted record with everything that was deleted with it. A restore follows the same rules as the form, and is a change of its own.

```csharp
r.Policy(Ability.Restore, "Managers");
r.HideFromHistory(c => c.PassportNumber);   // the history only says that it changed
r.NoHistory();                              // records nothing for this resource

panel.Storage.KeepHistory = TimeSpan.FromDays(365);
```

The history of a record tells only what its resource shows: the values of the table and the view, and those of the form for whoever can open it. Two panels can use one table, so a customer never reads about a value that only your own panel shows. A form field with `VisibleWhen` counts once the table or the view shows it too. Restoring an earlier version leaves the other values as they are. The name of whoever made a change is always there. Close the history with `r.Allow(Ability.History, _ => false)` where that is too much.

Passwords, tokens and files inside a table are never stored in the history. To also record what your own code saves with EF Core, add one call:

```csharp
services.AddDbContext<ShopDb>((services, options) => options.UseNpgsql(connection).UseKalvatoHistory(services));
```

This reads each changed record before and after the save, so leave it out where you save thousands of records at once. Together with `EnableRetryOnFailure`, start the transaction yourself inside the execution strategy.

What it cannot do:

- SQL statements, `ExecuteUpdate`, `ExecuteDelete` and triggers are not recorded.
- A record cannot come back while a record it needs is gone. The message says which one.
- Links that the database emptied (`ON DELETE SET NULL`) stay empty after a restore.
- A deleted record with more than 5,000 linked records cannot be restored.

## Comments, messages and settings

```csharp
r.Comments();                                        // people can write on the page of a record
panel.Storage.AnnouncePolicy = "Managers";           // who may send a message to everyone
panel.ShowBanner(new Banner("Closed on Friday"));    // a message at the top of every page

panel.AddSettings<ShopSettings>("Shop settings", s => s.Policy("Managers"));
```

A settings page is a form for a class of your own. The values that the class starts with count until somebody saves the page, and with tenants, every tenant has its own. Read them anywhere in your app:

```csharp
var settings = await kalvatoSettings.GetAsync<ShopSettings>();   // an IKalvatoSettings from the services
```

Your own code sends a message to one person or to everyone with `IKalvatoNotifier`.

## Search and keyboard

Ctrl+K, or Cmd+K on a Mac, finds records, pages and actions from anywhere. It looks at the name and the searchable columns of every resource that the user may open. A table that needs longer than a second is left out, and the result says so. `r.HideFromSearch()` leaves a resource out.

| Key | What it does |
| --- | --- |
| `/` | Search this list. Arrow down moves into the rows |
| Arrow up and down, Enter | Move through the rows and open one |
| `e` | Edit the record, or the row in focus |
| `n` | New record |
| `h` | History |
| Ctrl+S | Save the form |

The single keys can be turned off in the user menu.

## Large tables

Lists stay fast on large tables when the columns that people sort by have an index. With one million orders on an ordinary computer, a list sorted by an indexed column came back in 0.14 to 0.29 seconds, on PostgreSQL and SQL Server. Kalvato stops counting at 100,000 records and shows an estimate.

A search for text anywhere inside a column reads every row, which took between 0.6 and 7 seconds in the same test. For such a table, search only from the start of a text, and leave out columns of linked records:

```csharp
t.Column(o => o.Number).Searchable(fromStart: true)
```

SQL Server then uses the normal index of the column. PostgreSQL needs this one:

```sql
create extension if not exists pg_trgm;
create index on orders using gin (lower(number) gin_trgm_ops);   -- with EF Core
create index on orders using gin (number gin_trgm_ops);          -- without EF Core
```

The search then took less than 0.1 seconds.

## Live updates

An open list, record or dashboard shows new data on its own when somebody else changes something. A form that is being filled in stays as it is. Changes made on the same server show up at once, and changes from another server, or from your own code with `UseKalvatoHistory`, after about two seconds. The server only says which resources changed, and only names those that the user may open. A hidden browser tab is not connected.

This uses server-sent events, so a proxy in front of the app must not hold back responses of the type `text/event-stream`. `panel.LiveUpdates = false` turns it off.

## Agents

`Kalvato.Mcp` lets an AI agent work with a panel through the Model Context Protocol:

```csharp
builder.Services.AddKalvatoMcp();
app.MapKalvatoMcp("/admin/mcp");

r.AllowAgents(Ability.Create, Ability.Update);          // on a resource
r.Action("Mark as paid", a => a.AllowAgents().Run(...));
```

An agent always acts as a real user, with the roles and the tenant of that user. It can read what the user can read, and nothing else. It changes data only where you wrote `AllowAgents`, and deleting has to be named on its own. `r.HideFromAgents()` leaves a resource out.

People make a personal token in the panel, under Agents in the user menu. A token works for a limited time, only reads unless its owner says otherwise, and is stored as a hash. With `Kalvato.Identity`, tokens work right away. With another sign-in, register an `IKalvatoUserSource` that finds a user by id, or let agents send the tokens that your app already accepts: `AddKalvatoMcp(o => o.AuthenticationScheme = "Bearer")`. Every call is listed on the same page, and every change is marked as made by an agent in the history.

Please read this before you let agents write:

- Text inside your records can contain instructions aimed at the agent, for example in a customer message. Kalvato tells agents not to follow them, but it cannot make them obey. The rights of the user are the real limit, so give an agent a user with few rights.
- The question that an action asks a person before it runs is not asked to an agent.
- An agent that may update a record can also remove rows of a repeater in its form.
- A hidden resource can still show up by name where another resource links to it.

## Questions

`Kalvato.Ask` adds a page where people ask about the data and get a table, a number or a chart:

```csharp
builder.Services.AddSingleton<IChatClient>(...);        // your own language model, through Microsoft.Extensions.AI
builder.Services.AddKalvatoAsk(ask =>
{
    ask.Instructions = "A large order is one over 1,000.";
    ask.Examples.Add("Unpaid orders over 500 this month by country");
});
```

The model never writes SQL and never sees the answer. It turns the words into a description: which records, which conditions, which period, which chart. Kalvato checks that description against your resources and the rights of the user, and refuses it if anything does not fit. A question can only read. The page always shows what was understood, and people can change every part of it. They can save a question, share it, or put it on a dashboard. Whoever opens it gets an answer with their own rights.

What goes to the model is the question, the names and labels of fields that this user may see, the values of enums, and your instructions. Records stay in your database. If the model should know the names of your countries or categories, say so for each property: `r.ShareValues(c => c.Country)`. `r.HideFromQuestions()` leaves a resource out.

Kalvato comes without a model and without a key. If you register no `IChatClient`, nothing is sent anywhere, and the page works as a form. One person can ask the model 60 questions in an hour, which `ask.QuestionsPerHour` changes.

A model can misread a question, so look at the conditions next to the answer. The repository has [100 questions with their expected answers](https://github.com/kalvato/kalvato/blob/main/tests/Kalvato.Data.Tests/Questions/questions.json) to measure your own model with. Set `KALVATO_ASK_ENDPOINT`, `KALVATO_ASK_MODEL` and `KALVATO_ASK_KEY`, and run the test `A_real_model_understands_nine_of_ten_questions`.

## More panels and tenants

Call `AddKalvatoPanel("portal", ...)` and `MapKalvato("/portal", "portal")` to add another panel, for example one for customers.

When several companies share one database, one line keeps them apart:

```csharp
panel.UseTenants<Company>(
    ctx => c => c.Members.Any(m => m.UserId == ctx.UserId),
    t => t.Share<Country>());
```

Kalvato follows the foreign keys to find the company of each record. Lists, forms, choices, totals, imports and files then only hold records of the open company, and new records belong to it. The company is part of the address, and every request checks that the user belongs to it. If a table has no clear owner, the app does not start until you say what it is. Filters and actions that you write in C# yourself can still reach other records, so use `ctx.TenantKey` there.

## Languages

The panel speaks English. Spanish, German, French, Portuguese, Arabic, Persian, Dutch, Polish, Lithuanian, Ukrainian, Russian, Turkish, Hindi, Japanese and Simplified Chinese come with it:

```csharp
panel.AddLanguages("es", "fr");   // or AddLanguages() for all of them
panel.AddLanguage("es", "Español", "Languages/shop.es.json");
```

The second line adds a JSON file for your own labels, messages and choices, with the text from your code as the key. A file can also bring a whole new language. [translations/en.json](https://github.com/kalvato/kalvato/blob/main/translations/en.json) has every text to start from. In your own code, `Text.Get("Shipped to {city}", ("city", city))` does the same.

A plugin translates its labels with `panel.AddWords("es", words)`. Its words count only in languages that the app offers, and the words of the app win.

The browser of each person decides which language they see first, and they can change it in the menu below their name. Set `panel.DefaultLanguage` to start everyone in one language. Dates and numbers follow the language, and languages such as Persian, Arabic and Hebrew turn the whole layout around.

## Sign-in

A panel uses the sign-in that your app already has. If it has none, `Kalvato.Identity` adds the pages on top of ASP.NET Core Identity:

```csharp
builder.Services.AddIdentity<IdentityUser, IdentityRole>()
    .AddEntityFrameworkStores<AccountsDb>()
    .AddDefaultTokenProviders();
builder.Services.AddKalvatoIdentity<IdentityUser>(o => o.RequireTwoFactor = true);

app.MapKalvatoIdentity();
app.MapKalvato("/admin").RequireAuthorization("Admins");
```

People sign in with a password, a code from an authenticator app, or one of ten recovery codes. With `RequireTwoFactor`, nobody opens a panel before the second step is set up. Too many wrong attempts lock an account for a while, as set in ASP.NET Core Identity. The pages take the name, logo, color and languages of your panel, and work without scripts. `AllowPasswordReset` and `AllowSignUp` add pages for a forgotten password and for new accounts. Both are off by default and send their links with your own `IEmailSender<TUser>`.

People can also sign in with the services that your app registers with ASP.NET Core, such as Google or Microsoft. One line adds pages where managers invite people, lock accounts and give roles:

```csharp
panel.AddUsers<IdentityUser, IdentityRole>("ManageUsers");
```

With `AllowActingAs`, a manager can see the panel as another user for up to an hour. A bar stays in view the whole time, and the history names both people.

[samples/Kalvato.Sample.SignIn](https://github.com/kalvato/kalvato/tree/main/samples/Kalvato.Sample.SignIn) is a small app that uses all of this.

## Tests

`Kalvato.Testing` uses a panel the way one user would, without a browser and with any test framework:

```csharp
var panel = new PanelTest(app.Services, PanelTest.User("7", "Sales"));
var orders = panel.Resource("orders");

var key = await orders.CreateAsync(new { Number = "SO-1", Customer = 3 });
await orders.RunAsync("mark-as-paid", [key]);
Assert.False(await panel.As(PanelTest.User("8")).Resource("orders").CanAsync(Ability.Delete));
```

Every call goes through the rules, checks and hooks of the panel, and has services of its own, as a request has.

## What Kalvato stores

The history, comments, settings, saved views, questions, messages, tokens and calls of agents, and the progress of imports and exports live in a few tables in the schema `kalvato` of your own database. MySQL, Oracle and SQLite get tables with names such as `kalvato_history` instead, and MongoDB gets collections with these names. Kalvato creates them when they are first needed. Set `panel.Storage.CreateTables = false` to run the script yourself (`StorageOptions.GetScript`), or `panel.Storage.Enabled = false` to work without them.

## A panel without a project

The command line tool opens a panel on an existing database, with any of the [databases](#databases) above. It reads the tables, keys, links and enums, and picks sensible columns, filters and forms.

```
export KALVATO_CONNECTION="Host=localhost;Database=shop;Username=me;Password=..."
dotnet kalvato serve
```

The panel is read-only until you add `--write`, and only your own computer can open it. The tool never saves the connection string.

When you want to change more, turn the same panel into C# files:

```
dotnet kalvato generate --output Admin            # SQL, without EF Core
dotnet kalvato generate --output Admin --for ef   # with a DbContext
```

Run it again after the database changes. Files that you edited or deleted stay as they are. Install the tool with `dotnet tool install Kalvato.Cli`.
