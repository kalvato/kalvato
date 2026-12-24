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
        .Number<Order>("Revenue", w => w.Sum(o => o.Total).Where(o => o.Status != OrderStatus.Cancelled).On(o => o.PlacedAt).Money("USD"))
        .Number<Order>("Orders", w => w.On(o => o.PlacedAt))
        .Number<Order>("Average order", w => w.Average(o => o.Total).On(o => o.PlacedAt).Money("USD"))
        .Number<Order>("Cancelled", w => w.Where(o => o.Status == OrderStatus.Cancelled).On(o => o.PlacedAt).LowerIsBetter())
        .Chart<Order>("Revenue over time", w => w.Sum(o => o.Total).Where(o => o.Status != OrderStatus.Cancelled).On(o => o.PlacedAt).Money("USD"))
        .Chart<Order>("Orders by status", w => w.On(o => o.PlacedAt, DateUnit.Month).Series(o => o.Status).Bar())
        .Table<Order>("Largest orders", t => t
            .Column(o => o.Number).Column(o => o.Customer.Name).Column(o => o.Status).Badge().Column(o => o.Total).Money("USD")
            .DefaultSort(o => o.Total, descending: true), w => w.On(o => o.PlacedAt))
        .Chart<Order>("Best customers", w => w.Sum(o => o.Total).By(o => o.Customer.Name, 6).On(o => o.PlacedAt).Money("USD").Span(1))
        .Custom("Goal of the month", "goal", async w => new
        {
            reached = await w.Context.Get<ShopDb>().Orders.CountAsync(o => o.PlacedAt >= w.To.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc).AddDays(-30)),
            goal = 80,
        }, w => w.Span(1));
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
        .Chart<Product>("Units in stock", w => w.Sum(p => p.Stock).By(p => p.Category.Name));
}
