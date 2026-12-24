using System.Data.Common;
using Kalvato.Sql;
using Microsoft.Data.SqlClient;
using Npgsql;

namespace Kalvato.Cli;

/// <summary>The database the user pointed at.</summary>
internal sealed class Database
{
    public const string Variable = "KALVATO_CONNECTION";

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
            if (text.StartsWith("postgres://", StringComparison.OrdinalIgnoreCase) || text.StartsWith("postgresql://", StringComparison.OrdinalIgnoreCase))
            {
                (IsPostgres, text) = (true, FromAddress(text));
            }
            else
            {
                IsPostgres = provider?.ToLowerInvariant() switch
                {
                    "postgres" or "postgresql" or "npgsql" => true,
                    "sqlserver" or "mssql" => false,
                    null => Guess(text),
                    _ => throw new CommandException($"--provider must be postgres or sqlserver, not '{provider}'."),
                };
            }

            if (IsPostgres)
            {
                var builder = new NpgsqlConnectionStringBuilder(text) { ApplicationName = "Kalvato" };
                (_text, Name, Server) = (builder.ConnectionString, builder.Database ?? builder.Username ?? "postgres", builder.Host ?? "localhost");
            }
            else
            {
                var builder = new SqlConnectionStringBuilder(text) { ApplicationName = "Kalvato" };
                (_text, Name, Server) = (builder.ConnectionString, builder.InitialCatalog is { Length: > 0 } name ? name : "master", builder.DataSource);
            }
        }
        catch (Exception problem) when (problem is ArgumentException or FormatException or KeyNotFoundException or UriFormatException)
        {
            // The drivers repeat parts of the text in their messages, so those are not shown: they may hold the password.
            throw new CommandException("The connection string is not valid. Check it for typing mistakes, or set --provider postgres or --provider sqlserver.");
        }
    }

    public bool IsPostgres { get; }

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
                "  Server=localhost;Database=shop;Integrated Security=true;TrustServerCertificate=true");
        }

        return new Database(text, arguments.Get("provider"), arguments.All("schema"));
    }

    public DbConnection Connect() => IsPostgres ? new NpgsqlConnection(_text) : new SqlConnection(_text);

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

    private static bool Guess(string text)
    {
        var words = new DbConnectionStringBuilder { ConnectionString = text }.Keys.Cast<string>()
            .Select(key => key.Replace(" ", "", StringComparison.Ordinal).Replace("_", "", StringComparison.Ordinal).ToLowerInvariant()).ToList();
        return words.Exists(PostgresWords.Contains) ? true
            : words.Exists(SqlServerWords.Contains) ? false
            : throw new CommandException("It is not clear which database this is. Add --provider postgres or --provider sqlserver.");
    }

    /// <summary>Reads the address form that many hosting services hand out.</summary>
    private static string FromAddress(string text)
    {
        var address = new Uri(text);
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
