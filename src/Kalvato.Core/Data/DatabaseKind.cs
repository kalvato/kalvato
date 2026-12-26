namespace Kalvato.Data;

/// <summary>The kinds of databases that speak SQL and that Kalvato knows.</summary>
public enum DatabaseKind
{
    /// <summary>PostgreSQL, and services built on it, such as Supabase.</summary>
    PostgreSql,

    /// <summary>SQL Server and Azure SQL.</summary>
    SqlServer,

    /// <summary>MySQL and MariaDB.</summary>
    MySql,

    /// <summary>Oracle Database 12.2 or later.</summary>
    Oracle,

    /// <summary>SQLite.</summary>
    Sqlite,
}
