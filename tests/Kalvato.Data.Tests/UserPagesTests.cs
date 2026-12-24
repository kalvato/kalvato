using System.Collections.Concurrent;
using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Kalvato.Data.Tests;

/// <summary>The ready pages for users and roles, through the panel, with the stores of ASP.NET Core Identity.</summary>
public sealed class UserPagesTests(Databases databases)
{
    private const string Owner = "Owner";

    public static readonly TheoryData<Source> Sources = [Source.PostgresEf, Source.SqlServerEf];

    private static CancellationToken Stop => TestContext.Current.CancellationToken;

    [Theory, MemberData(nameof(Sources))]
    public async Task Only_the_policy_opens_the_pages_and_secrets_stay_in_the_database(Source source)
    {
        await using var host = await Host.StartAsync(databases, source);
        var ada = await host.EnterAsync("ada");
        var list = await ada.PostAsync("resources/users/list", new { });
        var ben = Row(list, "ben");
        Assert.Equal(["Editors", "Writers"], ben.GetProperty("values").GetProperty("Roles").EnumerateArray().Select(role => role.GetString()));
        Assert.Contains("PhoneNumber", ben.GetProperty("values").EnumerateObject().Select(value => value.Name));

        var schema = await ada.GetAsync("resources/users");
        foreach (var secret in new[] { "PasswordHash", "SecurityStamp", "ConcurrencyStamp" })
        {
            Assert.DoesNotContain(secret, schema + list.GetRawText());
        }

        var other = await host.EnterAsync("ben");
        Assert.DoesNotContain("\"users\"", await other.GetAsync("meta"));
        Assert.Equal(HttpStatusCode.NotFound, (await other.SendAsync("resources/users/list", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.ActAsync("users", "lock", "ada")).StatusCode);
    }

    [Theory, MemberData(nameof(Sources))]
    public async Task People_are_invited_locked_and_get_roles(Source source)
    {
        await using var host = await Host.StartAsync(databases, source);
        var ada = await host.EnterAsync("ada");
        await ada.DoneAsync("users", "invite", null, new { Email = "eve@example.com", Role = "Editors" });
        var (email, link) = Assert.Single(host.Outbox);
        Assert.Equal("eve@example.com", email);
        Assert.StartsWith("https://panel.example/account/reset-password?user=", link);
        Assert.Equal(HttpStatusCode.OK, (await ada.Client.GetAsync(new Uri(link).PathAndQuery, Stop)).StatusCode);
        Assert.Equal(["Editors"], await host.RolesAsync("eve@example.com"));

        // The same person again, and somebody without an address.
        Assert.Equal(HttpStatusCode.BadRequest, (await ada.ActAsync("users", "invite", null, new { Email = "eve@example.com" })).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await ada.ActAsync("users", "invite", null, new { Email = "eve" })).StatusCode);

        await ada.DoneAsync("users", "add-a-role", "ben", new { Role = "Readers" });
        await ada.DoneAsync("users", "remove-a-role", "ben", new { Role = "Editors" });
        Assert.Equal(["Readers", "Writers"], await host.RolesAsync("ben"));

        // A lock ends the open sessions too.
        var ben = await host.EnterAsync("ben");
        await ben.GetAsync("meta");
        await ada.DoneAsync("users", "lock", "ben");
        Assert.Equal(HttpStatusCode.Unauthorized, (await ben.Client.GetAsync("/admin/api/meta", Stop)).StatusCode);
        Assert.True(await host.UseAsync(async users => await users.IsLockedOutAsync((await users.FindByNameAsync("ben"))!)));
        await ada.DoneAsync("users", "unlock", "ben");
        Assert.False(await host.UseAsync(async users => await users.IsLockedOutAsync((await users.FindByNameAsync("ben"))!)));

        // Nobody shuts the last door behind themselves.
        Assert.Equal(HttpStatusCode.BadRequest, (await ada.ActAsync("users", "lock", "ada")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await ada.ActAsync("users", "remove-a-role", "ada", new { Role = Owner })).StatusCode);
    }

    [Theory, MemberData(nameof(Sources))]
    public async Task Roles_are_added_and_deleted_only_when_nobody_has_them(Source source)
    {
        await using var host = await Host.StartAsync(databases, source);
        var ada = await host.EnterAsync("ada");
        await ada.DoneAsync("roles", "new-role", null, new { Name = "Guests" });
        Assert.Equal(HttpStatusCode.BadRequest, (await ada.ActAsync("roles", "new-role", null, new { Name = "guests" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await ada.ActAsync("roles", "delete-role", "Writers")).StatusCode);
        await ada.DoneAsync("roles", "delete-role", "Guests");
        Assert.DoesNotContain("Guests", (await ada.PostAsync("resources/roles/list", new { })).GetRawText());
    }

    [Theory, MemberData(nameof(Sources))]
    public async Task Person_who_manages_users_acts_as_somebody_else_but_not_as_another_manager(Source source)
    {
        await using var host = await Host.StartAsync(databases, source);
        var ada = await host.EnterAsync("ada");
        Assert.Equal(HttpStatusCode.BadRequest, (await ada.ActAsync("users", "act-as-this-user", "ada")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await ada.ActAsync("users", "act-as-this-user", "zoe")).StatusCode);

        var address = (await ada.DoneAsync("users", "act-as-this-user", "ben")).GetProperty("result").GetProperty("open").GetString()!;
        await ada.Client.GetAsync(address, Stop);
        Assert.Contains("\"user\":\"ben\"", await ada.GetAsync("meta"));
        Assert.Equal(HttpStatusCode.NotFound, (await ada.SendAsync("resources/users/list", new { })).StatusCode);
    }

    private static JsonElement Row(JsonElement list, string title) => list.GetProperty("rows").EnumerateArray().Single(row => row.GetProperty("title").GetString() == title);

    private sealed class Accounts(DbContextOptions<Accounts> options) : IdentityDbContext<IdentityUser>(options);

    private sealed class Outbox : ConcurrentQueue<(string, string)>, IEmailSender<IdentityUser>
    {
        public Task SendConfirmationLinkAsync(IdentityUser user, string email, string confirmationLink) => throw new NotSupportedException();

        public Task SendPasswordResetCodeAsync(IdentityUser user, string email, string resetCode) => throw new NotSupportedException();

        public Task SendPasswordResetLinkAsync(IdentityUser user, string email, string resetLink)
        {
            Enqueue((email, resetLink));
            return Task.CompletedTask;
        }
    }

    /// <summary>One signed-in browser.</summary>
    private sealed class Person(HttpClient client)
    {
        public HttpClient Client => client;

        public async Task<string> GetAsync(string path)
        {
            var response = await client.GetAsync("/admin/api/" + path, Stop);
            var text = await response.Content.ReadAsStringAsync(Stop);
            Assert.True(response.IsSuccessStatusCode, text);
            return text;
        }

        public Task<HttpResponseMessage> SendAsync(string path, object body) => client.PostAsJsonAsync("/admin/api/" + path, body, Stop);

        public async Task<JsonElement> PostAsync(string path, object body) => await ReadAsync(await SendAsync(path, body));

        public async Task<HttpResponseMessage> ActAsync(string resource, string action, string? title, object? values = null)
        {
            string[] keys = [];
            if (title is not null)
            {
                var list = await SendAsync($"resources/{resource}/list", new { });
                keys = [list.IsSuccessStatusCode ? Row(await ReadAsync(list), title).GetProperty("key").GetString()! : "1"];
            }

            return await SendAsync($"resources/{resource}/actions/{action}", new { keys, values });
        }

        public async Task<JsonElement> DoneAsync(string resource, string action, string? title, object? values = null) => await ReadAsync(await ActAsync(resource, action, title, values));

        private static async Task<JsonElement> ReadAsync(HttpResponseMessage response)
        {
            Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(Stop));
            return await response.Content.ReadFromJsonAsync<JsonElement>(Stop);
        }
    }

    private sealed class Cookies(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        private static readonly Uri Site = new("https://localhost");
        private readonly CookieContainer _cookies = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            request.Headers.TryAddWithoutValidation("Cookie", _cookies.GetCookieHeader(Site));
            request.Headers.Add("X-Kalvato", "1");
            var response = await base.SendAsync(request, cancellationToken);
            foreach (var cookie in response.Headers.TryGetValues("Set-Cookie", out var set) ? set : [])
            {
                _cookies.SetCookies(Site, cookie);
            }

            return response;
        }
    }

    private sealed class Host(WebApplication app, Outbox outbox) : IAsyncDisposable
    {
        public Outbox Outbox => outbox;

        public static async Task<Host> StartAsync(Databases databases, Source source)
        {
            // A database of its own, because the shop has no accounts.
            var connection = new DbConnectionStringBuilder { ConnectionString = databases.ConnectionString(source) };
            connection["Database"] = $"kalvato_test_accounts_net{Environment.Version.Major}";
            var outbox = new Outbox();
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Production" });
            builder.Logging.ClearProviders();
            builder.WebHost.UseTestServer();
            builder.Services.AddDbContext<Accounts>(options => _ = source == Source.PostgresEf ? options.UseNpgsql(connection.ConnectionString) : options.UseSqlServer(connection.ConnectionString));
            builder.Services.AddIdentity<IdentityUser, IdentityRole>(options => options.User.RequireUniqueEmail = true).AddEntityFrameworkStores<Accounts>().AddDefaultTokenProviders();
            builder.Services.Configure<SecurityStampValidatorOptions>(options => options.ValidationInterval = TimeSpan.Zero);
            builder.Services.AddAuthorizationBuilder().AddPolicy("ManageUsers", policy => policy.RequireRole(Owner));
            builder.Services.AddKalvatoIdentity<IdentityUser>(options =>
                (options.AllowPasswordReset, options.AllowActingAs, options.SiteUrl) = (true, true, "https://panel.example"));
            builder.Services.AddSingleton<IEmailSender<IdentityUser>>(outbox);
            builder.Services.AddKalvato(panel => panel.AddEntityFramework<Accounts>().AddUsers<IdentityUser, IdentityRole>("ManageUsers", pages =>
                (pages.Group, pages.More) = ("People", users => users.Table(table => table.Column(user => user.PhoneNumber)))));

            var app = builder.Build();
            app.MapKalvatoIdentity();
            app.MapKalvato("/admin").RequireAuthorization();
            app.MapGet("/enter/{name}", async (string name, SignInManager<IdentityUser> signIn) => await signIn.SignInAsync((await signIn.UserManager.FindByNameAsync(name))!, false));
            await using (var scope = app.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<Accounts>();
                await db.Database.EnsureDeletedAsync(Stop);
                await db.Database.EnsureCreatedAsync(Stop);
                var (users, roles) = (scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>(), scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>());
                foreach (var role in new[] { Owner, "Editors", "Writers", "Readers" })
                {
                    await roles.CreateAsync(new IdentityRole(role));
                }

                foreach (var (name, own) in new[] { ("ada", new[] { Owner }), ("ben", ["Writers", "Editors"]), ("zoe", [Owner]) })
                {
                    var user = new IdentityUser(name) { Email = name + "@example.com" };
                    Assert.True((await users.CreateAsync(user, "Right-horse-1")).Succeeded);
                    await users.AddToRolesAsync(user, own);
                }
            }

            await app.StartAsync(Stop);
            return new(app, outbox);
        }

        public async Task<Person> EnterAsync(string name)
        {
            var client = new HttpClient(new Cookies(app.GetTestServer().CreateHandler())) { BaseAddress = new("https://localhost") };
            Assert.True((await client.GetAsync("/enter/" + name, Stop)).IsSuccessStatusCode);
            return new(client);
        }

        public async Task<T> UseAsync<T>(Func<UserManager<IdentityUser>, Task<T>> use)
        {
            await using var scope = app.Services.CreateAsyncScope();
            return await use(scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>());
        }

        public Task<List<string>> RolesAsync(string name) => UseAsync(async users => (await users.GetRolesAsync((await users.FindByNameAsync(name))!)).Order().ToList());

        public async ValueTask DisposeAsync()
        {
            await using (var scope = app.Services.CreateAsyncScope())
            {
                await scope.ServiceProvider.GetRequiredService<Accounts>().Database.EnsureDeletedAsync(Stop);
            }

            await app.DisposeAsync();
        }
    }
}
