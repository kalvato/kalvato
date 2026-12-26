using System.Data.Common;
using Kalvato.Sql;

namespace Kalvato;

/// <summary>Connects a panel to PostgreSQL, SQL Server, MySQL, MariaDB, Oracle or SQLite without EF Core.</summary>
public static class KalvatoSqlExtensions
{
    /// <summary>Reads and writes with SQL. Tables, keys and links come from the database itself.</summary>
    /// <param name="panel">The panel.</param>
    /// <param name="connect">Creates a closed connection: NpgsqlConnection, SqlConnection, MySqlConnection of MySqlConnector, OracleConnection or SqliteConnection.</param>
    /// <param name="configure">Changes which schemas are read.</param>
    public static PanelBuilder AddSql(this PanelBuilder panel, Func<IServiceProvider, DbConnection> connect, Action<SqlOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(panel);
        ArgumentNullException.ThrowIfNull(connect);
        var options = new SqlOptions();
        configure?.Invoke(options);
        panel.Providers.Add(new SqlDataProvider(connect, options));
        return panel;
    }
}

/// <summary>Settings for a SQL database.</summary>
public sealed class SqlOptions
{
    /// <summary>The schemas to read. When empty, all of them are read.</summary>
    public ISet<string> Schemas { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>Shows everything but changes nothing, whatever the user may do.</summary>
    public bool ReadOnly { get; set; }
}
