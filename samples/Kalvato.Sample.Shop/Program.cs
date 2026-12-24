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
    if (builder.Configuration["Provider"] == "Sql")
    {
        // The same panel without EF Core: Kalvato reads the tables from the database itself.
        panel.AddSql(_ => useSqlServer ? new SqlConnection(connection) : new NpgsqlConnection(connection));
    }
    else
    {
        panel.AddEntityFramework<ShopDb>();
    }

    panel.AddResourcesFromAssemblyContaining<OrderResource>();
});

var app = builder.Build();

await using (var scope = app.Services.CreateAsyncScope())
{
    var db = scope.ServiceProvider.GetRequiredService<ShopDb>();
    await db.Database.EnsureCreatedAsync();
    await SampleData.FillAsync(db);
}

app.MapGet("/", () => Results.Redirect("/admin"));
app.MapKalvato("/admin");
app.Run();
