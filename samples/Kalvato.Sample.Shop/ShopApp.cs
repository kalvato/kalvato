using System.Security.Claims;
using Kalvato;
using Kalvato.Sample.Shop.Admin;
using Kalvato.Sample.Shop.Data;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Npgsql;

namespace Kalvato.Sample.Shop;

/// <summary>The sample shop: its services, its panels and its data.</summary>
public static class ShopApp
{
    /// <summary>Builds the shop and fills an empty database.</summary>
    /// <param name="builder">The builder, with its configuration.</param>
    /// <param name="isPublic">True when everybody may open the panels outside the Development environment too.</param>
    public static async Task<WebApplication> CreateAsync(WebApplicationBuilder builder, bool isPublic = false)
    {
        ArgumentNullException.ThrowIfNull(builder);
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
            ShopSettings.Configure(panel);
            AllElements.Configure(panel);

            // Everybody may write to everyone in this sample. In your app, name the policy of the people who run it.
            panel.Storage.AnnouncePolicy = "Finance";
            if (isPublic)
            {
                panel.Menu(menu => menu.UserLink("Start over", "/start-over", link => link.Icon = "rotate-ccw"));
            }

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

        // Agents can use the first panel. They act as the person whose token they have.
        builder.Services.AddKalvatoMcp();
        builder.Services.AddScoped<IKalvatoUserSource, DemoUser>();

        // Questions work without a language model, as a form. With Model:Endpoint, Model:Name and Model:Key, people ask in their own words.
        builder.Services.AddKalvatoAsk(ask =>
        {
            ask.Instructions = "Northwind Living sells furniture and things for the home. A large order is one of 500 or more.";
            ask.Examples.Add("Unpaid orders over 500 this month by country");
            ask.Examples.Add("Revenue per month this year");
            ask.Examples.Add("Which products have fewer than 10 in stock?");
        });
        if (builder.Configuration["Model:Endpoint"] is { Length: > 0 } endpoint)
        {
            builder.Services.AddSingleton<IChatClient>(_ => new ModelClient(new Uri(endpoint), builder.Configuration["Model:Name"] ?? "", builder.Configuration["Model:Key"]));
        }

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
            http.User = DemoUser.Principal;
            return next();
        });
        app.MapGet("/", () => Results.Redirect("/admin"));
        Open(app.MapKalvato("/admin"));
        Open(app.MapKalvato("/portal", "portal"));
        app.MapKalvatoMcp("/admin/mcp");
        return app;

        void Open(IEndpointConventionBuilder panel)
        {
            // Without a rule, a panel only opens in the Development environment.
            if (isPublic)
            {
                panel.AllowAnonymous();
            }
        }

        void Connect(PanelBuilder panel)
        {
            // The texts of Kalvato come with it. The files hold the labels of this shop.
            panel.AddLanguages();
            panel.AddLanguage("es", "Español", "Languages/shop.es.json");
            panel.AddLanguage("de", "Deutsch", "Languages/shop.de.json");
            panel.AddLanguage("fr", "Français", "Languages/shop.fr.json");
            panel.AddLanguage("pt", "Português", "Languages/shop.pt.json");
            panel.AddLanguage("ar", "العربية", "Languages/shop.ar.json");
            panel.AddLanguage("fa", "فارسی", "Languages/shop.fa.json");
            panel.AddLanguage("nl", "Nederlands", "Languages/shop.nl.json");
            panel.AddLanguage("pl", "Polski", "Languages/shop.pl.json");
            panel.AddLanguage("lt", "Lietuvių", "Languages/shop.lt.json");
            panel.AddLanguage("uk", "Українська", "Languages/shop.uk.json");
            panel.AddLanguage("ru", "Русский", "Languages/shop.ru.json");
            panel.AddLanguage("tr", "Türkçe", "Languages/shop.tr.json");
            panel.AddLanguage("hi", "हिन्दी", "Languages/shop.hi.json");
            panel.AddLanguage("ja", "日本語", "Languages/shop.ja.json");
            panel.AddLanguage("zh", "简体中文", "Languages/shop.zh.json");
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
    }
}

/// <summary>Finds the owner of a personal token. An app with accounts looks the user up here, with the roles of today.</summary>
internal sealed class DemoUser : IKalvatoUserSource
{
    public static ClaimsPrincipal Principal => new(new ClaimsIdentity([new(ClaimTypes.NameIdentifier, "demo"), new(ClaimTypes.Name, "Demo user")], "demo"));

    public Task<ClaimsPrincipal?> FindAsync(string userId, CancellationToken cancellationToken) => Task.FromResult(userId == "demo" ? Principal : null);
}
