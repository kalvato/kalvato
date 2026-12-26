using System.Data.Common;
using System.Security.Claims;
using Kalvato.Data;
using Kalvato.Engine;
using Kalvato.Sample.Shop.Data;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

[assembly: AssemblyFixture(typeof(Kalvato.Data.Tests.Databases))]
[assembly: Xunit.v3.Parallelization(Mode = Xunit.Sdk.ParallelMode.None)]

namespace Kalvato.Data.Tests;

/// <summary>Which database and which provider a test runs on.</summary>
public enum Source
{
    PostgresEf,
    PostgresSql,
    SqlServerEf,
    SqlServerSql,
}

/// <summary>
/// Creates the sample shop on both databases, once for each target framework.
/// KALVATO_TEST_POSTGRES and KALVATO_TEST_SQLSERVER hold connection strings. A test is skipped when its database is not configured,
/// unless KALVATO_TEST_REQUIRE_ALL is set.
/// </summary>
public sealed class Databases : IAsyncLifetime
{
    /// <summary>The day the data ends. It never changes, so the tests give the same numbers on every day.</summary>
    public static readonly DateTime LastDay = new(2026, 12, 20, 9, 0, 0, DateTimeKind.Utc);

    private static readonly string Name = "kalvato_test_net" + Environment.Version.Major;
    private readonly Dictionary<bool, ServiceProvider> _services = [];

    public async ValueTask InitializeAsync()
    {
        foreach (var isPostgres in new[] { true, false })
        {
            var text = Environment.GetEnvironmentVariable(isPostgres ? "KALVATO_TEST_POSTGRES" : "KALVATO_TEST_SQLSERVER");
            if (string.IsNullOrEmpty(text))
            {
                continue;
            }

            var connection = new DbConnectionStringBuilder { ConnectionString = text };
            connection["Database"] = Name;
            var services = new ServiceCollection();
            services.AddDbContext<ShopDb>(options => _ = isPostgres
                ? options.UseNpgsql(connection.ConnectionString)
                : options.UseSqlServer(connection.ConnectionString, sql => sql.UseCompatibilityLevel(130)));
            services.AddScoped<DbConnection>(_ => isPostgres ? new NpgsqlConnection(connection.ConnectionString) : new SqlConnection(connection.ConnectionString));
            services.AddSingleton<IPolicyEvaluator, RolePolicies>();
            services.AddSingleton<InScope>(provider => async work =>
            {
                await using var inner = provider.CreateAsyncScope();
                await work(inner.ServiceProvider);
            });
            _services[isPostgres] = services.BuildServiceProvider();

            await using var scope = _services[isPostgres].CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ShopDb>();
            await db.Database.EnsureDeletedAsync();
            await db.Database.EnsureCreatedAsync();
            await SampleData.FillAsync(db, 200, LastDay);
        }
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var services in _services.Values)
        {
            await using (var scope = services.CreateAsyncScope())
            {
                await scope.ServiceProvider.GetRequiredService<ShopDb>().Database.EnsureDeletedAsync();
            }

            await services.DisposeAsync();
        }
    }

    public AsyncServiceScope Scope(Source source)
    {
        var isPostgres = source is Source.PostgresEf or Source.PostgresSql;
        if (!_services.TryGetValue(isPostgres, out var services))
        {
            Assert.SkipWhen(Environment.GetEnvironmentVariable("KALVATO_TEST_REQUIRE_ALL") is null, $"No connection string for {source}.");
            Assert.Fail($"No connection string for {source}.");
        }

        return services!.CreateAsyncScope();
    }

    public string ConnectionString(Source source)
    {
        using var scope = Scope(source);
        return scope.ServiceProvider.GetRequiredService<DbConnection>().ConnectionString;
    }

    public static PanelBuilder Connect(PanelBuilder panel, Source source) => source is Source.PostgresEf or Source.SqlServerEf
        ? panel.AddEntityFramework<ShopDb>()
        : panel.AddSql(services => services.GetRequiredService<DbConnection>() is NpgsqlConnection postgres
            ? new NpgsqlConnection(postgres.ConnectionString)
            : new SqlConnection(services.GetRequiredService<DbConnection>().ConnectionString));

    /// <summary>A policy passes when the user has a role with the same name.</summary>
    private sealed class RolePolicies : IPolicyEvaluator
    {
        public Task<bool> IsAllowedAsync(ClaimsPrincipal user, string policy) => Task.FromResult(user.IsInRole(policy));
    }
}

/// <summary>A panel with one signed-in user.</summary>
public sealed class Session : IAsyncDisposable
{
    private readonly AsyncServiceScope _scope;

    private Session(AsyncServiceScope scope, PanelEngine engine, KalvatoContext context) => (_scope, Engine, Context) = (scope, engine, context);

    public PanelEngine Engine { get; }

    public KalvatoContext Context { get; }

    public IServiceProvider Services => _scope.ServiceProvider;

    public static Task<Session> OpenAsync(Databases databases, Source source, Action<PanelBuilder> configure, params string[] roles) =>
        OpenPanelAsync(databases, source, "test", configure, roles);

    /// <summary>Opens a panel with a name of its own, beside another one on the same tables.</summary>
    public static async Task<Session> OpenPanelAsync(Databases databases, Source source, string name, Action<PanelBuilder> configure, params string[] roles)
    {
        var scope = databases.Scope(source);
        var options = new PanelBuilder(name);
        Databases.Connect(options, source);
        configure(options);
        var panel = await Panel.BuildAsync(options, scope.ServiceProvider, TestContext.Current.CancellationToken);
        return new(scope, new PanelEngine(panel), CreateContext(scope.ServiceProvider, roles));
    }

    /// <summary>The same panel for another user.</summary>
    public KalvatoContext As(params string[] roles) => CreateContext(Services, roles);

    public Task<ResourceView> ViewAsync(string name, KalvatoContext? context = null) => Engine.OpenAsync(context ?? Context, name);

    public async Task<ListResult> ListAsync(string name, ListRequest? request = null, KalvatoContext? context = null) =>
        await Engine.ListAsync(context ?? Context, await ViewAsync(name, context), request ?? new());

    public ValueTask DisposeAsync() => _scope.DisposeAsync();

    private static KalvatoContext CreateContext(IServiceProvider services, string[] roles)
    {
        // "user:9" is another person instead of a role.
        var id = roles.FirstOrDefault(role => role.StartsWith("user:", StringComparison.Ordinal))?[5..];
        var claims = roles.Select(role => new Claim(ClaimTypes.Role, role)).Append(new(ClaimTypes.NameIdentifier, id ?? "7")).Append(new(ClaimTypes.Name, id is null ? "Test user" : "User " + id));
        return new KalvatoContext(new(new ClaimsIdentity(claims, "test")), services, TestContext.Current.CancellationToken);
    }
}
