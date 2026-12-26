using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Threading.RateLimiting;
using Kalvato.Files;
using Kalvato.Sample.Shop.Data;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Http.Features.Authentication;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Kalvato.Sample.Shop;

/// <summary>
/// A public demo. Every visitor gets a whole shop: an app inside this process with its own database, its own files and an address that
/// nobody can guess, such as /k3v9x2m8q4w7/admin. So nobody sees what somebody else changes. A shop disappears when it is no longer used.
/// </summary>
public sealed class Demo : IAsyncDisposable
{
    private const string Template = "kalvato_demo";
    private const string Cookie = "shop";

    private readonly ConcurrentDictionary<string, Shop> _shops = new();
    private readonly SemaphoreSlim _handing = new(1, 1);
    // English is the language of the shop itself. The others have a file.
    private readonly HashSet<string> _languages = [.. Directory.EnumerateFiles(Path.Combine(AppContext.BaseDirectory, "Languages"), "shop.*.json").Select(file => Path.GetFileName(file).Split('.')[1]), "en"];

    private readonly PartitionedRateLimiter<IPAddress> _starts = PartitionedRateLimiter.Create<IPAddress, IPAddress>(address =>
        RateLimitPartition.GetFixedWindowLimiter(address, _ => new() { PermitLimit = 10, Window = TimeSpan.FromHours(1) }));

    private readonly string _connection;
    private readonly string _files = Path.Combine(Path.GetTempPath(), "kalvato-demo");
    private readonly int _most;
    private readonly TimeSpan _idle;
    private readonly TimeSpan _longest;
    private readonly ILogger _logger;
    private DateTime _lastDay;
    private Task<(string Id, Shop Shop)> _next = Task.FromException<(string, Shop)>(new InvalidOperationException("The demo is not ready."));

    private Demo(IConfiguration configuration, ILogger logger)
    {
        _connection = configuration.GetConnectionString("Shop")!;
        _most = configuration.GetValue("DemoShops", 20);
        _idle = TimeSpan.FromMinutes(configuration.GetValue("DemoIdleMinutes", 30));
        _longest = TimeSpan.FromHours(configuration.GetValue("DemoHours", 3));
        _logger = logger;
    }

    /// <summary>Runs the demo until the process stops.</summary>
    public static async Task RunAsync(string[] args)
    {
        var builder = WebApplication.CreateBuilder(args);
        await using var app = builder.Build();
        await using var demo = new Demo(app.Configuration, app.Logger);
        await demo.PrepareAsync();

        UseProxy(app);
        app.Use((http, next) =>
        {
            // Search engines have no use for a shop that is gone tomorrow.
            http.Response.OnStarting(() =>
            {
                http.Response.Headers["X-Robots-Tag"] = "noindex";
                return Task.CompletedTask;
            });
            return next(http);
        });
        app.Use(demo.ServeAsync);
        app.UseRouting();
        app.MapGet("/", (HttpContext http) => Results.Content(Page(http.Request.Cookies[Cookie] is { } id && demo._shops.ContainsKey(id) ? id : null), "text/html"));
        app.MapPost("/start", (Delegate)demo.StartAsync).WithMetadata(new RequestSizeLimitAttribute(4096));

        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        var cleaning = demo.CleanAsync(timer, app.Lifetime.ApplicationStopping);
        await app.RunAsync();
        await cleaning;
    }

    /// <summary>
    /// Behind a proxy, every visitor seems to have the address of the proxy. DemoProxies names the proxies that may tell the real one,
    /// as addresses or networks with a comma between them. Without it nobody is believed, because anybody can send such a header.
    /// </summary>
    private static void UseProxy(WebApplication app)
    {
        var proxies = (app.Configuration["DemoProxies"] ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (proxies.Length == 0)
        {
            return;
        }

        var options = new ForwardedHeadersOptions { ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto };
        options.KnownProxies.Clear();
        options.KnownIPNetworks.Clear();
        foreach (var proxy in proxies)
        {
            if (proxy.Contains('/', StringComparison.Ordinal))
            {
                options.KnownIPNetworks.Add(System.Net.IPNetwork.Parse(proxy));
            }
            else
            {
                options.KnownProxies.Add(IPAddress.Parse(proxy));
            }
        }

        app.UseForwardedHeaders(options);
    }

    /// <summary>Removes what an earlier run left behind, and gets the first shop ready.</summary>
    private async Task PrepareAsync()
    {
        foreach (var name in await DatabasesAsync())
        {
            await SqlAsync($"drop database if exists \"{name}\" with (force)");
        }

        if (Directory.Exists(_files))
        {
            Directory.Delete(_files, recursive: true);
        }

        await FillTemplateAsync();
        _next = CreateAsync();
        await _next;
    }

    /// <summary>Makes the shop that all others are copied from. It is always new, because the sample data ends on the current day.</summary>
    private async Task FillTemplateAsync()
    {
        var lastDay = SampleData.LastDay;
        await SqlAsync($"drop database if exists \"{Template}\" with (force)");
        await using (var db = new ShopDb(new DbContextOptionsBuilder<ShopDb>().UseNpgsql(ConnectionTo(Template)).Options))
        {
            await db.Database.EnsureCreatedAsync();
            await SampleData.FillAsync(db, until: lastDay);
        }

        // PostgreSQL only copies a database that nobody is connected to.
        await using (var connection = new NpgsqlConnection(ConnectionTo(Template)))
        {
            NpgsqlConnection.ClearPool(connection);
        }

        _lastDay = lastDay;
    }

    /// <summary>Once a day, new shops get newer orders. Otherwise the charts of a demo that runs for weeks would become empty.</summary>
    private async Task RenewAsync(CancellationToken stop)
    {
        if (_lastDay == SampleData.LastDay)
        {
            return;
        }

        // Somebody who opens a shop in these seconds waits for the new one. Shops that are open stay as they are.
        await _handing.WaitAsync(stop);
        try
        {
            await RemoveNextAsync();
            await FillTemplateAsync();
            _next = Task.Run(CreateAsync, CancellationToken.None);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            // The day stays the old one, so the next minute tries again.
            _logger.LogWarning(error, "The demo shop could not be renewed.");
            _next = Task.FromException<(string, Shop)>(error);
        }
        finally
        {
            _handing.Release();
        }
    }

    /// <summary>Removes the shop that was ready for the next visitor.</summary>
    private async Task RemoveNextAsync()
    {
        try
        {
            var (id, shop) = await _next;
            _shops[id] = shop;
            await RemoveAsync(id);
        }
        catch (Exception error) when (error is NpgsqlException or InvalidOperationException)
        {
            _logger.LogWarning(error, "The next demo shop was not ready.");
        }
    }

    /// <summary>Passes a request to the shop in its address.</summary>
    private async Task ServeAsync(HttpContext http, RequestDelegate next)
    {
        var id = http.Request.Path.Value!.Split('/', 3)[1];
        if (id.Length != 12)
        {
            await next(http);
            return;
        }

        if (!_shops.TryGetValue(id, out var shop) || !shop.TryEnter())
        {
            // The shop is gone. A person starts again, and a script gets a clear answer.
            if (HttpMethods.IsGet(http.Request.Method) && http.Request.Headers.Accept.ToString().Contains("text/html", StringComparison.Ordinal))
            {
                http.Response.Redirect("/");
            }
            else
            {
                http.Response.StatusCode = StatusCodes.Status404NotFound;
            }

            return;
        }

        try
        {
            http.Request.Path = http.Request.Path.Value![(id.Length + 1)..];
            http.Request.PathBase = "/" + id;
            await shop.Server.HandleAsync(http.Features);
        }
        finally
        {
            shop.Leave();
        }
    }

    /// <summary>
    /// Gives the visitor the shop that is ready, and prepares the next one. A site that links here can send two fields: "language" opens
    /// the new shop in that language, and "keep" with the value 1 leads back to a shop that is still open.
    /// </summary>
    private async Task<IResult> StartAsync(HttpContext http)
    {
        var form = http.Request.HasFormContentType ? await http.Request.ReadFormAsync(http.RequestAborted) : FormCollection.Empty;
        if (form["keep"] == "1" && http.Request.Cookies[Cookie] is { } open && _shops.ContainsKey(open))
        {
            return Results.Redirect($"/{open}/admin");
        }

        using var permit = _starts.AttemptAcquire(http.Connection.RemoteIpAddress ?? IPAddress.None);
        if (!permit.IsAcquired)
        {
            return Results.Content(Page(null, "You opened many shops in a short time. Please try again in an hour."), "text/html", statusCode: StatusCodes.Status429TooManyRequests);
        }

        // The visitor does not wait until the old shop is gone.
        _ = http.Request.Cookies[Cookie] is { } old ? RemoveAsync(old) : Task.CompletedTask;
        await _handing.WaitAsync(http.RequestAborted);
        try
        {
            if (_shops.Count >= _most)
            {
                return Results.Content(Page(null, "All demo shops are in use right now. Please try again in a few minutes."), "text/html", statusCode: StatusCodes.Status503ServiceUnavailable);
            }

            var next = _next;
            _next = Task.Run(CreateAsync);
            var (id, shop) = await next;
            shop.Start();
            _shops[id] = shop;
            http.Response.Cookies.Append(Cookie, id, new() { HttpOnly = true, IsEssential = true, SameSite = SameSiteMode.Lax, Secure = http.Request.IsHttps, MaxAge = _longest });
            if (_languages.TryGetValue(form["language"].ToString(), out var language))
            {
                // The panel changes this cookie when the visitor picks another language, so a script may write it.
                http.Response.Cookies.Append("kalvato-language", language, new() { IsEssential = true, SameSite = SameSiteMode.Lax, Secure = http.Request.IsHttps, MaxAge = TimeSpan.FromDays(365) });
            }

            return Results.Redirect($"/{id}/admin");
        }
        finally
        {
            _handing.Release();
        }
    }

    private async Task<(string Id, Shop Shop)> CreateAsync()
    {
        var id = RandomNumberGenerator.GetString("abcdefghjkmnpqrstuvwxyz23456789", 12);
        await SqlAsync($"create database \"{Template}_{id}\" template \"{Template}\"");
        var server = new InnerServer();
        var builder = WebApplication.CreateBuilder(["--hostBuilder:reloadConfigOnChange=false"]);
        builder.Configuration["ConnectionStrings:Shop"] = ConnectionTo($"{Template}_{id}");
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        builder.Services.AddSingleton<IServer>(server);
        builder.Services.AddSingleton<IFileStore>(new SmallStore(Path.Combine(_files, id)));
        var app = await ShopApp.CreateAsync(builder, isPublic: true);
        app.MapGet("/start-over", (HttpContext http) => http.Response.Redirect("/"));
        await app.StartAsync();
        return (id, new Shop(app, server));
    }

    private async Task CleanAsync(PeriodicTimer timer, CancellationToken stop)
    {
        try
        {
            while (await timer.WaitForNextTickAsync(stop))
            {
                foreach (var (id, shop) in _shops)
                {
                    if (shop.Age > _longest || shop.Idle > _idle)
                    {
                        await RemoveAsync(id);
                    }
                }

                await RenewAsync(stop);
            }
        }
        catch (OperationCanceledException)
        {
            // The demo stops.
        }
    }

    private async Task RemoveAsync(string id)
    {
        if (!_shops.TryRemove(id, out var shop))
        {
            return;
        }

        try
        {
            await shop.DisposeAsync();
            await SqlAsync($"drop database if exists \"{Template}_{id}\" with (force)");
            if (Directory.Exists(Path.Combine(_files, id)))
            {
                Directory.Delete(Path.Combine(_files, id), recursive: true);
            }
        }
        catch (Exception error) when (error is NpgsqlException or IOException or UnauthorizedAccessException)
        {
            // The next start of the demo removes what is left.
            _logger.LogWarning(error, "The demo shop {Id} could not be removed completely.", id);
        }
    }

    // Many small shops share one server, so each of them gets few connections.
    private string ConnectionTo(string database) => new NpgsqlConnectionStringBuilder(_connection)
    {
        Database = database,
        MaxPoolSize = 4,
        ConnectionIdleLifetime = 20,
        ConnectionPruningInterval = 10,
    }.ConnectionString;

    private async Task<List<string>> DatabasesAsync()
    {
        await using var connection = new NpgsqlConnection(ConnectionTo("postgres"));
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand($"select datname from pg_database where datname like '{Template.Replace("_", "\\_", StringComparison.Ordinal)}\\_%'", connection);
        await using var reader = await command.ExecuteReaderAsync();
        var names = new List<string>();
        while (await reader.ReadAsync())
        {
            names.Add(reader.GetString(0));
        }

        return names;
    }

    private async Task SqlAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(ConnectionTo("postgres"));
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    private static string Page(string? open, string? message = null) => $$"""
        <!doctype html><html lang="en"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1">
        <meta name="color-scheme" content="light dark"><title>Kalvato demo</title>
        <style>
        :root { --text: light-dark(#18181b, #ededf0); --muted: light-dark(#5c5c66, #a2a2ab); }
        body { margin: 0; padding: 12vh 24px; background: light-dark(#fff, #0c0c10); color: var(--text); font: 16px/1.6 ui-sans-serif, system-ui, sans-serif; }
        main { max-width: 34rem; margin: auto; }
        h1 { font-size: 1.75rem; line-height: 1.25; margin: 0 0 1rem; }
        p { margin: 0 0 1rem; }
        .muted { color: var(--muted); font-size: .9rem; }
        button { font: inherit; font-weight: 600; color: #fff; background: #7c3aed; border: 0; border-radius: 6px; padding: .6rem 1.1rem; cursor: pointer; }
        button:hover { background: #512bd4; }
        a { color: light-dark(#7c3aed, #b97cfa); }
        </style></head><body><main>
        <h1>Try Kalvato in a small furniture shop</h1>
        {{(message is null ? "" : $"<p role=\"status\"><strong>{WebUtility.HtmlEncode(message)}</strong></p>")}}
        <p>You get a shop of your own, with 80 customers and 600 orders. Change, delete and import whatever you like. Nobody else sees it.</p>
        {{(open is null ? "" : $"<p>Your shop is still open. <a href=\"/{open}/admin\">Go back to it</a>, or start a new one.</p>")}}
        <form method="post" action="/start"><button>{{(open is null ? "Open a shop" : "Start a new shop")}}</button></form>
        <p class="muted" style="margin-top:1.5rem">There is no sign-up. The shop is deleted when you leave it for a while, so do not enter real data.</p>
        </main></body></html>
        """;

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        await RemoveNextAsync();
        foreach (var id in _shops.Keys)
        {
            await RemoveAsync(id);
        }

        _handing.Dispose();
        await _starts.DisposeAsync();
    }

    /// <summary>One running shop.</summary>
    private sealed class Shop(WebApplication app, InnerServer server) : IAsyncDisposable
    {
        private long _start = Environment.TickCount64;
        private long _last = Environment.TickCount64;
        private int _open;
        private volatile bool _isClosed;

        public InnerServer Server => server;

        public TimeSpan Age => TimeSpan.FromMilliseconds(Environment.TickCount64 - _start);

        // An open page keeps a connection for live updates, so a shop that somebody looks at is never idle.
        public TimeSpan Idle => Volatile.Read(ref _open) > 0 ? TimeSpan.Zero : TimeSpan.FromMilliseconds(Environment.TickCount64 - Volatile.Read(ref _last));

        /// <summary>The time counts from the moment that a visitor gets the shop.</summary>
        public void Start() => _last = _start = Environment.TickCount64;

        public bool TryEnter()
        {
            Interlocked.Increment(ref _open);
            if (!_isClosed)
            {
                return true;
            }

            Leave();
            return false;
        }

        public void Leave()
        {
            Volatile.Write(ref _last, Environment.TickCount64);
            Interlocked.Decrement(ref _open);
        }

        public async ValueTask DisposeAsync()
        {
            _isClosed = true;
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await app.StopAsync(limit.Token);
            for (var wait = 0; wait < 50 && Volatile.Read(ref _open) > 0; wait++)
            {
                await Task.Delay(100);
            }

            await app.DisposeAsync();
        }
    }

    /// <summary>Hands requests of the outer app to an inner app, without a network between them.</summary>
    private sealed class InnerServer : IServer
    {
        private Func<IFeatureCollection, Task>? _handle;

        public IFeatureCollection Features { get; } = new FeatureCollection();

        public Task HandleAsync(IFeatureCollection outer)
        {
            // The connection, the request and the response stay the same. Services, routes and the user belong to the inner app.
            var inner = new FeatureCollection();
            foreach (var (type, feature) in outer)
            {
                if (type != typeof(IServiceProvidersFeature) && type != typeof(IEndpointFeature) && type != typeof(IRouteValuesFeature) && type != typeof(IHttpAuthenticationFeature))
                {
                    inner[type] = feature;
                }
            }

            return _handle!(inner);
        }

        public Task StartAsync<TContext>(IHttpApplication<TContext> application, CancellationToken cancellationToken) where TContext : notnull
        {
            _handle = async features =>
            {
                var context = application.CreateContext(features);
                try
                {
                    await application.ProcessRequestAsync(context);
                    application.DisposeContext(context, null);
                }
                catch (Exception error)
                {
                    application.DisposeContext(context, error);
                    throw;
                }
            };
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public void Dispose()
        {
        }
    }

    /// <summary>A folder that stops at 50 MB, so that one visitor cannot fill the disk.</summary>
    private sealed class SmallStore(string folder) : IFileStore
    {
        private const long Most = 50 * 1024 * 1024;

        private readonly LocalFileStore _files = new(folder);

        public Task SaveAsync(string name, Stream content, string contentType, CancellationToken cancellationToken)
        {
            var used = Directory.Exists(folder) ? new DirectoryInfo(folder).EnumerateFiles("*", SearchOption.AllDirectories).Sum(file => file.Length) : 0;
            return used + (content.CanSeek ? content.Length : 0) > Most
                ? throw new KalvatoException(FailureReason.Invalid, "This demo shop has no room for more files.")
                : _files.SaveAsync(name, content, contentType, cancellationToken);
        }

        public Task<Stream?> OpenAsync(string name, CancellationToken cancellationToken) => _files.OpenAsync(name, cancellationToken);

        public Task DeleteAsync(string name, CancellationToken cancellationToken) => _files.DeleteAsync(name, cancellationToken);
    }
}
