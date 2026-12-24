using Kalvato;
using Kalvato.Resources;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddDbContext<AccountsDb>(options => options.UseNpgsql(builder.Configuration.GetConnectionString("Accounts")));

// This part is plain ASP.NET Core Identity.
builder.Services.AddIdentity<IdentityUser, IdentityRole>(options => options.User.RequireUniqueEmail = true)
    .AddEntityFrameworkStores<AccountsDb>()
    .AddDefaultTokenProviders();

// These two lines add the sign-in pages.
builder.Services.AddKalvatoIdentity<IdentityUser>(options => options.RequireTwoFactor = builder.Configuration.GetValue<bool>("RequireTwoFactor"));
builder.Services.AddKalvato(panel =>
{
    panel.BrandName = "Northwind Accounts";
    panel.AddEntityFramework<AccountsDb>().AddResource<UserResource>();
    panel.AddLanguage("fa", "فارسی", "Languages/kalvato.fa.json");
});

var app = builder.Build();
await using (var scope = app.Services.CreateAsyncScope())
{
    await scope.ServiceProvider.GetRequiredService<AccountsDb>().Database.EnsureCreatedAsync();
    var users = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
    var (email, password) = (app.Configuration["Demo:Email"]!, app.Configuration["Demo:Password"]!);
    if (await users.FindByEmailAsync(email) is null)
    {
        await users.CreateAsync(new IdentityUser(email) { Email = email }, password);
    }
}

app.MapGet("/", () => Results.Redirect("/admin"));
app.MapKalvatoIdentity();
app.MapKalvato("/admin").RequireAuthorization();
app.Run();

public class AccountsDb(DbContextOptions<AccountsDb> options) : IdentityDbContext<IdentityUser>(options);

public class UserResource : Resource<IdentityUser>
{
    public override void Configure(ResourceBuilder<IdentityUser> r)
    {
        r.Label("User").Icon("users").Title(u => u.UserName);
        r.Table(t => t
            .Column(u => u.UserName).Searchable().Sortable()
            .Column(u => u.Email)
            .Column(u => u.TwoFactorEnabled).Label("Two-step sign-in"));
        r.ReadOnly();
    }
}
