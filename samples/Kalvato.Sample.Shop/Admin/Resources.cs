using Kalvato.Data;
using Kalvato.Resources;
using Kalvato.Sample.Shop.Data;

namespace Kalvato.Sample.Shop.Admin;

public sealed class OrderResource : Resource<Order>
{
    public override void Configure(ResourceBuilder<Order> r)
    {
        r.Menu("Sales").Icon("shopping-cart").Title(o => o.Number);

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

        r.Table(t => t
            .Column(c => c.Name).Searchable().Sortable()
            .Column(c => c.Email).Searchable().Link(row => "mailto:" + row.Get<string>("Email"), c => c.Email)
            .Column(c => c.Country).Sortable()
            .Column(c => c.IsActive).Label("Active")
            .Column(c => c.CreditLimit).Money("USD").Sortable()
            .Column(c => c.CreatedAt).Date().Sortable()
            .Filter(c => c.IsActive, "Active")
            .Filter(c => c.Country)
            .Filter(c => c.CreatedAt));
    }
}

public sealed class ProductResource : Resource<Product>
{
    public override void Configure(ResourceBuilder<Product> r)
    {
        r.Menu("Catalog").Icon("package");
        r.Restrict(p => p.CostPrice, "Finance");

        r.Table(t => t
            .Column(p => p.Name).Searchable().Sortable().Description(p => p.Sku)
            .Column(p => p.Color).Color()
            .Column(p => p.Category.Name).Sortable()
            .Column(p => p.Price).Money("USD").Sortable()
            .Column(p => p.CostPrice).Money("USD")
            .Column(p => p.Stock).Sortable()
            .Column(p => p.IsPublished).Label("Published")
            .Filter(p => p.Category)
            .Filter(p => p.Tags)
            .Filter(p => p.IsPublished, "Published")
            .Filter(p => p.Price)
            .GroupBy(p => p.Category.Name)
            .DefaultSort(p => p.Name));
    }
}

public sealed class CategoryResource : Resource<Category>
{
    public override void Configure(ResourceBuilder<Category> r)
    {
        r.Menu("Catalog").Icon("folder-tree");
        r.Table(t => t
            .Column(c => c.Name).Searchable().Sortable()
            .Column(c => c.Parent!.Name).Label("Parent")
            .Column(c => c.Products.Count));
    }
}
