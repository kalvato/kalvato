using Kalvato.Resources;
using Kalvato.Sample.Shop.Data;

namespace Kalvato.Sample.Shop.Admin;

/// <summary>A second panel, where customers see their own orders. Every customer is a tenant.</summary>
public static class Portal
{
    public static void Configure(PanelBuilder panel)
    {
        panel.BrandName = "Northwind Portal";
        panel.BrandColor = "#0f766e";
        panel.AddResource<Orders>().AddResource<Catalog>();

        // A real app would look at the user here, for example ctx => c => c.Users.Any(u => u.Id == ctx.UserId).
        panel.UseTenants<Customer>(_ => c => c.Id <= 3, t => t.Share<Product>().Share<Category>().Share<Tag>());
        panel.Menu(menu => menu.UserLink("Back to the admin panel", "/admin", link => link.Icon = "arrow-left"));
    }

    // The admin panel adds every public resource of this project, so these two stay private.
    private sealed class Orders : Resource<Order>
    {
        public override void Configure(ResourceBuilder<Order> r)
        {
            r.Icon("shopping-cart").Title(o => o.Number);
            r.AllowWhen(Ability.Update, _ => o => o.Status == OrderStatus.Pending);
            r.Allow(Ability.Delete, _ => false);
            r.Table(t => t
                .Column(o => o.Number).Searchable().Sortable()
                .Column(o => o.Status).Badge()
                .Column(o => o.PlacedAt).Sortable()
                .Column(o => o.Total).Money("USD").Sortable().Total()
                .Filter(o => o.Status)
                .DefaultSort(o => o.PlacedAt, descending: true));
            r.Form(f => f
                .Field(o => o.Number).Default(_ => $"WEB-{Random.Shared.Next(100_000, 999_999)}")
                .Field(o => o.PlacedAt).Default(_ => DateTime.UtcNow).Hidden()
                .Field(o => o.Notes).LongText());
            r.Relation(o => o.Lines);
        }
    }

    private sealed class Catalog : Resource<Product>
    {
        public override void Configure(ResourceBuilder<Product> r)
        {
            r.Label("Product").Icon("package");
            r.Scope(_ => p => p.IsPublished);
            foreach (var ability in new[] { Ability.Create, Ability.Update, Ability.Delete, Ability.Export })
            {
                r.Allow(ability, _ => false);
            }

            r.Table(t => t
                .Column(p => p.Name).Searchable().Sortable()
                .Column(p => p.Category.Name)
                .Column(p => p.Price).Money("USD").Sortable()
                .Filter(p => p.Category));
            r.View(v => v.Entry(p => p.Name).Entry(p => p.Price, e => e.Money("USD")).Entry(p => p.Description));
        }
    }
}
