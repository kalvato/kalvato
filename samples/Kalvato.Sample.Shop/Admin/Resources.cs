using System.Text;
using Kalvato.Actions;
using Kalvato.Data;
using Kalvato.Resources;
using Kalvato.Sample.Shop.Data;
using Microsoft.EntityFrameworkCore;

namespace Kalvato.Sample.Shop.Admin;

public sealed class OrderResource : Resource<Order>
{
    public override void Configure(ResourceBuilder<Order> r)
    {
        r.Menu("Sales").Icon("shopping-cart").Title(o => o.Number);
        r.MenuBadge(o => o.Status == OrderStatus.Pending && o.DeletedAt == null, Tone.Warning);
        r.SoftDelete(o => o.DeletedAt);
        r.Comments();
        r.AllowAgents(Ability.Create, Ability.Update);

        r.Table(t => t
            .Column(o => o.Number).Searchable().Sortable()
            .Column(o => o.Customer.Name).Searchable().Sortable().Description(o => o.Customer.Email)
            .Column(o => o.Status).Badge().Sortable()
            .Column(o => o.PlacedAt).Sortable()
            .Column(o => o.Lines.Count).Label("Items")
            .Column(o => o.Total).Money("USD").Sortable().Total()
            .Column(o => o.PaidAt).Hidden()
            .Filter(o => o.Status)
            .Filter(o => o.Customer)
            .Filter(o => o.PlacedAt)
            .Filter("Large orders", _ => o => o.Total >= 500)
            .GroupBy(o => o.Status)
            .Tab("All")
            .Tab("To pay", _ => o => o.Status == OrderStatus.Pending, tone: Tone.Warning)
            .Tab("To send", _ => o => o.Status == OrderStatus.Paid, tone: Tone.Info)
            .Tab("Large", _ => o => o.Total >= 500)
            .Board(o => o.Status)
            .Calendar(o => o.PlacedAt)
            .DefaultSort(o => o.PlacedAt, descending: true));

        r.Form(f => f
            .Section("Order", s => s
                .Field(o => o.Number).Default(ctx => $"SO-{ctx.Get<ShopDb>().Orders.Count() + 1001}")
                .Field(o => o.Customer).Select(canCreate: true)
                .Field(o => o.Status)
                .Field(o => o.PlacedAt).Default(_ => DateTime.UtcNow)
                .Field(o => o.PaidAt).VisibleWhen(o => o.Get(x => x.Status) is not (OrderStatus.Pending or OrderStatus.Cancelled))
                .Field(o => o.Notes).LongText())
            .Section("Items", s => s
                .Repeater(o => o.Lines, line => line
                    .Field(l => l.Product).OnChange(async l =>
                    {
                        var product = l.Get(x => x.ProductId);
                        l.Set(x => x.UnitPrice, await l.Context.Get<ShopDb>().Products.Where(p => p.Id == product).Select(p => p.Price).FirstOrDefaultAsync());
                    })
                    .Field(l => l.Quantity).Default(1)
                    .Field(l => l.UnitPrice).Money("USD"))
                .Items(min: 1), columns: 1));

        r.View(v => v
            .Section("Order", s => s
                .Entry(o => o.Customer.Name).Entry(o => o.Status, e => e.Badge()).Entry(o => o.Total, e => e.Money("USD"))
                .Entry(o => o.PlacedAt).Entry(o => o.PaidAt).Entry(o => o.Notes)));

        r.AfterSave(async order =>
        {
            // The total always follows the lines.
            await using var command = order.Connection.CreateCommand();
            command.Transaction = order.Transaction;
            command.CommandText = "UPDATE orders SET total = (SELECT COALESCE(SUM(quantity * unit_price), 0) FROM order_lines WHERE order_id = @id) WHERE id = @id";
            var id = command.CreateParameter();
            (id.ParameterName, id.Value) = ("@id", int.Parse(order.Key!, System.Globalization.CultureInfo.InvariantCulture));
            command.Parameters.Add(id);
            await command.ExecuteNonQueryAsync();
        });

        r.Action("Mark as paid", a => a.Icon("credit-card").AllowAgents().When(_ => o => o.Status == OrderStatus.Pending).Run(async run =>
        {
            foreach (var order in run.Records)
            {
                await order.UpdateAsync(o =>
                {
                    o.Set(x => x.Status, OrderStatus.Paid);
                    o.Set(x => x.PaidAt, DateTime.UtcNow);
                });
            }
        }));
        r.Action<CancelOrder>("Cancel order", a => a.Icon("ban").Tone(Tone.Danger).When(_ => o => o.Status == OrderStatus.Pending || o.Status == OrderStatus.Paid).Run(async (run, input) =>
        {
            foreach (var order in run.Records)
            {
                await order.UpdateAsync(o =>
                {
                    o.Set(x => x.Status, OrderStatus.Cancelled);
                    o.Set(x => x.Notes, $"Cancelled: {input.Reason}");
                });
            }
        }));
        r.Action("Remind me", a => a.Icon("bell").On(ActionPlace.Page).Run(async run =>
        {
            var order = run.Records[0];
            await run.Get<IKalvatoNotifier>().SendAsync(run.Context.UserId!, new($"Look at {order.Get(o => o.Number)}", "You asked for a reminder.", Link: $"orders/{order.Key}"));
        }));
        r.Action("Packing slip", a => a.Icon("printer").On(ActionPlace.Page).Run(run =>
        {
            var order = run.Records[0];
            var text = $"Packing slip for {order.Get(o => o.Number)}\n";
            return Task.FromResult<ActionResult?>(ActionResult.Download($"{order.Get(o => o.Number)}.txt", "text/plain", Encoding.UTF8.GetBytes(text)));
        }));

        r.Relation(o => o.Lines, lines => lines.Table(t => t
            .Column(l => l.Product.Name)
            .Column(l => l.Quantity).Total()
            .Column(l => l.UnitPrice).Money("USD")
            .Computed("Amount", row => row.Get<int>("Quantity") * row.Get<decimal>("UnitPrice"), l => l.Quantity, l => l.UnitPrice).Money("USD")));
    }
}

public sealed class CustomerResource : Resource<Customer>
{
    public override void Configure(ResourceBuilder<Customer> r)
    {
        r.Menu("Sales").Icon("users");
        r.Restrict(c => c.CreditLimit, "Finance");
        r.ShareValues(c => c.Country);
        r.EditInPanel();

        r.Table(t => t
            .Column(c => c.Name).Searchable().Sortable()
            .Column(c => c.Email).Searchable().Link(row => "mailto:" + row.Get<string>("Email"), c => c.Email)
            .Column(c => c.Country).Sortable()
            .Column(c => c.IsActive).Label("Active").Editable()
            .Column(c => c.CreditLimit).Money("USD").Sortable()
            .Column(c => c.CreatedAt).Date().Sortable()
            .Filter(c => c.IsActive, "Active")
            .Filter(c => c.Country)
            .Filter(c => c.CreatedAt));

        r.Form(f => f
            .Field(c => c.Name)
            .Field(c => c.Email).Unique()
            .Field(c => c.Country)
            .Field(c => c.BirthDate)
            .Field(c => c.CreditLimit).Money("USD")
            .Field(c => c.IsActive).Label("Active").Toggle()
            .Field(c => c.CreatedAt).Default(_ => DateTime.UtcNow).Hidden());
    }
}

public sealed class ProductResource : Resource<Product>
{
    public override void Configure(ResourceBuilder<Product> r)
    {
        r.Menu("Catalog").Icon("package");
        r.Restrict(p => p.CostPrice, "Finance");
        r.CanDuplicate();

        r.Table(t => t
            .Column(p => p.Name).Searchable().Sortable().Description(p => p.Sku)
            .Column(p => p.Color).Color()
            .Column(p => p.Category.Name).Sortable()
            .Column(p => p.Price).Money("USD").Sortable()
            .Column(p => p.CostPrice).Money("USD")
            .Column(p => p.Stock).Sortable().Editable()
            .Column(p => p.IsPublished).Label("Published").Editable()
            .Column(p => p.Photo).Image().Hidden()
            .Cards()
            .Filter(p => p.Category)
            .Filter(p => p.Tags)
            .Filter(p => p.IsPublished, "Published")
            .Filter(p => p.Price)
            .GroupBy(p => p.Category.Name)
            .DefaultSort(p => p.Name));

        r.Form(f => f.Tabs(tabs => tabs
            .Add("Product", t => t
                .Field(p => p.Name)
                .Field(p => p.Sku).Label("SKU").Unique()
                .Field(p => p.Category).Select(canCreate: true)
                .Field(p => p.Tags)
                .Field(p => p.Description).RichText())
            .Add("Price and stock", t => t
                .Field(p => p.Price).Money("USD")
                .Field(p => p.CostPrice).Money("USD")
                .Field(p => p.Stock)
                .Field(p => p.IsPublished).Label("Published").Toggle())
            .Add("Appearance", t => t
                .Field(p => p.Color).Color()
                .Field(p => p.Photo).Image())));
        r.Relation(p => p.Tags);
    }
}

public sealed class CategoryResource : Resource<Category>
{
    public override void Configure(ResourceBuilder<Category> r)
    {
        r.Menu("Catalog").Icon("folder-tree");
        r.ShareValues(c => c.Name);
        r.Table(t => t
            .Column(c => c.Name).Searchable().Sortable()
            .Column(c => c.Parent!.Name).Label("Parent")
            .Column(c => c.Products.Count)
            .Tree(c => c.Parent, first: true)
            .Reorder(c => c.Position));
        r.Form(f => f.Field(c => c.Name).Field(c => c.Parent));
    }
}

/// <summary>Shows most kinds of fields and columns in one place.</summary>
public sealed class SupplierResource : Resource<Supplier>
{
    private static readonly Choice[] Channels = [new("email", "Email", Icon: "mail"), new("phone", "Phone", Icon: "phone"), new("portal", "Web portal", Icon: "globe")];

    private static readonly Choice[] Days =
        [new("monday", "Monday"), new("tuesday", "Tuesday"), new("wednesday", "Wednesday"), new("thursday", "Thursday"), new("friday", "Friday")];

    public override void Configure(ResourceBuilder<Supplier> r)
    {
        r.Menu("Catalog").Icon("factory");
        r.Table(t => t
            .Column(s => s.Logo).Avatar()
            .Column(s => s.Name).Searchable().Sortable().Strong().Description(s => s.City)
            .Column(s => s.Email).Searchable().Copyable().Under("Contact")
            .Column(s => s.Phone).Under("Contact")
            .Column(s => s.Rating).Sortable().Under("Quality")
            .Column(s => s.OnTime).Label("On time").Progress().Sortable().Under("Quality")
            .Column(s => s.LastOrderAt).Label("Last order").Ago().Sortable()
            .Column(s => s.Channels).Hidden()
            .Column(s => s.Photos).Hidden()
            .RowTone(row => row.Get<int>("OnTime") < 70 ? Tone.Danger : null, s => s.OnTime)
            .Filter(s => s.City)
            .Filter(s => s.Rating)
            .Cards()
            .Calendar(s => s.ReviewMonth)
            .DefaultSort(s => s.Name));
        r.Relation(s => s.Contacts, contacts => contacts.Table(t => t.Column(c => c.Name).Column(c => c.Email).Reorder(c => c.Position)));

        r.Form(f => f.Tabs(tabs => tabs
            .Add("Supplier", t => t.Split(
                main => main
                    .Field(s => s.Name).MinLength(2).Focus()
                    .Field(s => s.City).Suggestions("Berlin", "Cape Town", "Oslo", "Porto")
                    .Field(s => s.Email).Copyable()
                    .Field(s => s.Phone)
                    .Field(s => s.Website)
                    .Field(s => s.TaxNumber).Label("Tax number").Mask("aa-9999-99")
                    .Repeater(s => s.Contacts, c => c.Field(x => x.Name).Field(x => x.Email), orderBy: c => c.Position),
                side => side
                    .Field(s => s.Logo).Image()
                    .Field(s => s.AccessKey).Label("Access key").MinLength(12).Password(Hash).Help("Only a hash of it is stored.")))
            .Add("Agreement", t => t
                .Text("What was agreed, and how well it works out.")
                .Field(s => s.Rating).Rating()
                .Field(s => s.OnTime).Label("On time").Slider().Suffix("%")
                .Divider()
                .DateRange(s => s.ContractFrom, s => s.ContractTo, "Contract")
                .Field(s => s.ReviewMonth).Label("Next review").Month()
                .Field(s => s.Channels).Label("Order by").Select(Channels).Multiple()
                .Field(s => s.DeliveryDays).Label("Delivery days").CheckboxList(Days))
            .Add("Files", t => t
                .Field(s => s.Photos).Images()
                .Field(s => s.Documents).Files(10, null, ".pdf", ".txt"))
            .Add("Page", t => t
                .Field(s => s.Page).Blocks(b => b
                    .Add<TextBlock>("Text", "text", x => x.Field(y => y.Title).FullWidth().Field(y => y.Body).RichText())
                    .Add<QuoteBlock>("Quote", "quote", x => x.Field(y => y.Text).Field(y => y.Name))
                    .Add<PhotoBlock>("Photo", "image", x => x.Field(y => y.File).Image().Field(y => y.Caption))))));

        r.View(v => v
            .Section("Contact", s => s
                .Entry(x => x.Logo, e => e.Avatar()).Entry(x => x.Email, e => e.Copyable()).Entry(x => x.Phone).Entry(x => x.Website).Entry(x => x.City).Entry(x => x.TaxNumber))
            .Section("Agreement", s => s
                .Entry(x => x.Rating).Entry(x => x.OnTime, e => e.Label("On time").Progress()).Entry(x => x.ReviewMonth, e => e.Label("Next review"))
                .Entry(x => x.ContractFrom).Entry(x => x.ContractTo).Entry(x => x.LastOrderAt, e => e.Label("Last order").Ago())
                .Entry(x => x.Channels, e => e.Label("Order by")).Entry(x => x.DeliveryDays))
            .Section("Page", s => s.Entry(x => x.Page).Entry(x => x.Photos).Entry(x => x.Documents), columns: 1));
    }

    private static string Hash(string text) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    private sealed class TextBlock
    {
        [System.ComponentModel.DataAnnotations.Required]
        public string Title { get; set; } = "";

        public string? Body { get; set; }
    }

    private sealed class QuoteBlock
    {
        [System.ComponentModel.DataAnnotations.Required]
        public string Text { get; set; } = "";

        public string? Name { get; set; }
    }

    private sealed class PhotoBlock
    {
        [System.ComponentModel.DataAnnotations.Required]
        public string File { get; set; } = "";

        public string? Caption { get; set; }
    }
}

public sealed class CancelOrder
{
    [System.ComponentModel.DataAnnotations.Required, System.ComponentModel.DataAnnotations.MaxLength(200)]
    public string Reason { get; set; } = "";
}
