using System.Data.Common;
using Kalvato.Data;
using Kalvato.Sql;
using Microsoft.Data.SqlClient;
using Microsoft.Data.Sqlite;
using MySqlConnector;
using Npgsql;
using Oracle.ManagedDataAccess.Client;

namespace Kalvato.Cli;

/// <summary>The database the user pointed at.</summary>
internal sealed class Database
{
    public const string Variable = "KALVATO_CONNECTION";

    private const string Providers = "postgres, sqlserver, mysql, oracle or sqlite";

    private static readonly string[] MySqlWords =
        ["allowpublickeyretrieval", "allowuservariables", "allowzerodatetime", "convertzerodatetime", "characterset", "charset", "guidformat", "treattinyasboolean", "servercharset"];
    private static readonly string[] PostgresWords = ["host", "port", "username", "sslmode", "searchpath", "passfile"];
    private static readonly string[] SqlServerWords =
        ["datasource", "initialcatalog", "integratedsecurity", "trustedconnection", "trustservercertificate", "encrypt", "multipleactiveresultsets", "attachdbfilename", "userid", "uid", "addr", "address"];

    private readonly string _text;
    private readonly IReadOnlyList<string> _schemas;

    public Database(string text, string? provider, IEnumerable<string> schemas)
    {
        _schemas = [.. schemas];
        try
        {
            Kind = text.Split("://")[0].ToLowerInvariant() switch
            {
                "postgres" or "postgresql" => DatabaseKind.PostgreSql,
                "mysql" or "mariadb" => DatabaseKind.MySql,
                _ => provider?.ToLowerInvariant() switch
                {
                    "postgres" or "postgresql" or "npgsql" => DatabaseKind.PostgreSql,
                    "sqlserver" or "mssql" => DatabaseKind.SqlServer,
                    "mysql" or "mariadb" => DatabaseKind.MySql,
                    "oracle" => DatabaseKind.Oracle,
                    "sqlite" => DatabaseKind.Sqlite,
                    null => Guess(text),
                    _ => throw new CommandException($"--provider must be {Providers}, not '{provider}'."),
                },
            };
            var isAddress = text.Contains("://", StringComparison.Ordinal);
            switch (Kind)
            {
                case DatabaseKind.PostgreSql:
                    var postgres = new NpgsqlConnectionStringBuilder(isAddress ? PostgresAddress(new Uri(text)) : text) { ApplicationName = "Kalvato" };
                    (_text, Name, Server) = (postgres.ConnectionString, postgres.Database ?? postgres.Username ?? "postgres", postgres.Host ?? "localhost");
                    break;
                case DatabaseKind.SqlServer:
                    var sqlServer = new SqlConnectionStringBuilder(text) { ApplicationName = "Kalvato" };
                    (_text, Name, Server) = (sqlServer.ConnectionString, sqlServer.InitialCatalog is { Length: > 0 } name ? name : "master", sqlServer.DataSource);
                    break;
                case DatabaseKind.MySql:
                    var mySql = new MySqlConnectionStringBuilder(isAddress ? MySqlAddress(new Uri(text)) : text) { ApplicationName = "Kalvato" };
                    (_text, Name, Server) = (mySql.ConnectionString, mySql.Database, mySql.Server);
                    if (Name.Length == 0)
                    {
                        throw new CommandException("The connection string has no database. Add Database=... to it.");
                    }

                    break;
                case DatabaseKind.Oracle:
                    var oracle = new OracleConnectionStringBuilder(text);
                    (_text, Name, Server) = (oracle.ConnectionString, oracle.UserID.Length > 0 ? oracle.UserID : "oracle", oracle.DataSource);
                    break;
                default:
                    // Opening a file that is not there would create an empty one.
                    var sqlite = new SqliteConnectionStringBuilder(text.Contains('=', StringComparison.Ordinal) ? text : new SqliteConnectionStringBuilder { DataSource = text }.ConnectionString);
                    sqlite.Mode = sqlite.Mode == SqliteOpenMode.ReadWriteCreate ? SqliteOpenMode.ReadWrite : sqlite.Mode;
                    (_text, Name, Server) = (sqlite.ConnectionString, Path.GetFileName(sqlite.DataSource), Path.GetFullPath(sqlite.DataSource));
                    break;
            }
        }
        catch (Exception problem) when (problem is ArgumentException or FormatException or KeyNotFoundException or UriFormatException)
        {
            // The drivers repeat parts of the text in their messages, so those are not shown: they may hold the password.
            throw new CommandException("The connection string is not valid. Check it for typing mistakes, or say which database it is with --provider " + Providers + ".");
        }
    }

    public DatabaseKind Kind { get; }

    public string Name { get; }

    public string Server { get; }

    public static Database From(Arguments arguments)
    {
        var variable = arguments.Get("env") ?? Variable;
        var text = arguments.Connection ?? Environment.GetEnvironmentVariable(variable);
        if (string.IsNullOrWhiteSpace(text))
        {
            throw new CommandException(
                $"There is no connection string. Set the environment variable {variable}, for example to\n" +
                "  Host=localhost;Database=shop;Username=me;Password=...\n" +
                "  Server=localhost;Database=shop;Integrated Security=true;TrustServerCertificate=true\n" +
                "  Server=localhost;Port=3306;Database=shop;User=me;Password=...\n" +
                "  Data Source=localhost:1521/FREEPDB1;User Id=me;Password=...\n" +
                "  Data Source=shop.db");
        }

        return new Database(text, arguments.Get("provider"), arguments.All("schema"));
    }

    public DbConnection Connect() => Kind switch
    {
        DatabaseKind.PostgreSql => new NpgsqlConnection(_text),
        DatabaseKind.SqlServer => new SqlConnection(_text),
        DatabaseKind.MySql => new MySqlConnection(_text),
        DatabaseKind.Oracle => new OracleConnection(_text),
        _ => new SqliteConnection(_text),
    };

    public PanelBuilder AddTo(PanelBuilder panel, bool readOnly) => panel.AddSql(_ => Connect(), options =>
    {
        options.ReadOnly = readOnly;
        options.Schemas.UnionWith(_schemas);
    });

    /// <summary>Tries the connection once, so that a problem is explained before anything starts.</summary>
    public async Task CheckAsync(CancellationToken cancellationToken)
    {
        try
        {
            await using var connection = Connect();
            await connection.OpenAsync(cancellationToken);
        }
        catch (DbException problem)
        {
            var hint = problem.Message.Contains("certificate", StringComparison.OrdinalIgnoreCase)
                ? "\nFor a server you trust on your own network, add TrustServerCertificate=true to the connection string." : "";
            throw new CommandException($"Could not connect to {Name} on {Server}: {problem.Message}{hint}");
        }
    }

    private static DatabaseKind Guess(string text)
    {
        if (!text.Contains('=', StringComparison.Ordinal) && File.Exists(text))
        {
            return DatabaseKind.Sqlite;
        }

        var words = new DbConnectionStringBuilder { ConnectionString = text };
        var known = words.Keys.Cast<string>().ToDictionary(
            key => key.Replace(" ", "", StringComparison.Ordinal).Replace("_", "", StringComparison.Ordinal).ToLowerInvariant(), key => words[key].ToString()!);
        var source = known.GetValueOrDefault("datasource") ?? known.GetValueOrDefault("filename") ?? "";
        return known.ContainsKey("filename") || source == ":memory:" || Path.GetExtension(source).ToLowerInvariant() is ".db" or ".db3" or ".sqlite" or ".sqlite3" || File.Exists(source) ? DatabaseKind.Sqlite
            : source.Contains(":1521", StringComparison.Ordinal) || source.Contains('/', StringComparison.Ordinal) || source.Contains("(description", StringComparison.OrdinalIgnoreCase) ? DatabaseKind.Oracle
            : known.GetValueOrDefault("port") is "3306" or "4000" || MySqlWords.Any(known.ContainsKey) ? DatabaseKind.MySql
            : PostgresWords.Any(known.ContainsKey) ? DatabaseKind.PostgreSql
            : SqlServerWords.Any(known.ContainsKey) ? DatabaseKind.SqlServer
            : throw new CommandException($"It is not clear which database this is. Add --provider {Providers}.");
    }

    private static string MySqlAddress(Uri address)
    {
        var user = address.UserInfo.Split(':', 2);
        var builder = new MySqlConnectionStringBuilder { Server = address.Host, Port = address.Port < 0 ? 3306 : (uint)address.Port, UserID = Uri.UnescapeDataString(user[0]) };
        if (user.Length > 1)
        {
            builder.Password = Uri.UnescapeDataString(user[1]);
        }

        builder.Database = Uri.UnescapeDataString(address.AbsolutePath.TrimStart('/'));
        foreach (var pair in address.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries).Select(pair => pair.Split('=', 2)))
        {
            // Every hosting service has its own word for a required secure connection.
            switch (pair[0].ToLowerInvariant().Replace("-", "", StringComparison.Ordinal))
            {
                case "sslmode":
                    builder.SslMode = Enum.Parse<MySqlSslMode>(pair[^1].Replace("-", "", StringComparison.Ordinal).Replace("_", "", StringComparison.Ordinal), ignoreCase: true);
                    break;
                case "ssl" or "tls" or "sslaccept" when pair[^1] is not ("false" or "0"):
                    builder.SslMode = MySqlSslMode.Required;
                    break;
            }
        }

        return builder.ConnectionString;
    }

    /// <summary>Reads the address form that many hosting services hand out.</summary>
    private static string PostgresAddress(Uri address)
    {
        var user = address.UserInfo.Split(':', 2);
        var builder = new NpgsqlConnectionStringBuilder { Host = address.Host, Port = address.IsDefaultPort || address.Port < 0 ? 5432 : address.Port };
        if (user[0].Length > 0)
        {
            builder.Username = Uri.UnescapeDataString(user[0]);
        }

        if (user.Length > 1)
        {
            builder.Password = Uri.UnescapeDataString(user[1]);
        }

        if (address.AbsolutePath.Length > 1)
        {
            builder.Database = Uri.UnescapeDataString(address.AbsolutePath[1..]);
        }

        foreach (var pair in address.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries).Select(pair => pair.Split('=', 2)))
        {
            var value = Uri.UnescapeDataString(pair.Length > 1 ? pair[1] : "");
            switch (pair[0].ToLowerInvariant())
            {
                case "sslmode":
                    builder.SslMode = Enum.Parse<SslMode>(value.Replace("-", "", StringComparison.Ordinal), ignoreCase: true);
                    break;
                case "channel_binding":
                    builder.ChannelBinding = Enum.Parse<ChannelBinding>(value, ignoreCase: true);
                    break;
                case "options":
                    builder.Options = value;
                    break;
            }
        }

        return builder.ConnectionString;
    }
}
