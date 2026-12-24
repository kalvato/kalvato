using System.Security.Claims;
using Kalvato;
using Kalvato.Sample.Shop.Admin;
using Kalvato.Sample.Shop.Data;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Npgsql;

var builder = WebApplication.CreateBuilder(args);
var connection = builder.Configuration.GetConnectionString("Shop")!;
var useSqlServer = builder.Configuration["Database"] == "SqlServer";

builder.Services.AddDbContext<ShopDb>(options => _ = useSqlServer
    ? options.UseSqlServer(connection, sql => sql.UseCompatibilityLevel(130))
    : options.UseNpgsql(connection));

builder.Services.AddAuthorizationBuilder().AddPolicy("Finance", policy => policy.RequireAssertion(_ => true));

builder.Services.AddKalvato(panel =>
{
    panel.BrandName = "Northwind Living";
    Connect(panel);
    panel.AddResourcesFromAssemblyContaining<OrderResource>();
    panel.AddScript("/admin.js");
    panel.Menu(menu => menu
        .Group("Sales").Group("Catalog")
        .UserLink("Customer portal", "/portal", link => link.Icon = "store")
        .UserLink("About this sample", "https://kalvato.com", link => (link.Icon, link.NewTab) = ("info", true)));
});

builder.Services.AddKalvatoPanel("portal", panel =>
{
    Connect(panel);
    Portal.Configure(panel);
});

var app = builder.Build();

await using (var scope = app.Services.CreateAsyncScope())
{
    var db = scope.ServiceProvider.GetRequiredService<ShopDb>();
    await db.Database.EnsureCreatedAsync();
    await SampleData.FillAsync(db);
}

app.UseStaticFiles();
app.Use((http, next) =>
{
    // Everybody is the same person here, so that the sample opens without a password.
    http.User = new(new ClaimsIdentity([new(ClaimTypes.NameIdentifier, "demo"), new(ClaimTypes.Name, "Demo user")], "demo"));
    return next();
});
app.MapGet("/", () => Results.Redirect("/admin"));
app.MapKalvato("/admin");
app.MapKalvato("/portal", "portal");
app.Run();

void Connect(PanelBuilder panel)
{
    // The first file holds the texts of Kalvato, the second one the labels of this shop.
    panel.AddLanguage("fa", "فارسی", "Languages/kalvato.fa.json");
    panel.AddLanguage("fa", "فارسی", "Languages/shop.fa.json");
    if (builder.Configuration["Provider"] == "Sql")
    {
        // The same panel without EF Core: Kalvato reads the tables from the database itself.
        panel.AddSql(_ => useSqlServer ? new SqlConnection(connection) : new NpgsqlConnection(connection));
    }
    else
    {
        panel.AddEntityFramework<ShopDb>();
    }
}
