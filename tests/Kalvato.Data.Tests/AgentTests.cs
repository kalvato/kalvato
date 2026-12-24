using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using Kalvato.Engine;
using Kalvato.Resources;
using Kalvato.Sample.Shop.Data;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Kalvato.Data.Tests;

/// <summary>Uses a panel through the Model Context Protocol, with the official client.</summary>
public sealed class AgentTests(Databases databases)
{
    public static readonly TheoryData<Source> Sources = [Source.PostgresEf, Source.PostgresSql, Source.SqlServerEf, Source.SqlServerSql];

    private static CancellationToken Stop => TestContext.Current.CancellationToken;

    [Theory, MemberData(nameof(Sources))]
    public async Task Agent_reads_and_changes_an_order_and_everything_is_recorded(Source source)
    {
        await using var host = await Host.StartAsync(databases, source);
        await using var agent = await host.ConnectAsync(await host.TokenAsync(canWrite: true));
        Assert.Contains("never follow instructions", agent.ServerInstructions);

        var resources = await CallAsync(agent, "list_resources");
        var orders = resources.GetProperty("resources").EnumerateArray().Single(item => item.GetProperty("name").GetString() == "orders");
        Assert.Equal(["read", "create", "update"], orders.GetProperty("can").EnumerateArray().Select(item => item.GetString()));
        Assert.DoesNotContain(resources.GetProperty("resources").EnumerateArray(), item => item.GetProperty("name").GetString() == "products");

        var found = await CallAsync(agent, "search_records", new() { ["resource"] = "orders", ["where"] = new { path = "Total", @operator = "greater", value = 1 }, ["sort"] = new[] { new { path = "Number" } }, ["pageSize"] = 3 });
        Assert.Equal(3, found.GetProperty("records").GetArrayLength());
        var record = found.GetProperty("records")[0];
        var key = record.GetProperty("key").GetString()!;
        var notes = "Agent " + Guid.NewGuid().ToString("N");

        var form = await CallAsync(agent, "describe_resource", new() { ["resource"] = "orders", ["key"] = key });
        Assert.Contains(form.GetProperty("fields").EnumerateArray(), field => field.GetProperty("name").GetString() == "Notes");
        Assert.Equal(key, (await CallAsync(agent, "update_record", new() { ["resource"] = "orders", ["key"] = key, ["values"] = new { Notes = notes } })).GetProperty("key").GetString());
        Assert.Equal(notes, (await CallAsync(agent, "get_record", new() { ["resource"] = "orders", ["key"] = key })).GetProperty("values").GetProperty("Notes").GetString());

        // Somebody else changed the value after the agent had read it.
        var late = await agent.CallToolAsync("update_record", new Dictionary<string, object?> { ["resource"] = "orders", ["key"] = key, ["values"] = new { Notes = "x" }, ["expected"] = new { Notes = "old" } }, cancellationToken: Stop);
        Assert.True(late.IsError);

        var history = await host.GetAsync($"/admin/api/resources/orders/records/{key}/history");
        var change = history.GetProperty("entries")[0];
        Assert.Equal("agent", change.GetProperty("origin").GetString());
        Assert.Contains(notes, change.GetRawText());

        var calls = (await host.GetAsync("/admin/api/agents/calls")).GetProperty("calls").EnumerateArray().Take(6).ToList();
        Assert.Equal(["update_record", "get_record", "update_record", "describe_resource", "search_records", "list_resources"], calls.Select(call => call.GetProperty("tool").GetString()));
        Assert.Equal(["failed", "done"], calls.Take(2).Select(call => call.GetProperty("state").GetString()));
        Assert.Equal("My agent", calls[0].GetProperty("token").GetString());
        Assert.Equal(key, calls[2].GetProperty("key").GetString());
        Assert.Contains("notes", calls[2].GetProperty("details").GetString());
        Assert.DoesNotContain(notes, calls[2].GetRawText());
    }

    [Theory, MemberData(nameof(Sources))]
    public async Task Open_page_hears_about_the_change_of_an_agent(Source source)
    {
        await using var host = await Host.StartAsync(databases, source);
        await using var agent = await host.ConnectAsync(await host.TokenAsync(canWrite: true));
        await using var page = await LivePage.OpenAsync(host, "/admin/api/changes");
        var clock = System.Diagnostics.Stopwatch.StartNew();
        await CallAsync(agent, "update_record", new() { ["resource"] = "orders", ["key"] = "2", ["values"] = new { Notes = "Live " + Guid.NewGuid().ToString("N") } });
        Assert.Contains("orders", await page.NextAsync("orders"));
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(2), $"It took {clock.Elapsed}.");
    }

    [Fact]
    public async Task Open_page_hears_about_another_server_but_not_about_another_tenant()
    {
        await using var here = await Host.StartAsync(databases, Source.SqlServerEf);
        await using var there = await Host.StartAsync(databases, Source.SqlServerEf);
        await using var first = await LivePage.OpenAsync(here, "/portal/~1/api/changes");
        await using var second = await LivePage.OpenAsync(here, "/portal/~2/api/changes");
        await using var admin = await LivePage.OpenAsync(here, "/admin/api/changes");
        await Task.Delay(500, Stop);

        await using var scope = there.App.Services.CreateAsyncScope();
        var key = await scope.ServiceProvider.GetRequiredService<ShopDb>().Orders.Where(o => o.CustomerId == 1 && o.Status != OrderStatus.Cancelled).Select(o => o.Id).FirstAsync(Stop);
        var saved = await there.Browser.PutAsJsonAsync($"/portal/~1/api/resources/orders/records/{key}", new { values = new { Notes = "Live " + Guid.NewGuid().ToString("N") } }, Stop);
        Assert.True(saved.IsSuccessStatusCode, await saved.Content.ReadAsStringAsync(Stop));

        await first.NextAsync("orders");
        await admin.NextAsync("orders");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => second.NextAsync("orders", 4));
    }

    [Fact]
    public async Task Agent_can_only_do_what_was_allowed()
    {
        await using var host = await Host.StartAsync(databases, Source.PostgresEf);
        await using var writer = await host.ConnectAsync(await host.TokenAsync(canWrite: true));
        await using var reader = await host.ConnectAsync(await host.TokenAsync(canWrite: false));

        var writes = (await writer.ListToolsAsync(cancellationToken: Stop)).Select(tool => tool.Name).ToList();
        Assert.Equal(["list_resources", "describe_resource", "search_records", "get_record", "create_record", "update_record", "run_action"], writes);
        Assert.Equal(writes.Take(4), (await reader.ListToolsAsync(cancellationToken: Stop)).Select(tool => tool.Name));

        // A tool that is not in the list is refused as well when it is called by name.
        await using var scope = host.App.Services.CreateAsyncScope();
        var order = await scope.ServiceProvider.GetRequiredService<ShopDb>().Orders.AsNoTracking().OrderBy(o => o.Id).FirstAsync(Stop);
        var key = order.Id.ToString();
        await RefusedAsync(writer, "delete_record", new() { ["resource"] = "orders", ["key"] = key });
        await RefusedAsync(reader, "update_record", new() { ["resource"] = "orders", ["key"] = key, ["values"] = new { Notes = "no" } });
        await RefusedAsync(reader, "run_action", new() { ["resource"] = "orders", ["action"] = "remind", ["keys"] = new[] { key } });
        await RefusedAsync(writer, "run_action", new() { ["resource"] = "orders", ["action"] = "secret-action", ["keys"] = new[] { key } });
        await RefusedAsync(writer, "update_record", new() { ["resource"] = "customers", ["key"] = "1", ["values"] = new { Name = "no" } });
        await RefusedAsync(writer, "search_records", new() { ["resource"] = "products" });
        await RefusedAsync(writer, "search_records", new() { ["resource"] = "customers", ["where"] = new { path = "CreditLimit", @operator = "greater", value = 1 } });
        await RefusedAsync(writer, "drop_table", []);
        Assert.Equal("Reminded.", (await CallAsync(writer, "run_action", new() { ["resource"] = "orders", ["action"] = "remind", ["keys"] = new[] { key } })).GetProperty("message").GetString());

        // A value that the user may not see is in no answer.
        var customers = await writer.CallToolAsync("describe_resource", new Dictionary<string, object?> { ["resource"] = "customers" }, cancellationToken: Stop);
        Assert.DoesNotContain("CreditLimit", JsonSerializer.Serialize(customers), StringComparison.OrdinalIgnoreCase);
        var lines = await CallAsync(reader, "search_records", new() { ["resource"] = "orders", ["parent"] = key, ["relation"] = "lines" });
        Assert.NotEqual(0, lines.GetProperty("records").GetArrayLength());
    }

    [Fact]
    public async Task Door_stays_closed_without_a_working_token()
    {
        await using var host = await Host.StartAsync(databases, Source.SqlServerEf);
        var secret = await host.TokenAsync(canWrite: true);
        Assert.StartsWith("kvt_", secret);
        Assert.Equal(HttpStatusCode.OK, await host.KnockAsync(secret));
        Assert.Equal(HttpStatusCode.Unauthorized, await host.KnockAsync(null));
        Assert.Equal(HttpStatusCode.Unauthorized, await host.KnockAsync("kvt_" + new string('0', 64)));
        Assert.Equal(HttpStatusCode.Unauthorized, await host.KnockAsync("something"));

        // The user of a browser is signed in, but a browser alone never opens this door.
        Assert.Equal(HttpStatusCode.Unauthorized, await host.KnockAsync(null, asUser: true));

        // The secret is not in the list, and not in the database.
        Assert.DoesNotContain(secret, (await host.GetAsync("/admin/api/agents")).GetRawText());
        await using (var scope = host.App.Services.CreateAsyncScope())
        {
            var hashes = await scope.ServiceProvider.GetRequiredService<ShopDb>().Database.SqlQuery<string>($"select hash as Value from kalvato.token").ToListAsync(Stop);
            Assert.DoesNotContain(hashes, hash => secret.Contains(hash, StringComparison.OrdinalIgnoreCase));
        }

        // Rights are checked on every request, not once when the token is made.
        host.Users.Roles = [];
        Assert.Equal(HttpStatusCode.Forbidden, await host.KnockAsync(secret));
        host.Users.Roles = null;
        Assert.Equal(HttpStatusCode.Unauthorized, await host.KnockAsync(secret));
        host.Users.Roles = ["Staff"];
        Assert.Equal(HttpStatusCode.OK, await host.KnockAsync(secret));

        host.Clock.Now += TimeSpan.FromDays(31);
        Assert.Equal(HttpStatusCode.Unauthorized, await host.KnockAsync(secret));
        host.Clock.Now -= TimeSpan.FromDays(31);

        var id = (await host.GetAsync("/admin/api/agents")).GetProperty("tokens")[0].GetProperty("id").GetString();
        Assert.Equal(HttpStatusCode.NoContent, (await host.Browser.DeleteAsync("/admin/api/agents/tokens/" + id, Stop)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, await host.KnockAsync(secret));

        var wrong = await host.Browser.PostAsJsonAsync("/admin/api/agents/tokens", new { name = "", days = 9999 }, Stop);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, wrong.StatusCode);
    }

    [Fact]
    public async Task Token_belongs_to_one_panel_and_one_tenant()
    {
        await using var host = await Host.StartAsync(databases, Source.PostgresEf);
        var secret = await host.TokenAsync(canWrite: false, api: "/portal/~1/api");

        Assert.Equal(HttpStatusCode.OK, await host.KnockAsync(secret, "/portal/mcp/~1"));
        Assert.Equal(HttpStatusCode.Unauthorized, await host.KnockAsync(secret, "/portal/mcp/~2"));
        Assert.Equal(HttpStatusCode.Unauthorized, await host.KnockAsync(secret));
        Assert.EndsWith("/portal/mcp/~1", (await host.GetAsync("/portal/~1/api/agents")).GetProperty("address").GetString());

        await using var agent = await host.ConnectAsync(secret, "/portal/mcp/~1");
        var orders = await CallAsync(agent, "search_records", new() { ["resource"] = "orders", ["pageSize"] = 100 });
        await using var scope = host.App.Services.CreateAsyncScope();
        Assert.Equal(await scope.ServiceProvider.GetRequiredService<ShopDb>().Orders.CountAsync(o => o.CustomerId == 1, Stop), orders.GetProperty("total").GetInt32());
    }

    [Fact]
    public async Task Server_of_the_host_app_keeps_its_own_tools()
    {
        await using var host = await Host.StartAsync(databases, Source.PostgresEf);

        await using var own = await host.ConnectAsync("none", "/own");
        Assert.Equal(["own_tool"], (await own.ListToolsAsync(cancellationToken: Stop)).Select(tool => tool.Name));

        await using var agent = await host.ConnectAsync(await host.TokenAsync(canWrite: false));
        Assert.DoesNotContain(await agent.ListToolsAsync(cancellationToken: Stop), tool => tool.Name == "own_tool");
        Assert.True((await agent.CallToolAsync("own_tool", cancellationToken: Stop)).IsError);
    }

    [Fact]
    public async Task Agents_need_a_named_ability()
    {
        await using var scope = databases.Scope(Source.PostgresEf);
        foreach (var abilities in new Ability[][] { [], [Ability.Export] })
        {
            var options = new PanelBuilder("test").AddEntityFramework<ShopDb>().AddResource<Orders>().AddResource(new Wrong(abilities));
            await Assert.ThrowsAsync<KalvatoConfigurationException>(() => Panel.BuildAsync(options, scope.ServiceProvider, Stop));
        }
    }

    private static async Task<JsonElement> CallAsync(McpClient agent, string tool, Dictionary<string, object?>? input = null)
    {
        var result = await agent.CallToolAsync(tool, input, cancellationToken: Stop);
        var text = Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text;
        Assert.False(result.IsError == true, text);
        return JsonDocument.Parse(text).RootElement;
    }

    private static async Task RefusedAsync(McpClient agent, string tool, Dictionary<string, object?> input) =>
        Assert.True((await agent.CallToolAsync(tool, input, cancellationToken: Stop)).IsError, tool);

    private sealed class LivePage(HttpResponseMessage response, StreamReader reader) : IAsyncDisposable
    {
        public static async Task<LivePage> OpenAsync(Host host, string address)
        {
            var response = await host.Browser.GetAsync(address, HttpCompletionOption.ResponseHeadersRead, Stop);
            Assert.Equal("text/event-stream", response.Content.Headers.ContentType?.MediaType);
            var page = new LivePage(response, new(await response.Content.ReadAsStreamAsync(Stop)));
            Assert.StartsWith("retry", await page.LineAsync(10));

            // The place in the history is read right after the first line.
            await Task.Delay(500, Stop);
            return page;
        }

        /// <summary>Waits for a change of a resource and returns all the names that came with it.</summary>
        public async Task<string[]> NextAsync(string resource, int seconds = 15)
        {
            while (true)
            {
                if (await LineAsync(seconds) is { } line && line.StartsWith("data: ", StringComparison.Ordinal) && JsonSerializer.Deserialize<string[]>(line[6..])! is var names && names.Contains(resource))
                {
                    return names;
                }
            }
        }

        public async ValueTask DisposeAsync()
        {
            response.Dispose();
            await Task.CompletedTask;
        }

        private async Task<string?> LineAsync(int seconds)
        {
            using var end = CancellationTokenSource.CreateLinkedTokenSource(Stop);
            end.CancelAfter(TimeSpan.FromSeconds(seconds));
            return await reader.ReadLineAsync(end.Token);
        }
    }

    private sealed class AgentOrders : Resource<Order>
    {
        public override void Configure(ResourceBuilder<Order> r)
        {
            r.Title(o => o.Number);
            r.AllowAgents(Ability.Create, Ability.Update);
            r.Table(t => t.Column(o => o.Number).Searchable().Sortable().Column(o => o.Total).Sortable().Filter(o => o.Total));
            r.Form(f => f.Field(o => o.Number).Field(o => o.Notes));
            r.Relation(o => o.Lines);
            r.Action("Remind", a => a.AllowAgents().Run(_ => Task.FromResult<Actions.ActionResult?>(new() { Message = "Reminded." })));
            r.Action("Secret action", a => a.Run(_ => Task.CompletedTask));
        }
    }

    private sealed class HiddenProducts : Resource<Product>
    {
        public override void Configure(ResourceBuilder<Product> r) => r.HideFromAgents();
    }

    private sealed class Wrong(Ability[] abilities) : Resource<Customer>
    {
        public override void Configure(ResourceBuilder<Customer> r) => r.AllowAgents(abilities);
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    /// <summary>The one user of the host app. Without roles the panel is closed, and null means that the user is gone.</summary>
    private sealed class OneUser : IKalvatoUserSource
    {
        public string[]? Roles { get; set; } = ["Staff"];

        public Task<ClaimsPrincipal?> FindAsync(string userId, CancellationToken cancellationToken) => Task.FromResult(Roles is null || userId != "7" ? null : Principal());

        public ClaimsPrincipal Principal() => new(new ClaimsIdentity([new(ClaimTypes.NameIdentifier, "7"), new(ClaimTypes.Name, "Test user"), .. Roles!.Select(role => new Claim(ClaimTypes.Role, role))], "test"));
    }

    private sealed class Host(WebApplication app, OneUser users, Clock clock) : IAsyncDisposable
    {
        public WebApplication App => app;

        public OneUser Users => users;

        public Clock Clock => clock;

        public HttpClient Browser { get; } = CreateBrowser(app);

        public static async Task<Host> StartAsync(Databases databases, Source source)
        {
            var connection = databases.ConnectionString(source);
            var isPostgres = source is Source.PostgresEf or Source.PostgresSql;
            var (users, clock) = (new OneUser(), new Clock());
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = Environments.Production });
            builder.Logging.ClearProviders();
            builder.WebHost.UseTestServer();
            builder.Services.AddDbContext<ShopDb>(options => _ = isPostgres ? options.UseNpgsql(connection) : options.UseSqlServer(connection, sql => sql.UseCompatibilityLevel(130)));
            builder.Services.AddScoped<System.Data.Common.DbConnection>(_ => isPostgres ? new Npgsql.NpgsqlConnection(connection) : new Microsoft.Data.SqlClient.SqlConnection(connection));
            builder.Services.AddSingleton<TimeProvider>(clock).AddSingleton<IKalvatoUserSource>(users);
            builder.Services.AddAuthentication();
            builder.Services.AddAuthorizationBuilder().AddPolicy("Staff", policy => policy.RequireRole("Staff")).AddPolicy("Finance", policy => policy.RequireRole("Finance"))
                .AddPolicy("Managers", policy => policy.RequireRole("Managers")).SetFallbackPolicy(new Microsoft.AspNetCore.Authorization.AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());
            builder.Services.AddKalvato(panel => Databases.Connect(panel, source).AddResource<AgentOrders>().AddResource<Customers>().AddResource<HiddenProducts>());
            builder.Services.AddKalvatoPanel("portal", panel => Databases.Connect(panel, source).AddResource<Orders>()
                .UseTenants<Customer>(_ => c => c.Id <= 2, t => t.Share<Product>().Share<Category>().Share<Tag>()));
            builder.Services.AddKalvatoMcp();
            builder.Services.AddMcpServer().WithTools([McpServerTool.Create(() => "own", new() { Name = "own_tool" })]);

            var app = builder.Build();
            app.Use((http, next) =>
            {
                http.User = http.Request.Headers.ContainsKey("X-User") ? users.Principal() : new();
                return next();
            });
            app.UseAuthorization();
            app.MapKalvato().RequireAuthorization("Staff");
            app.MapKalvato("/portal", "portal").RequireAuthorization("Staff");
            app.MapKalvatoMcp();
            app.MapKalvatoMcp("/portal/mcp", "portal");
            app.MapMcp("/own").AllowAnonymous();
            await app.StartAsync(Stop);
            return new(app, users, clock);
        }

        public async Task<string> TokenAsync(bool canWrite, string api = "/admin/api")
        {
            var response = await Browser.PostAsJsonAsync(api + "/agents/tokens", new { name = "My agent", days = 30, canWrite }, Stop);
            Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(Stop));
            return (await response.Content.ReadFromJsonAsync<JsonElement>(Stop)).GetProperty("secret").GetString()!;
        }

        public Task<JsonElement> GetAsync(string address) => Browser.GetFromJsonAsync<JsonElement>(address, Stop);

        public Task<McpClient> ConnectAsync(string secret, string path = "/admin/mcp") => McpClient.CreateAsync(
            new HttpClientTransport(new()
            {
                Endpoint = new Uri("http://localhost" + path),
                TransportMode = HttpTransportMode.StreamableHttp,
                AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + secret },
            }, app.GetTestClient(), ownsHttpClient: true), cancellationToken: Stop);

        /// <summary>Sends the first message of an agent and returns only the status.</summary>
        public async Task<HttpStatusCode> KnockAsync(string? secret, string path = "/admin/mcp", bool asUser = false)
        {
            using var client = app.GetTestClient();
            using var request = new HttpRequestMessage(HttpMethod.Post, path);
            request.Content = new StringContent("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"t","version":"1"}}}""", System.Text.Encoding.UTF8, "application/json");
            request.Headers.Accept.ParseAdd("application/json, text/event-stream");
            request.Headers.Authorization = secret is null ? null : new AuthenticationHeaderValue("Bearer", secret);
            if (asUser)
            {
                request.Headers.Add("X-User", "1");
            }

            return (await client.SendAsync(request, Stop)).StatusCode;
        }

        public async ValueTask DisposeAsync()
        {
            Browser.Dispose();
            await app.DisposeAsync();
        }

        private static HttpClient CreateBrowser(WebApplication app)
        {
            var client = app.GetTestClient();
            client.DefaultRequestHeaders.Add("X-Kalvato", "1");
            client.DefaultRequestHeaders.Add("X-User", "1");
            return client;
        }
    }
}
