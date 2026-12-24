using System.Collections.Concurrent;
using System.Net;
using Kalvato;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddDbContext<AccountsDb>(options => options.UseNpgsql(builder.Configuration.GetConnectionString("Accounts")));

// This part is plain ASP.NET Core Identity.
builder.Services.AddIdentity<IdentityUser, IdentityRole>(options => options.User.RequireUniqueEmail = true)
    .AddEntityFrameworkStores<AccountsDb>()
    .AddDefaultTokenProviders();

// This part adds the sign-in pages.
builder.Services.AddKalvatoIdentity<IdentityUser>(options =>
{
    options.RequireTwoFactor = builder.Configuration.GetValue<bool>("RequireTwoFactor");
    options.AllowPasswordReset = true;
    options.AllowSignUp = builder.Configuration.GetValue<bool>("AllowSignUp");
    options.SiteUrl = builder.Configuration["SiteUrl"];
    options.AllowActingAs = true;
});

// Whoever has this role invites people, gives them roles and locks accounts.
builder.Services.AddAuthorizationBuilder().AddPolicy("ManageUsers", policy => policy.RequireRole("Owner"));

// A real app sends emails here. This sample only shows them at /emails.
builder.Services.AddSingleton<Inbox>();
builder.Services.AddSingleton<IEmailSender<IdentityUser>>(services => services.GetRequiredService<Inbox>());
builder.Services.AddKalvato(panel =>
{
    panel.BrandName = "Northwind Accounts";
    panel.AddEntityFramework<AccountsDb>().AddUsers<IdentityUser, IdentityRole>("ManageUsers");
    panel.AddLanguages();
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

    var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
    if (await users.FindByEmailAsync(email) is { } demo && !await roles.RoleExistsAsync("Owner"))
    {
        await roles.CreateAsync(new IdentityRole("Owner"));
        await roles.CreateAsync(new IdentityRole("Editor"));
        await users.AddToRoleAsync(demo, "Owner");
    }
}

if (app.Environment.IsDevelopment())
{
    app.MapGet("/emails", (Inbox inbox) => Results.Content(inbox.Page(), "text/html; charset=utf-8"));
}

app.MapGet("/", () => Results.Redirect("/admin"));
app.MapKalvatoIdentity();
app.MapKalvato("/admin").RequireAuthorization();
app.Run();

public class AccountsDb(DbContextOptions<AccountsDb> options) : IdentityDbContext<IdentityUser>(options);

/// <summary>Keeps the last messages in memory instead of sending them.</summary>
public class Inbox : IEmailSender<IdentityUser>
{
    private readonly ConcurrentQueue<string> _messages = new();

    public Task SendConfirmationLinkAsync(IdentityUser user, string email, string confirmationLink) => Keep(email, "Finish your new account", confirmationLink);

    public Task SendPasswordResetLinkAsync(IdentityUser user, string email, string resetLink) => Keep(email, "Choose a new password", resetLink);

    // Kalvato sends links only.
    public Task SendPasswordResetCodeAsync(IdentityUser user, string email, string resetCode) => Task.CompletedTask;

    public string Page() => "<!doctype html><title>Emails</title><h1>Emails of this sample</h1><p>Nothing is really sent.</p><ul>" + string.Concat(_messages.Reverse()) + "</ul>";

    private Task Keep(string email, string text, string link)
    {
        _messages.Enqueue($"<li>{WebUtility.HtmlEncode(email)}: <a href=\"{WebUtility.HtmlEncode(link)}\">{text}</a></li>");
        while (_messages.Count > 50)
        {
            _messages.TryDequeue(out _);
        }

        return Task.CompletedTask;
    }
}
