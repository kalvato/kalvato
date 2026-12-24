using Kalvato.Engine;
using Kalvato.Resources;
using Kalvato.Sample.Shop.Admin;
using Kalvato.Sample.Shop.Data;
using Kalvato.Testing;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Kalvato.Data.Tests;

/// <summary>Uses the testing package the way an app does.</summary>
public sealed class TestingTests(Databases databases)
{
    private static CancellationToken Stop => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Order_is_added_changed_paid_and_deleted()
    {
        await using var app = Build();
        var panel = new PanelTest(app.Services, PanelTest.User("7", "Finance"));
        var orders = panel.Resource("orders");
        var product = Assert.Single((await panel.Resource("products").ListAsync(new() { PageSize = 1 }, Stop)).Rows).Key;

        // Picking a product fills in its price, like in the browser.
        var form = await orders.FormAsync(cancellationToken: Stop);
        Assert.Contains("Lines", form.Values.Keys);

        var key = await orders.CreateAsync(new
        {
            Number = "SO-" + Guid.NewGuid().ToString("N")[..8],
            Customer = 3,
            PlacedAt = new DateTime(2001, 5, 1, 10, 0, 0, DateTimeKind.Utc),
            Lines = new[] { new { values = new { Product = product, Quantity = 2, UnitPrice = 10.5m } } },
        }, Stop);
        var order = await orders.GetAsync(key, Stop);
        Assert.Equal(("Pending", "21.00"), (order.Values["Status"]?.ToString(), decimal.Parse(order.Values["Total"]!.ToString()!, System.Globalization.CultureInfo.InvariantCulture).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)));
        Assert.Single((await orders.Related(key, "lines").ListAsync(cancellationToken: Stop)).Rows);

        await orders.UpdateAsync(key, new { Notes = "Call first" }, Stop);
        Assert.Equal(1, (await orders.RunAsync("mark-as-paid", [key], cancellationToken: Stop)).Changed);
        order = await orders.GetAsync(key, Stop);
        Assert.Equal(("Paid", "Call first"), (order.Values["Status"]?.ToString(), order.Values["Notes"]));

        // The action is only for orders that are not paid.
        Assert.Equal(FailureReason.NotFound, (await Assert.ThrowsAsync<KalvatoException>(() => orders.RunAsync("mark-as-paid", [key], cancellationToken: Stop))).Reason);

        var title = order.Title;
        Assert.Equal(key, Assert.Single((await orders.SearchAsync(title, Stop)).Rows).Key);
        Assert.Contains(title, await orders.ExportAsync(new() { Search = title }, Stop), StringComparison.Ordinal);
        Assert.All((await orders.FilterAsync(new { Status = "Paid" }, Stop)).Rows, row => Assert.Equal("Paid", row.Values["Status"]?.ToString()));

        await orders.DeleteAsync(key);
        Assert.Empty((await orders.SearchAsync(title, Stop)).Rows);
        await orders.RestoreAsync(key);
        Assert.Single((await orders.SearchAsync(title, Stop)).Rows);
        await orders.DeleteAsync(key);
        await orders.ForceDeleteAsync(key);
        Assert.Equal(FailureReason.NotFound, (await Assert.ThrowsAsync<KalvatoException>(() => orders.GetAsync(key, Stop))).Reason);
    }

    [Fact]
    public async Task Wrong_values_name_their_fields_and_rules_hold()
    {
        await using var app = Build();
        var panel = new PanelTest(app.Services, PanelTest.User("7"));

        var wrong = await Assert.ThrowsAsync<KalvatoException>(() => panel.Resource("orders").CreateAsync(new { Number = "" }, Stop));
        Assert.Contains("Number", wrong.Errors!.Keys);
        Assert.Contains("Customer", wrong.Errors.Keys);

        Assert.Contains("notes", await panel.ResourcesAsync(Stop));
        Assert.True(await panel.Resource("notes").CanAsync(Ability.View, Stop));
        var stranger = panel.As(null);
        Assert.DoesNotContain("notes", await stranger.ResourcesAsync(Stop));
        // A resource that a user cannot open looks as if it did not exist.
        Assert.Equal(FailureReason.NotFound, (await Assert.ThrowsAsync<KalvatoException>(() => stranger.Resource("notes").ListAsync(cancellationToken: Stop))).Reason);
    }

    [Fact]
    public async Task Tenant_and_current_user_are_those_of_a_request()
    {
        await using var app = Build();
        var portal = new PanelTest(app.Services, PanelTest.User("7"), "portal", "1");
        var mine = await portal.Resource("orders").ListAsync(cancellationToken: Stop);
        Assert.NotEmpty(mine.Rows);
        Assert.Empty((await portal.In("2").Resource("orders").ListAsync(cancellationToken: Stop)).Rows.Select(row => row.Key).Intersect(mine.Rows.Select(row => row.Key)));
        await Assert.ThrowsAsync<KalvatoException>(() => portal.In("3").ResourcesAsync(Stop));
        await Assert.ThrowsAsync<KalvatoConfigurationException>(() => new PanelTest(app.Services, panel: "portal").ResourcesAsync(Stop));

        Assert.Equal("7", await portal.RunAsync((_, context) => Task.FromResult(context.Get<IHttpContextAccessor>().HttpContext!.User.Identity!.Name), Stop));
    }

    private WebApplication Build()
    {
        var connection = databases.ConnectionString(Source.PostgresEf);
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.Services.AddDbContext<ShopDb>(options => options.UseNpgsql(connection));
        builder.Services.AddAuthorizationBuilder().AddPolicy("Finance", policy => policy.RequireRole("Finance"));
        builder.Services.AddKalvato(panel => panel.AddEntityFramework<ShopDb>().AddResource<OrderResource>().AddResource<ProductResource>().AddResource<Notes>());
        builder.Services.AddKalvatoPanel("portal", panel => panel.AddEntityFramework<ShopDb>().AddResource<OrderResource>()
            .UseTenants<Customer>(_ => c => c.Id <= 2, t => t.Share<Product>().Share<Category>().Share<Tag>()));
        return builder.Build();
    }

    private sealed class Notes : Resource<Tag>
    {
        public override string? Name => "notes";

        public override void Configure(ResourceBuilder<Tag> r) => r.Allow(Ability.View, ctx => ctx.User.Identity?.IsAuthenticated == true);
    }
}
