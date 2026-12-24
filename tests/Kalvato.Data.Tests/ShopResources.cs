using Kalvato.Resources;
using Kalvato.Sample.Shop.Data;

namespace Kalvato.Data.Tests;

public sealed class Orders : Resource<Order>
{
    public override void Configure(ResourceBuilder<Order> r)
    {
        r.Title(o => o.Number);
        r.AllowWhen(Ability.Update, _ => o => o.Status != OrderStatus.Cancelled);
        r.Table(t => t
            .Column(o => o.Number).Searchable().Sortable()
            .Column(o => o.Customer.Name).Searchable().Sortable()
            .Column(o => o.Status).Badge().Sortable()
            .Column(o => o.PlacedAt).Sortable()
            .Column(o => o.Total).Money("USD").Sortable().Total().Total(AggregateFunction.Max)
            .Column(o => o.Lines.Count).Sortable()
            .Column(o => o.Customer.CreditLimit)
            .Computed("Double", row => row.Get<decimal>("Total") * 2, o => o.Total)
            .Filter(o => o.Status)
            .Filter(o => o.Customer)
            .Filter(o => o.PlacedAt)
            .Filter(o => o.Total)
            .Filter("Large", _ => o => o.Total >= 300 && o.Status != OrderStatus.Cancelled)
            .GroupBy(o => o.Status)
            .DefaultSort(o => o.PlacedAt, descending: true));
        r.Relation(o => o.Lines);
    }
}

public sealed class Customers : Resource<Customer>
{
    public override void Configure(ResourceBuilder<Customer> r)
    {
        r.Restrict(c => c.CreditLimit, "Finance");
        r.Policy(Ability.Delete, "Managers");
        r.Scope(ctx => ctx.User.IsInRole("Local") ? c => c.Country == "South Africa" : c => true);
        r.Table(t => t
            .Column(c => c.Name).Searchable().Sortable()
            .Column(c => c.Email).Searchable()
            .Column(c => c.Country)
            .Column(c => c.CreditLimit).Sortable().Total()
            .Filter(c => c.CreditLimit)
            .Filter(c => c.IsActive));
    }
}

public sealed class Products : Resource<Product>
{
    public override void Configure(ResourceBuilder<Product> r)
    {
        r.Table(t => t.Column(p => p.Name).Searchable().Sortable().Column(p => p.Sku).Filter(p => p.Tags).Filter("Has tags", _ => p => p.Tags.Any()));
        r.Form(f => f.Field(p => p.Name).Field(p => p.Sku).Field(p => p.Price).Field(p => p.Stock).Field(p => p.Category).Field(p => p.Photo).Image());
        r.Relation(p => p.Tags);
    }
}
