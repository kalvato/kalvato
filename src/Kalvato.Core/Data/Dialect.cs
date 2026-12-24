using System.Data.Common;
using System.Globalization;

namespace Kalvato.Data;

/// <summary>The differences between PostgreSQL and SQL Server that Kalvato needs.</summary>
internal abstract class Dialect
{
    public static readonly Dialect PostgreSql = new PostgreSqlDialect();

    public static readonly Dialect SqlServer = new SqlServerDialect();

    /// <summary>Recognizes the database from its connection, so that Kalvato does not depend on a driver.</summary>
    public static Dialect For(DbConnection connection) => connection.GetType().Name switch
    {
        "NpgsqlConnection" => PostgreSql,
        "SqlConnection" => SqlServer,
        var name => throw new KalvatoConfigurationException($"Kalvato supports PostgreSQL and SQL Server, not {name}."),
    };

    public abstract string Quote(string name);

    public string Table(string? schema, string table) => schema is null ? Quote(table) : $"{Quote(schema)}.{Quote(table)}";

    public abstract string EstimateSql { get; }

    public abstract string LockSql(string table, string where);

    public async Task<long?> EstimateAsync(DbConnection connection, DbTransaction? transaction, string? schema, string table, CancellationToken cancellationToken)
    {
        await using var command = Command(connection, transaction, EstimateSql, [Table(schema, table)]);
        var value = await command.ExecuteScalarAsync(cancellationToken);
        return value is null or DBNull || Convert.ToInt64(value, CultureInfo.InvariantCulture) is < 0 ? null : Convert.ToInt64(value, CultureInfo.InvariantCulture);
    }

    /// <summary>Creates a command. Values become the parameters @p0, @p1 and so on.</summary>
    public static DbCommand Command(DbConnection connection, DbTransaction? transaction, string sql, IReadOnlyList<object?> values)
    {
        var command = connection.CreateCommand();
        command.CommandText = sql;
        command.Transaction = transaction;
        for (var index = 0; index < values.Count; index++)
        {
            var parameter = command.CreateParameter();
            parameter.ParameterName = "p" + index.ToString(CultureInfo.InvariantCulture);
            parameter.Value = values[index] ?? DBNull.Value;

            // SQL Server otherwise reads DateTime as the older, less exact type.
            if (values[index] is DateTime && connection.GetType().Name == "SqlConnection")
            {
                parameter.DbType = System.Data.DbType.DateTime2;
            }

            command.Parameters.Add(parameter);
        }

        return command;
    }

    /// <summary>Turns a database error into a message for the user, or returns null when the user cannot do anything about it.</summary>
    public static KalvatoException? Explain(Exception error)
    {
        for (var current = error; current is not null; current = current.InnerException)
        {
            if (current is not DbException database)
            {
                continue;
            }

            var number = database.GetType().GetProperty("Number")?.GetValue(database) as int?;
            return (database.SqlState, number) switch
            {
                ("23505", _) or (_, 2601 or 2627) => new(FailureReason.Conflict, "Another record already has this value."),
                ("23503", _) or (_, 547) => new(FailureReason.Conflict, "Other records depend on this one, or a linked record no longer exists."),
                ("23502", _) or (_, 515) => new(FailureReason.Invalid, "A required value is missing."),
                ("23514", _) => new(FailureReason.Invalid, "The database refused a value."),
                ("22001", _) or (_, 2628 or 8152) => new(FailureReason.Invalid, "A value is too long."),
                ("22003", _) or (_, 8115) => new(FailureReason.Invalid, "A number is too large."),
                ("40001" or "40P01", _) or (_, 1205) => new(FailureReason.Conflict, "Someone else is changing the same data. Try again."),
                _ => null,
            };
        }

        return null;
    }

    private sealed class PostgreSqlDialect : Dialect
    {
        public override string EstimateSql => "select c.reltuples::bigint from pg_class c where c.oid = to_regclass(@p0)";

        public override string Quote(string name) => $"\"{name.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";

        public override string LockSql(string table, string where) => $"select 1 from {table} where {where} for update";
    }

    private sealed class SqlServerDialect : Dialect
    {
        public override string EstimateSql => "select sum(rows) from sys.partitions where object_id = object_id(@p0) and index_id in (0, 1)";

        public override string Quote(string name) => $"[{name.Replace("]", "]]", StringComparison.Ordinal)}]";

        public override string LockSql(string table, string where) => $"select 1 from {table} with (updlock, holdlock) where {where}";
    }
}
