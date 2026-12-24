using Kalvato.Dashboards;
using Kalvato.Data;
using Kalvato.Sample.Shop.Data;
using Microsoft.EntityFrameworkCore;

namespace Kalvato.Sample.Shop.Admin;

public sealed class SalesDashboard : Dashboard
{
    public override void Configure(DashboardBuilder d) => d
        .Title("Overview")
        .Period(90)
        .Refresh(60)
        .Number<Order>("Revenue", w => w.Sum(o => o.Total).Where(o => o.Status != OrderStatus.Cancelled).On(o => o.PlacedAt).Money("USD").Icon("banknote").Goal(w => Task.FromResult(1000m * (w.To.DayNumber - w.From.DayNumber + 1))))
        .Number<Order>("Orders", w => w.On(o => o.PlacedAt).Icon("shopping-cart").Link("Orders to pay", "orders?tab=to-pay"))
        .Number<Order>("Average order", w => w.Average(o => o.Total).On(o => o.PlacedAt).Money("USD"))
        .Number<Order>("Cancelled", w => w.Where(o => o.Status == OrderStatus.Cancelled).On(o => o.PlacedAt).LowerIsBetter())
        .Chart<Order>("Revenue over time", w => w.Sum(o => o.Total).Where(o => o.Status != OrderStatus.Cancelled).On(o => o.PlacedAt).Money("USD"))
        .Chart<Order>("Orders by status", w => w.On(o => o.PlacedAt, DateUnit.Month).Series(o => o.Status).Bar())
        .Chart<Order>("Revenue by status", w => w.Sum(o => o.Total).On(o => o.PlacedAt, DateUnit.Month).Series(o => o.Status).Area().Money("USD"))
        .Chart<Order>("Busy days", w => w.On(o => o.PlacedAt).Heatmap().Text("Orders on each day"))
        .Table<Order>("Largest orders", t => t
            .Column(o => o.Number).Column(o => o.Customer.Name).Column(o => o.Status).Badge().Column(o => o.Total).Money("USD")
            .DefaultSort(o => o.Total, descending: true), w => w.On(o => o.PlacedAt))
        .Chart<Order>("Best customers", w => w.Sum(o => o.Total).By(o => o.Customer.Name, 6).On(o => o.PlacedAt).Money("USD").Span(1))
        .Custom("Goal of the month", "goal", async w => new
        {
            reached = await w.Context.Get<ShopDb>().Orders.CountAsync(o => o.PlacedAt >= w.To.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc).AddDays(-30)),
            goal = 80,
        }, w => w.Span(1))
        .Feed<Order>("Latest orders", o => o.PlacedAt, t => t.Column(o => o.Customer.Name).Column(o => o.Status).Badge(), w => w.Rows(5))
        .Activity("Latest changes", rows: 6)
        .Note("Welcome", "This shop shows what a panel can do.\n\nChange anything you like.", w => w.Icon("hand").Span(2)
            .Link("Everything about suppliers", "suppliers").Link("Orders on a board", "orders?view=board"));
}

public sealed class CatalogDashboard : Dashboard
{
    public override void Configure(DashboardBuilder d) => d
        .Title("Stock")
        .Icon("warehouse")
        .Menu("Catalog", order: -1)
        .Number<Product>("Products")
        .Number<Product>("Out of stock", w => w.Where(p => p.Stock == 0))
        .Chart<Product>("Products by category", w => w.By(p => p.Category.Name, 5).Pie())
        .Chart<Product>("Units in stock", w => w.Sum(p => p.Stock).By(p => p.Category.Name))
        .Chart<Product>("Published by category", w => w.By(p => p.Category.Name).Series(p => p.IsPublished).Heatmap());
}
