using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Kalvato.AspNetCore.Tests;

public partial class PanelTests
{
    [Theory]
    [InlineData("/admin", "", "/admin/")]
    [InlineData("admin/", "", "/admin/")]
    [InlineData("/internal/tools", "", "/internal/tools/")]
    [InlineData("/admin", "/shop", "/shop/admin/")]
    public async Task Page_and_assets_load_under_any_path(string path, string pathBase, string expectedBase)
    {
        await using var app = await TestApp.StartAsync(app =>
        {
            app.UsePathBase(pathBase);
            app.UseRouting();
            app.MapKalvato(path);
        });

        var response = await app.SendAsync(expectedBase.TrimEnd('/'));
        var html = await response.TextAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/html", response.Content.Headers.ContentType?.MediaType);
        Assert.Contains($"<base href=\"{expectedBase}\"", html);

        var assets = AssetAddress().Matches(html).Select(match => match.Groups[1].Value).ToList();
        Assert.Contains(assets, asset => asset.EndsWith(".js", StringComparison.Ordinal));
        Assert.Contains(assets, asset => asset.EndsWith(".css", StringComparison.Ordinal));
        Assert.Contains(assets, asset => asset.EndsWith(".svg", StringComparison.Ordinal));
        foreach (var asset in assets)
        {
            var address = new Uri(new Uri("http://localhost" + expectedBase), asset).AbsolutePath;
            Assert.Equal(HttpStatusCode.OK, (await app.SendAsync(address)).StatusCode);
        }

        Assert.Equal(HttpStatusCode.OK, (await app.SendAsync(expectedBase + "api/meta")).StatusCode);
    }

    [Fact]
    public async Task Addresses_of_the_site_follow_the_folder_of_the_app()
    {
        await using var app = await TestApp.StartAsync(
            app =>
            {
                app.UsePathBase("/shop");
                app.UseRouting();
                app.MapKalvato("/tools", "tools");
            },
            services: services => services.AddKalvatoPanel("tools", panel =>
            {
                (panel.LogoUrl, panel.DarkLogoUrl, panel.IconUrl) = ("/logo.svg", "https://cdn.example.com/dark.svg", "/icon.svg");
                panel.AddScript("/tools.js");
                panel.Menu(menu => menu.Link("Status", "/status").Link("Help", "https://example.com/help").UserLink("Other site", "//example.com/"));
            }));

        var html = await (await app.SendAsync("/shop/tools")).TextAsync();
        Assert.Contains("href=\"/shop/icon.svg\"", html);
        Assert.Contains("src=\"/shop/tools.js\"", html);

        using var json = JsonDocument.Parse(await (await app.SendAsync("/shop/tools/api/meta")).TextAsync());
        Assert.Equal("/shop/logo.svg", json.RootElement.GetProperty("logo").GetString());
        Assert.Equal("https://cdn.example.com/dark.svg", json.RootElement.GetProperty("darkLogo").GetString());
        Assert.Equal(["/shop/status", "https://example.com/help"], json.RootElement.GetProperty("menu").EnumerateArray().Select(item => item.GetProperty("name").GetString()));
        Assert.Equal("//example.com/", json.RootElement.GetProperty("userMenu")[0].GetProperty("name").GetString());
    }

    [Fact]
    public async Task Policy_protects_page_assets_and_api_together()
    {
        await using var app = await TestApp.StartAsync(app => app.MapKalvato().RequireAuthorization("Admins"), "Production");
        var script = AssetAddress().Match(await (await app.SendAsync("/admin", "admin")).TextAsync()).Groups[1].Value;
        string[] addresses = ["/admin", "/admin/orders", "/admin/" + script, "/admin/api/meta", "/admin/api/nothing"];

        foreach (var address in addresses)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await app.SendAsync(address)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await app.SendAsync(address, "guest")).StatusCode);
        }

        foreach (var address in addresses[..^1])
        {
            Assert.Equal(HttpStatusCode.OK, (await app.SendAsync(address, "admin")).StatusCode);
        }
    }

    [Fact]
    public async Task Meta_reports_version_and_status()
    {
        await using var app = await TestApp.StartAsync(app => app.MapKalvato());

        using var json = JsonDocument.Parse(await (await app.SendAsync("/admin/api/meta")).TextAsync());

        Assert.Equal(KalvatoVersion.Current, json.RootElement.GetProperty("version").GetString());
        Assert.StartsWith("0.4.0", KalvatoVersion.Current);
        Assert.DoesNotContain('+', KalvatoVersion.Current);
        Assert.Equal("Connected", json.RootElement.GetProperty("status").GetString());
    }

    [Fact]
    public async Task Client_side_address_returns_the_app()
    {
        await using var app = await TestApp.StartAsync(app => app.MapKalvato());

        var response = await app.SendAsync("/admin/anything/deeper");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("<base href=\"/admin/\"", await response.TextAsync());
    }

    [Theory]
    [InlineData("GET")]
    [InlineData("POST")]
    public async Task Unknown_api_address_returns_problem_details(string method)
    {
        await using var app = await TestApp.StartAsync(app => app.MapKalvato());

        var response = await app.SendAsync("/admin/api/nothing", method: new HttpMethod(method));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task Host_routes_are_not_affected()
    {
        await using var app = await TestApp.StartAsync(app =>
        {
            app.MapGet("/", () => "home");
            app.MapGet("/administrators", () => "people");
            app.MapKalvato();
        });

        Assert.Equal("home", await (await app.SendAsync("/")).TextAsync());
        Assert.Equal("people", await (await app.SendAsync("/administrators")).TextAsync());
        Assert.Equal(HttpStatusCode.NotFound, (await app.SendAsync("/other")).StatusCode);
    }

    [Theory]
    [InlineData("Production")]
    [InlineData("Staging")]
    public async Task App_does_not_start_without_an_access_rule(string environment)
    {
        var error = await Assert.ThrowsAsync<KalvatoConfigurationException>(() =>
            TestApp.StartAsync(app => app.MapGroup("/tools").MapKalvato("/admin"), environment));

        Assert.Contains("RequireAuthorization", error.Message);
    }

    [Fact]
    public async Task Fallback_policy_alone_is_not_enough()
    {
        await Assert.ThrowsAsync<KalvatoConfigurationException>(() => TestApp.StartAsync(
            app => app.MapKalvato(),
            "Production",
            services => services.AddAuthorizationBuilder().AddFallbackPolicy("Any", policy => policy.RequireAuthenticatedUser())));
    }

    [Fact]
    public async Task AllowAnonymous_opens_the_panel_in_production()
    {
        await using var app = await TestApp.StartAsync(app => app.MapKalvato().AllowAnonymous(), "Production");

        Assert.Equal(HttpStatusCode.OK, (await app.SendAsync("/admin")).StatusCode);
    }

    [Fact]
    public async Task Panel_mapped_inside_UseEndpoints_stays_closed()
    {
        using var host = new HostBuilder().UseEnvironment("Production").ConfigureWebHost(web => web
            .UseTestServer()
            .ConfigureServices(services => services.AddRouting().AddKalvato())
            .Configure(app => app.UseRouting().UseEndpoints(endpoints =>
            {
                endpoints.MapKalvato();
                endpoints.MapGet("/", () => "home");
            }))).Build();
        await host.StartAsync(TestContext.Current.CancellationToken);
        var client = host.GetTestClient();

        foreach (var address in new[] { "/admin", "/admin/api/meta", "/admin/assets/any.js" })
        {
            var response = await client.GetAsync(address, TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }

        Assert.Equal("home", await client.GetStringAsync("/", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_browser_that_leaves_causes_no_error()
    {
        var provider = new SlowProvider();
        var ended = new TaskCompletionSource<(int Status, Exception? Error)>();
        await using var app = await TestApp.StartAsync(
            app =>
            {
                app.Use(async (http, next) =>
                {
                    try
                    {
                        await next(http);
                        ended.SetResult((http.Response.StatusCode, null));
                    }
                    catch (Exception error)
                    {
                        ended.SetResult((0, error));
                    }
                });
                app.MapKalvato();
            },
            services: services => services.AddKalvato(panel => panel.Providers.Add(provider)));
        using var browser = new CancellationTokenSource();
        var request = app.GetTestClient().GetAsync("/admin/api/meta", browser.Token);
        await provider.Started.Task.WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);
        await browser.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => request);
        Assert.Equal((499, null), await ended.Task.WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken));
    }

    /// <summary>A database that reports a cancelled statement the way SQL Server does.</summary>
    private sealed class SlowProvider : Kalvato.Data.IDataProvider
    {
        private int _calls;

        public TaskCompletionSource Started { get; } = new();

        public async Task<Kalvato.Data.DataModel> GetModelAsync(IServiceProvider services, CancellationToken cancellationToken)
        {
            // The app looks at the database once when it starts, and goes on when that fails.
            if (Interlocked.Increment(ref _calls) > 1)
            {
                Started.TrySetResult();
                await Task.Delay(Timeout.Infinite, cancellationToken).ContinueWith(_ => { }, TaskScheduler.Default);
            }

            throw new StatementException();
        }

        public Task<T> RunAsync<T>(IServiceProvider services, bool transaction, Func<Kalvato.Data.IDataSession, Task<T>> work, CancellationToken cancellationToken) => throw new NotSupportedException();

        private sealed class StatementException() : System.Data.Common.DbException("Operation cancelled by user.");
    }

    [Fact]
    public async Task Assets_are_cached_for_long_and_the_page_is_not()
    {
        await using var app = await TestApp.StartAsync(app => app.MapKalvato());

        var page = await app.SendAsync("/admin");
        var script = AssetAddress().Match(await page.TextAsync()).Groups[1].Value;
        var asset = await app.SendAsync("/admin/" + script);

        Assert.True(page.Headers.CacheControl?.NoStore);
        Assert.Equal(TimeSpan.FromDays(365), asset.Headers.CacheControl?.MaxAge);
        Assert.Contains("immutable", asset.Headers.CacheControl!.ToString());
        Assert.Equal(HttpStatusCode.NotFound, (await app.SendAsync("/admin/assets/missing.js")).StatusCode);
    }

    [Fact]
    public async Task Page_has_a_strict_script_policy_and_no_inline_script()
    {
        await using var app = await TestApp.StartAsync(app => app.MapKalvato());

        var page = await app.SendAsync("/admin");
        var policy = page.Headers.GetValues("Content-Security-Policy").Single();

        Assert.Contains("script-src 'self';", policy);
        Assert.All(ScriptTag().Matches(await page.TextAsync()), tag => Assert.Contains("src=", tag.Value));
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/{tenant}/admin")]
    public async Task Path_that_cannot_work_is_refused(string path)
    {
        await Assert.ThrowsAsync<ArgumentException>(() => TestApp.StartAsync(app => app.MapKalvato(path)));
    }

    [GeneratedRegex("""(?:src|href)="\./(assets/[^"]+)""")]
    private static partial Regex AssetAddress();

    [GeneratedRegex("<script[^>]*>")]
    private static partial Regex ScriptTag();
}
