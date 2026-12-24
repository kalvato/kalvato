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
            .Column(c => c.Products.Count));
    }
}

public sealed class CancelOrder
{
    [System.ComponentModel.DataAnnotations.Required, System.ComponentModel.DataAnnotations.MaxLength(200)]
    public string Reason { get; set; } = "";
}
