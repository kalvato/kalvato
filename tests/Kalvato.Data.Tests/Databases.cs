using System.Data.Common;
using System.Security.Claims;
using Kalvato.Data;
using Kalvato.Engine;
using Kalvato.Sample.Shop.Data;
using Microsoft.Data.SqlClient;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using MySqlConnector;
using Npgsql;
using Oracle.ManagedDataAccess.Client;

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
    MySqlEf,
    MySqlSql,
    OracleEf,
    OracleSql,
    SqliteEf,
    SqliteSql,
    Mongo,
}

/// <summary>What the tests need to know about one database.</summary>
/// <param name="Variable">The environment variable with the connection string of the server. Null when there is no server.</param>
/// <param name="Connect">Creates a closed connection.</param>
/// <param name="Use">Points EF Core at the database.</param>
public sealed record Server(string? Variable, Func<string, DbConnection> Connect, Action<DbContextOptionsBuilder, string> Use)
{
    private static readonly string Name = "kalvato_test_net" + Environment.Version.Major;

    private static readonly Lazy<ServerVersion> MySqlVersion = new(() => ServerVersion.AutoDetect(Environment.GetEnvironmentVariable("KALVATO_TEST_MYSQL")));

    public static readonly Server Postgres = new("KALVATO_TEST_POSTGRES", text => new NpgsqlConnection(text), (options, text) => options.UseNpgsql(text));

    public static readonly Server SqlServer = new("KALVATO_TEST_SQLSERVER", text => new SqlConnection(text), (options, text) => options.UseSqlServer(text, sql => sql.UseCompatibilityLevel(130)));

    /// <summary>MySQL, MariaDB or TiDB: the version of the server tells EF Core which one it is.</summary>
    public static readonly Server MySql = new("KALVATO_TEST_MYSQL", text => new MySqlConnection(text), (options, text) =>
    {
        options.UseMySql(text, MySqlVersion.Value);

        // TiDB does not know the way in which EF Core sorts GUIDs by default.
        if (text.Contains("Port=4000", StringComparison.OrdinalIgnoreCase))
        {
            options.ReplaceService<IModelCustomizer, PlainGuids>();
        }
    });

    /// <summary>In Oracle, a user takes the place of a database.</summary>
    public static readonly Server Oracle = new("KALVATO_TEST_ORACLE", text => new OracleConnection(text), (options, text) => options.UseOracle(
        text, oracle => oracle.UseOracleSQLCompatibility(text.Contains("XEPDB1", StringComparison.Ordinal) ? OracleSQLCompatibility.DatabaseVersion21 : OracleSQLCompatibility.DatabaseVersion23)));

    public static readonly Server Sqlite = new(null, text => new SqliteConnection(text), (options, text) => options.UseSqlite(text));

    /// <summary>The shop is filled with EF Core on SQLite, and its records are then copied to MongoDB. A test can so compare both.</summary>
    public static readonly Server Mongo = new("KALVATO_TEST_MONGO", Sqlite.Connect, Sqlite.Use);

    public static Server Of(Source source) => source switch
    {
        Source.Mongo => Mongo,
        Source.PostgresEf or Source.PostgresSql => Postgres,
        Source.SqlServerEf or Source.SqlServerSql => SqlServer,
        Source.MySqlEf or Source.MySqlSql => MySql,
        Source.OracleEf or Source.OracleSql => Oracle,
        _ => Sqlite,
    };

    /// <summary>The sources to test, those with EF Core only or all of them.</summary>
    /// <param name="onlyEf">True for EF Core only.</param>
    public static TheoryData<Source> Sources(bool onlyEf = false) =>
        [.. Enum.GetValues<Source>().Where(source => !onlyEf || IsEf(source))];

    public static bool IsEf(Source source) => source.ToString().EndsWith("Ef", StringComparison.Ordinal);

    /// <summary>The connection string of a database on the server, or null when there is no server.</summary>
    public string? Database(string? name = null)
    {
        name ??= Name;
        if (this == Mongo)
        {
            return Environment.GetEnvironmentVariable(Variable!) is { Length: > 0 } ? $"Data Source={Path.Combine(Path.GetTempPath(), name + "_mongo.db")}" : null;
        }

        return this == Oracle ? OracleUser(name) : Variable is null ? $"Data Source={Path.Combine(Path.GetTempPath(), name + ".db")}"
            : Environment.GetEnvironmentVariable(Variable) is { Length: > 0 } text ? new DbConnectionStringBuilder { ConnectionString = text, ["Database"] = name }.ConnectionString
            : null;
    }

    /// <summary>CockroachDB speaks the language of PostgreSQL, but EF Core drops and creates databases in a way that it does not know.</summary>
    private bool IsCockroach => this == Postgres && Environment.GetEnvironmentVariable(Variable!)!.Contains("Port=26257", StringComparison.Ordinal);

    public async Task DropAsync(DbContext db)
    {
        if (IsCockroach)
        {
            await RunAsync(null, $"drop database if exists {db.Database.GetDbConnection().Database} cascade");
            return;
        }

        await db.Database.EnsureDeletedAsync();
    }

    public async Task CreateAsync(DbContext db)
    {
        if (IsCockroach)
        {
            var name = db.Database.GetDbConnection().Database;
            await RunAsync(null, $"create database {name}");
            await RunAsync(name, db.Database.GenerateCreateScript());
            return;
        }

        await db.Database.EnsureCreatedAsync();
    }

    private static async Task RunAsync(string? database, string sql)
    {
        await using var connection = new NpgsqlConnection(Postgres.Database(database ?? "defaultdb"));
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        foreach (var statement in sql.Split(";", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            command.CommandText = statement;
            await command.ExecuteNonQueryAsync();
        }
    }

    private static string? OracleUser(string name)
    {
        if (Environment.GetEnvironmentVariable("KALVATO_TEST_ORACLE") is not { Length: > 0 } text)
        {
            return null;
        }

        using var connection = new OracleConnection(text);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = $"select count(*) from all_users where username = '{name.ToUpperInvariant()}'";
        if (Convert.ToInt32(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture) == 0)
        {
            foreach (var sql in new[] { $"create user {name} identified by kalvato quota unlimited on users", $"grant create session, create table, create view, create sequence, create procedure, create trigger to {name}" })
            {
                command.CommandText = sql;
                command.ExecuteNonQuery();
            }
        }

        return new OracleConnectionStringBuilder(text) { UserID = name, Password = "kalvato" }.ConnectionString;
    }
}

internal sealed class PlainGuids(ModelCustomizerDependencies dependencies) : RelationalModelCustomizer(dependencies)
{
    public override void Customize(ModelBuilder modelBuilder, DbContext context)
    {
        base.Customize(modelBuilder, context);
        modelBuilder.HasAnnotation("MySql:GuidCollation", "");
    }
}

/// <summary>
/// Creates the sample shop on every database, once for each target framework.
/// KALVATO_TEST_POSTGRES, KALVATO_TEST_SQLSERVER, KALVATO_TEST_MYSQL and KALVATO_TEST_ORACLE hold connection strings. A test is skipped when its database is not configured,
/// unless KALVATO_TEST_REQUIRE_ALL is set. Oracle is always optional, because it is slow to start.
/// </summary>
public sealed class Databases : IAsyncLifetime
{
    /// <summary>The day the data ends. It never changes, so the tests give the same numbers on every day.</summary>
    public static readonly DateTime LastDay = new(2026, 12, 20, 9, 0, 0, DateTimeKind.Utc);

    private readonly Dictionary<Server, ServiceProvider> _services = [];

    public async ValueTask InitializeAsync()
    {
        foreach (var server in Enum.GetValues<Source>().Select(Server.Of).Distinct())
        {
            if (server.Database() is not { } connection)
            {
                continue;
            }

            var services = new ServiceCollection();
            services.AddDbContext<ShopDb>(options => server.Use(options, connection));
            services.AddScoped(_ => server.Connect(connection));
            services.AddSingleton<IPolicyEvaluator, RolePolicies>();
            services.AddSingleton<InScope>(provider => async work =>
            {
                await using var inner = provider.CreateAsyncScope();
                await work(inner.ServiceProvider);
            });
            _services[server] = services.BuildServiceProvider();

            await using var scope = _services[server].CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ShopDb>();
            await server.DropAsync(db);
            await server.CreateAsync(db);
            await SampleData.FillAsync(db, 200, LastDay);
            if (server == Server.Mongo)
            {
                await MongoShop.DropAsync();
                await MongoShop.WriteAsync(db);
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var (server, services) in _services)
        {
            await using (var scope = services.CreateAsyncScope())
            {
                await server.DropAsync(scope.ServiceProvider.GetRequiredService<ShopDb>());
            }

            await services.DisposeAsync();
        }
    }

    public AsyncServiceScope Scope(Source source)
    {
        if (!_services.TryGetValue(Server.Of(source), out var services))
        {
            Assert.SkipWhen(Environment.GetEnvironmentVariable("KALVATO_TEST_REQUIRE_ALL") is null || Server.Of(source) == Server.Oracle || source == Source.Mongo, $"No connection string for {source}.");
            Assert.Fail($"No connection string for {source}.");
        }

        return services!.CreateAsyncScope();
    }

    public string ConnectionString(Source source)
    {
        using var scope = Scope(source);
        return scope.ServiceProvider.GetRequiredService<DbConnection>().ConnectionString;
    }

    public static PanelBuilder Connect(PanelBuilder panel, Source source) => source == Source.Mongo
        ? panel.AddMongoDB(_ => MongoShop.Database, options => options.NumberIds("categories", "customers", "orders", "order_lines", "products", "suppliers", "supplier_contacts", "tags").Link("order_lines", "order_id", "orders", deletesTogether: true).Link("supplier_contacts", "supplier_id", "suppliers", deletesTogether: true))
        : Server.IsEf(source)
        ? panel.AddEntityFramework<ShopDb>()
        : panel.AddSql(services => Server.Of(source).Connect(services.GetRequiredService<DbConnection>().ConnectionString));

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

    /// <summary>Opens a panel on a database that has nothing to do with the shop.</summary>
    public static async Task<Session> OpenPlainAsync(Action<PanelBuilder> configure)
    {
        var scope = new ServiceCollection().AddLogging().BuildServiceProvider().CreateAsyncScope();
        var options = new PanelBuilder("plain");
        configure(options);
        var panel = await Panel.BuildAsync(options, scope.ServiceProvider, TestContext.Current.CancellationToken);
        return new(scope, new PanelEngine(panel), CreateContext(scope.ServiceProvider, []));
    }

    /// <summary>The shop as it is now, to compare with. For MongoDB, it is read into SQLite first.</summary>
    public async Task<ShopDb> ShopAsync()
    {
        var db = Services.GetRequiredService<ShopDb>();
        if (MongoShop.Holds(db))
        {
            await MongoShop.ReadAsync(db);
        }

        return db;
    }

    /// <summary>Takes over what a test wrote with EF Core.</summary>
    public static Task StoreAsync(ShopDb db) => MongoShop.Holds(db) ? MongoShop.WriteAsync(db) : Task.CompletedTask;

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
