using System.Data.Common;
using System.Globalization;

namespace Kalvato.Data;

/// <summary>What Kalvato needs to know about a database: how it writes names, pages, dates and the statements that differ.</summary>
internal abstract partial class Dialect
{
    public static readonly Dialect PostgreSql = new PostgreSqlDialect();

    public static readonly Dialect SqlServer = new SqlServerDialect();

    public static readonly Dialect MySql = new MySqlDialect();

    public static readonly Dialect Oracle = new OracleDialect();

    public static readonly Dialect Sqlite = new SqliteDialect();

    /// <summary>Recognizes the database from its connection, so that Kalvato does not depend on a driver.</summary>
    public static Dialect For(DbConnection connection) => connection.GetType().Name switch
    {
        "NpgsqlConnection" => PostgreSql,
        "SqlConnection" => SqlServer,
        "MySqlConnection" => MySql,
        "OracleConnection" => Oracle,
        "SqliteConnection" => Sqlite,
        var name => throw new KalvatoConfigurationException($"Kalvato supports PostgreSQL, SQL Server, MySQL, MariaDB, Oracle and SQLite, not {name}."),
    };

    public static Dialect For(DatabaseKind kind) => kind switch
    {
        DatabaseKind.PostgreSql => PostgreSql,
        DatabaseKind.SqlServer => SqlServer,
        DatabaseKind.MySql => MySql,
        DatabaseKind.Oracle => Oracle,
        DatabaseKind.Sqlite => Sqlite,
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    public abstract DatabaseKind Kind { get; }

    public abstract string Quote(string name);

    public string Table(string? schema, string table) => schema is null ? Quote(table) : $"{Quote(schema)}.{Quote(table)}";

    /// <summary>Asks for the size of a table without counting it. Null when the database does not know.</summary>
    public abstract string? EstimateSql { get; }

    public abstract string LockSql(string table, string where);

    public async Task<long?> EstimateAsync(DbConnection connection, DbTransaction? transaction, string? schema, string table, CancellationToken cancellationToken)
    {
        if (EstimateSql is not { } sql)
        {
            return null;
        }

        await using var command = Command(connection, transaction, sql, EstimateValues(schema, table));
        var value = await command.ExecuteScalarAsync(cancellationToken);
        return value is null or DBNull || Convert.ToInt64(value, CultureInfo.InvariantCulture) is < 0 ? null : Convert.ToInt64(value, CultureInfo.InvariantCulture);
    }

    protected virtual object?[] EstimateValues(string? schema, string table) => [Table(schema, table)];

    /// <summary>Creates a command. Values become the parameters @p0, @p1 and so on.</summary>
    public static DbCommand Command(DbConnection connection, DbTransaction? transaction, string sql, IReadOnlyList<object?> values)
    {
        var command = connection.CreateCommand();
        command.CommandText = sql;
        command.Transaction = transaction;
        For(connection).Fill(command, values);
        return command;
    }

    protected virtual void Fill(DbCommand command, IReadOnlyList<object?> values)
    {
        for (var index = 0; index < values.Count; index++)
        {
            var parameter = command.CreateParameter();
            parameter.ParameterName = "p" + index.ToString(CultureInfo.InvariantCulture);
            parameter.Value = values[index] ?? DBNull.Value;

            // SQL Server otherwise reads DateTime as the older, less exact type.
            if (values[index] is DateTime && Kind == DatabaseKind.SqlServer)
            {
                parameter.DbType = System.Data.DbType.DateTime2;
            }

            command.Parameters.Add(parameter);
        }
    }

    /// <summary>Prepares a value for the column that it is compared with or stored in.</summary>
    public virtual object? Value(object? value, PropertyModel? property) => value;

    /// <summary>Reads one value of a row as the driver gives it.</summary>
    public virtual object? Read(DbDataReader reader, int index, Type type) => reader.GetValue(index);

    /// <summary>True when an insert gives its key back in parameters called k0, k1 and so on, and not as a row.</summary>
    public virtual bool ReturnsParameters => false;

    /// <summary>Adds the parameters for the key, runs the insert and returns the key.</summary>
    public static async Task<object?[]> InsertAsync(DbCommand command, IReadOnlyList<Type> types, CancellationToken cancellationToken)
    {
        var keys = new List<DbParameter>();
        foreach (var type in types)
        {
            var key = command.CreateParameter();
            key.ParameterName = "k" + keys.Count.ToString(CultureInfo.InvariantCulture);
            key.Direction = System.Data.ParameterDirection.Output;
            (key.DbType, key.Size) = type == typeof(Guid) || type == typeof(byte[]) ? (System.Data.DbType.Binary, 2000)
                : type == typeof(DateTime) || type == typeof(DateOnly) ? (System.Data.DbType.DateTime, 0)
                : type == typeof(string) || type.IsEnum ? (System.Data.DbType.String, 2000)
                : (System.Data.DbType.Decimal, 0);
            command.Parameters.Add(key);
            keys.Add(key);
        }

        await command.ExecuteNonQueryAsync(cancellationToken);
        return [.. keys.Zip(types, (key, type) => DatabaseValue.Read(key.Value, type))];
    }

    /// <summary>The most values that a list after "in" can have.</summary>
    public virtual int MostInList => int.MaxValue;

    /// <summary>True when an empty text and no text are the same, as in Oracle.</summary>
    public virtual bool EmptyIsNull => false;

    /// <summary>True when a statement only failed because nobody waits for it any more. Each driver reports that with an error of its own.</summary>
    public static bool IsCancelled(Exception error, CancellationToken cancellationToken) =>
        cancellationToken.IsCancellationRequested && error is not (OperationCanceledException or KalvatoException or KalvatoConfigurationException);

    /// <summary>Turns a database error into a message for the user, or returns null when the user cannot do anything about it.</summary>
    public static KalvatoException? Explain(Exception error)
    {
        for (var current = error; current is not null; current = current.InnerException)
        {
            if (current is not DbException database)
            {
                continue;
            }

            return Reason(database) switch
            {
                Problem.Duplicate => new(FailureReason.Conflict, "Another record already has this value.", database),
                Problem.Linked => new(FailureReason.Conflict, "Other records depend on this one, or a linked record no longer exists.", database),
                Problem.Missing => new(FailureReason.Invalid, "A required value is missing.", database),
                Problem.Refused => new(FailureReason.Invalid, "The database refused a value.", database),
                Problem.TooLong => new(FailureReason.Invalid, "A value is too long.", database),
                Problem.TooLarge => new(FailureReason.Invalid, "A number is too large.", database),
                Problem.Busy => new(FailureReason.Conflict, "Someone else is changing the same data. Try again.", database),
                _ => null,
            };
        }

        return null;
    }

    /// <summary>What went wrong, in the same words for every database.</summary>
    internal enum Problem
    {
        Unknown,
        Duplicate,
        Linked,
        Missing,
        Refused,
        TooLong,
        TooLarge,
        Busy,
        Exists,
    }

    internal static Problem Reason(DbException error)
    {
        int Code(string property) => error.GetType().GetProperty(property)?.GetValue(error) as int? ?? 0;
        return error.GetType().Name switch
        {
            "MySqlException" => Code("Number") switch
            {
                1062 or 1586 => Problem.Duplicate,
                1216 or 1217 or 1451 or 1452 => Problem.Linked,
                1048 or 1364 => Problem.Missing,
                1265 or 1366 or 3819 or 4025 => Problem.Refused,
                1406 => Problem.TooLong,
                1264 or 1690 => Problem.TooLarge,
                1205 or 1213 => Problem.Busy,
                1050 or 1060 or 1061 => Problem.Exists,
                _ => Problem.Unknown,
            },
            "SqliteException" => (Code("SqliteErrorCode"), Code("SqliteExtendedErrorCode")) switch
            {
                (_, 1555 or 2067 or 2579) => Problem.Duplicate,
                (_, 787 or 1811) => Problem.Linked,
                (_, 1299) => Problem.Missing,
                (19 or 20, _) => Problem.Refused,
                (5 or 6, _) => Problem.Busy,
                _ => Problem.Unknown,
            },
            "OracleException" => Code("Number") switch
            {
                1 => Problem.Duplicate,
                2291 or 2292 => Problem.Linked,
                1400 or 1407 => Problem.Missing,
                2290 or 32795 or 1722 or 1839 or 1843 => Problem.Refused,
                12899 => Problem.TooLong,
                1438 or 1426 => Problem.TooLarge,
                54 or 60 or 8177 => Problem.Busy,
                955 or 1408 or 1430 => Problem.Exists,
                _ => Problem.Unknown,
            },
            "SqlException" => Code("Number") switch
            {
                2601 or 2627 => Problem.Duplicate,
                547 => Problem.Linked,
                515 => Problem.Missing,
                2628 or 8152 => Problem.TooLong,
                8115 => Problem.TooLarge,
                1205 => Problem.Busy,
                _ => Problem.Unknown,
            },
            _ => error.SqlState switch
            {
                "23505" => Problem.Duplicate,
                "42P06" or "42P07" or "42701" or "42710" => Problem.Exists,
                "23503" => Problem.Linked,
                "23502" => Problem.Missing,
                "23514" => Problem.Refused,
                "22001" => Problem.TooLong,
                "22003" => Problem.TooLarge,
                "40001" or "40P01" => Problem.Busy,
                _ => Problem.Unknown,
            },
        };
    }

    /// <summary>Limits a statement to some rows. The numbers are the names of parameters.</summary>
    public abstract string Page(string order, string? take, string? skip);

    /// <summary>Orders by a total, highest first, with missing totals at the end.</summary>
    public abstract string Highest(string total);

    /// <summary>Compares text without case. The pattern is the name of a parameter.</summary>
    public virtual string Like(string column, PropertyModel? property, string pattern) => $"{column} like {pattern} escape '|'";

    public virtual string EscapeLike(string text) =>
        text.Replace("|", "||", StringComparison.Ordinal).Replace("%", "|%", StringComparison.Ordinal).Replace("_", "|_", StringComparison.Ordinal);

    /// <summary>Prepares a column for comparing, sorting and totals.</summary>
    public virtual string Comparable(string column, PropertyModel property) => column;

    /// <summary>Reads a value of a type that the driver does not know as text.</summary>
    public abstract string AsText(string column);

    /// <summary>Turns a date into the first day of its day, month or year.</summary>
    public abstract string Unit(string column, DateUnit unit, bool isUtc);

    /// <summary>Adds whole numbers up without running out of digits.</summary>
    public virtual string SumOfWhole(string column) => $"cast(sum(cast({column} as bigint)) as bigint)";

    /// <summary>Turns a date that is kept as text into a date, before it is grouped.</summary>
    public virtual string AsDate(string column, PropertyModel property) => column;

    public abstract string AverageOfWhole(string column);

    public virtual string Average(string column) => $"avg({column})";

    /// <summary>Writes a parameter that is compared with a column or stored in it.</summary>
    public virtual string Parameter(string name, PropertyModel? property) => name;

    /// <summary>Adds a row and returns its key.</summary>
    public abstract string Insert(string table, EntityModel entity, IReadOnlyList<PropertyModel> properties, IReadOnlyList<string> parameters, bool keepKey);

    /// <summary>True when an insert cannot tell which GUID the database made, so that Kalvato has to make it.</summary>
    public virtual bool NeedsGuidKeys => false;

    /// <summary>Removes rows of a join table.</summary>
    /// <param name="table">The join table.</param>
    /// <param name="source">Both linked tables, named a and b.</param>
    /// <param name="keys">Finds the two linked rows.</param>
    /// <param name="pairs">The quoted columns of the join table, and the columns they are equal to.</param>
    public virtual string Unlink(string table, string source, string keys, IReadOnlyList<(string Column, string Value)> pairs) =>
        $"delete from {table} where exists (select 1 from {source} where {keys} and {string.Join(" and ", pairs.Select(pair => $"{table}.{pair.Column} = {pair.Value}"))})";

    /// <summary>The value true, as a statement writes it.</summary>
    public virtual string True => "1";

    /// <summary>What follows a select that reads no table.</summary>
    public virtual string FromNothing => "";

    /// <summary>False when the tables of Kalvato have the prefix kalvato_ instead of a schema.</summary>
    protected virtual bool HasSchemas => false;

    /// <summary>False when creating a table ends the transaction.</summary>
    public virtual bool KeepsTablesInTransaction => true;

    /// <summary>False when a command holds one statement only, and an insert one row only.</summary>
    public virtual bool TakesMany => true;

    /// <summary>Returns something when the tables of Kalvato exist.</summary>
    public abstract string StoreExists { get; }

    /// <summary>Makes other servers wait while this one creates the tables. Null when the transaction does that already.</summary>
    public virtual string? StoreLock => null;

    /// <summary>Lets other servers go on. Null when the end of the transaction does that already.</summary>
    public virtual string? StoreUnlock => null;

    /// <summary>The type of a column in the tables of Kalvato.</summary>
    /// <param name="kind">uuid, string, text, bool, time, int, long or serial.</param>
    /// <param name="length">For string, how long the text can be.</param>
    /// <param name="key">What follows a primary key, or nothing.</param>
    public abstract string? StoreType(string kind, string length, string key);

    /// <summary>Changes a statement on the tables of Kalvato to the way this database writes it.</summary>
    public virtual string Store(string sql) => HasSchemas ? sql : sql.Replace("create schema kalvato;", "", StringComparison.Ordinal)
        .Replace("kalvato.", "kalvato_", StringComparison.Ordinal).Replace("index ix_", "index ix_kalvato_", StringComparison.Ordinal);

    public virtual string StoreInsert(string table, string columns, string values) => $"insert into {table} ({columns}) values ({values}) returning id";

    protected virtual object? StoreValue(object? value) => value;

    public DbCommand StoreCommand(DbConnection connection, DbTransaction? transaction, string sql, IReadOnlyList<object?> values) =>
        Command(connection, transaction, Store(sql), [.. values.Select(StoreValue)]);

    protected static string Limit(string order, string? take, string? skip, string all) =>
        order + (take is not null ? $" limit {take}" : skip is not null ? all : "") + (skip is not null ? $" offset {skip}" : "");

    private static string Columns(IEnumerable<PropertyModel> properties, Dialect dialect) => string.Join(", ", properties.Select(property => dialect.Quote(property.Column!)));

    private static IEnumerable<PropertyModel> Keys(EntityModel entity) => entity.Key.Select(name => entity.FindProperty(name)!);

    private sealed class PostgreSqlDialect : Dialect
    {
        private static readonly HashSet<string> Plain =
            ["text", "character varying", "integer", "bigint", "smallint", "boolean", "uuid", "numeric", "double precision", "real", "date", "timestamp with time zone", "timestamp without time zone", "time without time zone", "interval", "bytea"];

        public override DatabaseKind Kind => DatabaseKind.PostgreSql;

        public override string True => "true";

        protected override bool HasSchemas => true;

        /// <summary>
        /// A connection remembers that a schema is missing, and to_regclass believes it even after another server created the schema.
        /// The list of tables always shows what is there now.
        /// </summary>
        public override string StoreExists => "select 1 from pg_catalog.pg_tables where schemaname = 'kalvato' and tablename = 'version'";

        public override string StoreLock => "select pg_advisory_xact_lock(7215309441)";

        public override string? StoreType(string kind, string length, string key) => kind switch
        {
            "uuid" or "text" or "int" => kind,
            "string" => $"varchar({length})",
            "bool" => "boolean",
            "time" => "timestamptz",
            "long" => "bigint",
            "serial" => "bigserial",
            _ => null,
        } is { } type ? type + key : null;

        public override string EstimateSql => "select c.reltuples::bigint from pg_class c where c.oid = to_regclass(@p0)";

        public override string Quote(string name) => $"\"{name.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";

        public override string LockSql(string table, string where) => $"select 1 from {table} where {where} for update";

        public override string Page(string order, string? take, string? skip) => Limit(order, take, skip, "");

        public override string Highest(string total) => $" order by {total} desc nulls last";

        public override string Like(string column, PropertyModel? property, string pattern) =>
            $"{column}{(property?.ColumnType is "text" or "character varying" ? "" : "::text")} ilike {pattern} escape '|'";

        public override string AsText(string column) => $"{column}::text";

        public override string Unit(string column, DateUnit unit, bool isUtc) =>
            $"date_trunc('{unit.ToString().ToLowerInvariant()}', {column}{(isUtc ? " at time zone 'UTC'" : "")})::date";

        public override string AverageOfWhole(string column) => $"avg(cast({column} as double precision))";

        // PostgreSQL does not compare text with enums, json and similar types unless it is told what the text means.
        public override string Parameter(string name, PropertyModel? property) =>
            property is { ColumnType: { } type } && (property.EnumValues is not null || !Plain.Contains(type)) ? $"cast({name} as {type})" : name;

        public override string Insert(string table, EntityModel entity, IReadOnlyList<PropertyModel> properties, IReadOnlyList<string> parameters, bool keepKey) =>
            $"insert into {table} {(properties.Count == 0 ? "default values" : $"({Columns(properties, this)}) {(keepKey ? "overriding system value " : "")}values ({string.Join(", ", parameters)})")} returning {Columns(Keys(entity), this)}";

        public override string Unlink(string table, string source, string keys, IReadOnlyList<(string Column, string Value)> pairs) =>
            $"delete from {table} j using {source} where {keys} and {string.Join(" and ", pairs.Select(pair => $"j.{pair.Column} = {pair.Value}"))}";
    }

    private sealed class SqlServerDialect : Dialect
    {
        public override DatabaseKind Kind => DatabaseKind.SqlServer;

        protected override bool HasSchemas => true;

        public override string StoreExists => "select object_id('kalvato.version')";

        public override string StoreLock => "exec sp_getapplock @Resource = 'kalvato', @LockMode = 'Exclusive', @LockTimeout = 30000";

        public override string? StoreType(string kind, string length, string key) => kind switch
        {
            "uuid" => "uniqueidentifier",
            "string" => $"nvarchar({length})",
            "text" => "nvarchar(max)",
            "bool" => "bit",
            "time" => "datetime2(3)",
            "int" => "int",
            "long" => "bigint",
            "serial" => "bigint identity(1,1)",
            _ => null,
        } is { } type ? type + key : null;

        // SQL Server wants a new schema to be alone in its batch.
        public override string Store(string sql) => sql.Replace("create schema kalvato;", "exec('create schema kalvato');", StringComparison.Ordinal);

        public override string StoreInsert(string table, string columns, string values) => $"insert into {table} ({columns}) output inserted.id values ({values})";

        public override string EstimateSql => "select sum(rows) from sys.partitions where object_id = object_id(@p0) and index_id in (0, 1)";

        public override string Quote(string name) => $"[{name.Replace("]", "]]", StringComparison.Ordinal)}]";

        public override string LockSql(string table, string where) => $"select 1 from {table} with (updlock, holdlock) where {where}";

        public override string Page(string order, string? take, string? skip) =>
            $"{(order.Length == 0 ? " order by (select null)" : order)} offset {skip ?? "0"} rows{(take is null ? "" : $" fetch next {take} rows only")}";

        public override string Highest(string total) => $" order by {total} desc";

        public override string EscapeLike(string text) => base.EscapeLike(text).Replace("[", "|[", StringComparison.Ordinal);

        public override string AsText(string column) => $"convert(nvarchar(max), {column})";

        public override string Unit(string column, DateUnit unit, bool isUtc) => unit switch
        {
            DateUnit.Day => $"cast({column} as date)",
            DateUnit.Month => $"datefromparts(year({column}), month({column}), 1)",
            _ => $"datefromparts(year({column}), 1, 1)",
        };

        public override string AverageOfWhole(string column) => $"avg(cast({column} as float))";

        // A parameter is wide text. Without the cast, SQL Server would not use the index of a narrow column.
        public override string Parameter(string name, PropertyModel? property) =>
            property?.ColumnType is { } type && (type.StartsWith("varchar", StringComparison.Ordinal) || type.StartsWith("char", StringComparison.Ordinal)) ? $"cast({name} as {type})" : name;

        // OUTPUT without INTO fails on tables with triggers, so the key goes through a table variable.
        public override string Insert(string table, EntityModel entity, IReadOnlyList<PropertyModel> properties, IReadOnlyList<string> parameters, bool keepKey)
        {
            var types = string.Join(", ", Keys(entity).Select((key, index) => $"k{index} {key.ColumnType}{(key.ColumnType is "decimal" or "numeric" ? $"(38, {key.Scale ?? 0})" : "")}"));
            var into = $"output {string.Join(", ", Keys(entity).Select(key => $"inserted.{Quote(key.Column!)}"))} into @keys";
            var insert = properties.Count == 0
                ? $"insert into {table} {into} default values"
                : $"insert into {table} ({Columns(properties, this)}) {into} values ({string.Join(", ", parameters)})";
            return $"declare @keys table ({types}); {insert}; select * from @keys;";
        }

        public override string Unlink(string table, string source, string keys, IReadOnlyList<(string Column, string Value)> pairs) =>
            $"delete j from {table} j join ({source}) on {string.Join(" and ", pairs.Select(pair => $"j.{pair.Column} = {pair.Value}"))} where {keys}";
    }

    /// <summary>MySQL, MariaDB and databases that speak the same language, such as TiDB.</summary>
    private sealed class MySqlDialect : Dialect
    {
        public override DatabaseKind Kind => DatabaseKind.MySql;

        public override string FromNothing => " from dual";

        public override bool KeepsTablesInTransaction => false;

        public override string StoreExists => "select 1 from information_schema.tables where table_schema = database() and table_name = 'kalvato_version'";

        public override string StoreLock => "select get_lock('kalvato', 30)";

        public override string StoreUnlock => "select release_lock('kalvato')";

        public override string? StoreType(string kind, string length, string key) => kind switch
        {
            "uuid" => "char(36)",
            "string" => $"varchar({length})",
            "text" => "longtext",
            "bool" => "boolean",
            "time" => "datetime(6)",
            "int" => "int",
            "long" => "bigint",
            "serial" => "bigint auto_increment",
            _ => null,
        } is { } type ? type + key : null;

        // Names and keys must differ when only their case differs, whatever the database usually does.
        public override string Store(string sql) => base.Store(sql).Replace("\n);", "\n) default charset = utf8mb4 collate = utf8mb4_bin;", StringComparison.Ordinal);

        public override string StoreInsert(string table, string columns, string values) => $"insert into {table} ({columns}) values ({values}); select last_insert_id()";

        // A connection string can ask for binary GUIDs, so the text is written here.
        protected override object? StoreValue(object? value) => value is Guid id ? id.ToString() : value;

        public override string EstimateSql => "select table_rows from information_schema.tables where table_schema = database() and table_name = @p0";

        protected override object?[] EstimateValues(string? schema, string table) => [table];

        public override string Quote(string name) => $"`{name.Replace("`", "``", StringComparison.Ordinal)}`";

        public override string LockSql(string table, string where) => $"select 1 from {table} where {where} for update";

        // There is no way to skip rows without a limit, so the limit is the largest number there is.
        public override string Page(string order, string? take, string? skip) => Limit(order, take, skip, " limit 18446744073709551615");

        public override string Highest(string total) => $" order by {total} desc";

        public override string AsText(string column) => $"cast({column} as char)";

        // TiDB and some tables of MySQL tell capital letters apart.
        public override string Like(string column, PropertyModel? property, string pattern) => $"lower({column}) like lower({pattern}) escape '|'";

        public override string Unit(string column, DateUnit unit, bool isUtc) => unit switch
        {
            DateUnit.Day => $"cast({column} as date)",
            DateUnit.Month => $"cast(date_format({column}, '%Y-%m-01') as date)",
            _ => $"cast(date_format({column}, '%Y-01-01') as date)",
        };

        public override string SumOfWhole(string column) => $"cast(sum({column}) as signed)";

        public override string AverageOfWhole(string column) => $"avg({column}) + 0e0";

        public override bool NeedsGuidKeys => true;

        public override string Insert(string table, EntityModel entity, IReadOnlyList<PropertyModel> properties, IReadOnlyList<string> parameters, bool keepKey)
        {
            var keys = Keys(entity).Select(key => properties.ToList().FindIndex(property => property.Name == key.Name) is var index and >= 0 ? parameters[index] : "last_insert_id()");
            return $"insert into {table} ({Columns(properties, this)}) values ({string.Join(", ", parameters)}); select {string.Join(", ", keys)}";
        }
    }

    private sealed partial class OracleDialect : Dialect
    {
        /// <summary>A longer text has to be sent as a large object.</summary>
        private const int MostLetters = 1300;

        public override DatabaseKind Kind => DatabaseKind.Oracle;

        public override string FromNothing => " from dual";

        public override bool KeepsTablesInTransaction => false;

        public override bool TakesMany => false;

        public override bool ReturnsParameters => true;

        public override bool EmptyIsNull => true;

        public override int MostInList => 1000;

        public override string StoreExists => "select table_name from user_tables where table_name = 'KALVATO_VERSION'";

        public override string? StoreType(string kind, string length, string key) => kind switch
        {
            "uuid" => "varchar2(36)",
            "string" => $"nvarchar2({length})",
            "text" => "nclob",
            "bool" => "number(1)",
            "time" => "timestamp(6)",
            "int" => "number(10)",
            "long" => "number(19)",
            "serial" => "number(19) generated by default on null as identity",
            _ => null,
        } is { } type ? type + key : null;

        // Two column names are words of the language here. An empty text is the same as none, so no text column can demand one.
        public override string Store(string sql)
        {
            sql = base.Store(sql).Replace("version (number int ", "version (number number(10) ", StringComparison.Ordinal);
            sql = ReservedWords().Replace(sql, match => $"\"{match.Value.ToUpperInvariant()}\"");
            sql = RequiredText().Replace(sql, "$1");

            // Unlike coalesce, nvl lets the national character set meet the other one.
            return Tenant().Replace(sql, "coalesce(tenant, ' ') = coalesce($1, ' ')").Replace("coalesce(", "nvl(", StringComparison.Ordinal);
        }

        [System.Text.RegularExpressions.GeneratedRegex(@"\bresource\b|\bnumber\b(?!\()")]
        private static partial System.Text.RegularExpressions.Regex ReservedWords();

        [System.Text.RegularExpressions.GeneratedRegex(@"(nvarchar2\(\d+\)|nclob) not null")]
        private static partial System.Text.RegularExpressions.Regex RequiredText();

        [System.Text.RegularExpressions.GeneratedRegex(@"(?:coalesce\(tenant, ''\)|\btenant) = (@p\d+)")]
        private static partial System.Text.RegularExpressions.Regex Tenant();

        [System.Text.RegularExpressions.GeneratedRegex(@"@([pk])(\d+)\b")]
        private static partial System.Text.RegularExpressions.Regex Parameters();

        public override string StoreInsert(string table, string columns, string values) => $"insert into {table} ({columns}) values ({values}) returning id into @k0";

        protected override object? StoreValue(object? value) => value is Guid id ? id.ToString() : value;

        // The driver of Oracle has settings of its own, which only its own types have.
        protected override void Fill(DbCommand command, IReadOnlyList<object?> values)
        {
            Set(command, "BindByName", true);
            Set(command, "InitialLOBFetchSize", -1);
            var used = new SortedSet<int>();
            command.CommandText = Parameters().Replace(command.CommandText, match =>
            {
                if (match.Groups[1].Value == "p")
                {
                    used.Add(int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture));
                }

                return $":{match.Groups[1].Value}{match.Groups[2].Value}";
            });
            foreach (var index in used)
            {
                var parameter = command.CreateParameter();
                parameter.ParameterName = "p" + index.ToString(CultureInfo.InvariantCulture);
                parameter.Value = Value(values[index], null) ?? DBNull.Value;
                if (values[index] is string { Length: > MostLetters })
                {
                    var type = parameter.GetType().GetProperty("OracleDbType")!;
                    type.SetValue(parameter, Enum.Parse(type.PropertyType, "NClob"));
                }

                command.Parameters.Add(parameter);
            }
        }

        private static void Set(object target, string property, object value) => target.GetType().GetProperty(property)?.SetValue(target, value);

        public override object? Value(object? value, PropertyModel? property) => value switch
        {
            // Before version 23, true and false were numbers.
            bool flag when property?.ColumnType?.Equals("boolean", StringComparison.OrdinalIgnoreCase) != true || property is null => flag ? 1 : 0,
            Guid id when property?.ColumnType is { } type && type.Contains("char", StringComparison.OrdinalIgnoreCase) => id.ToString(),
            Guid id => id.ToByteArray(),
            // EF Core keeps a date or a time as text here.
            DateOnly date when property?.ColumnType?.Contains("char", StringComparison.OrdinalIgnoreCase) == true => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            TimeSpan time when property?.ColumnType?.Contains("char", StringComparison.OrdinalIgnoreCase) == true => TimeOnly.FromTimeSpan(time).ToString("HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture),
            DateOnly date => date.ToDateTime(TimeOnly.MinValue),
            _ => value,
        };

        public override object? Read(DbDataReader reader, int index, Type type)
        {
            // A division can have more digits than a decimal in .NET, and the driver would fail.
            Set(reader, "SuppressGetDecimalInvalidCastException", true);
            return type == typeof(DateTimeOffset) && !reader.IsDBNull(index) ? reader.GetFieldValue<DateTimeOffset>(index) : reader.GetValue(index);
        }

        public override string EstimateSql => "select num_rows from all_tables where owner = coalesce(@p0, sys_context('userenv', 'current_schema')) and table_name = @p1";

        protected override object?[] EstimateValues(string? schema, string table) => [schema, table];

        public override string Quote(string name) => $"\"{name}\"";

        public override string LockSql(string table, string where) => $"select 1 from {table} where {where} for update";

        public override string Page(string order, string? take, string? skip) =>
            order + (skip is null ? "" : $" offset {skip} rows") + (take is null ? "" : $" fetch next {take} rows only");

        public override string Highest(string total) => $" order by {total} desc nulls last";

        public override string Like(string column, PropertyModel? property, string pattern) => $"lower({column}) like lower({pattern}) escape '|'";

        // A large text cannot be sorted, grouped or compared, but its beginning can.
        public override string Comparable(string column, PropertyModel property) =>
            property.ColumnType?.EndsWith("clob", StringComparison.OrdinalIgnoreCase) == true ? $"to_nchar(substr({column}, 1, 1000))" : column;

        public override string AsText(string column) => $"to_char({column})";

        public override string Unit(string column, DateUnit unit, bool isUtc) => $"trunc({column}, '{unit switch { DateUnit.Day => "DD", DateUnit.Month => "MM", _ => "YYYY" }}')";

        public override string AsDate(string column, PropertyModel property) =>
            property.ColumnType?.Contains("char", StringComparison.OrdinalIgnoreCase) == true ? $"to_date(substr({column}, 1, 10), 'YYYY-MM-DD')" : column;

        public override string SumOfWhole(string column) => $"sum({column})";

        public override string AverageOfWhole(string column) => $"cast(avg({column}) as binary_double)";

        public override string Average(string column) => $"round(avg({column}), 10)";

        public override string Insert(string table, EntityModel entity, IReadOnlyList<PropertyModel> properties, IReadOnlyList<string> parameters, bool keepKey)
        {
            var keys = Keys(entity).ToList();
            var (columns, values) = properties.Count == 0 ? (Columns(keys, this), string.Join(", ", keys.Select(_ => "default"))) : (Columns(properties, this), string.Join(", ", parameters));
            return $"insert into {table} ({columns}) values ({values}) returning {Columns(keys, this)} into {string.Join(", ", keys.Select((_, index) => $"@k{index}"))}";
        }
    }

    private sealed class SqliteDialect : Dialect
    {
        public override DatabaseKind Kind => DatabaseKind.Sqlite;

        public override string StoreExists => "select name from sqlite_master where type = 'table' and name = 'kalvato_version'";

        public override string? StoreType(string kind, string length, string key) => kind switch
        {
            "serial" => $"integer{key} autoincrement",
            "bool" or "int" or "long" => "integer" + key,
            "uuid" or "string" or "text" or "time" => "text" + key,
            _ => null,
        };

        public override string? EstimateSql => null;

        public override string Quote(string name) => $"\"{name.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";

        // A transaction that writes already has the whole file for itself.
        public override string LockSql(string table, string where) => $"select 1 from {table} where {where}";

        public override string Page(string order, string? take, string? skip) => Limit(order, take, skip, " limit -1");

        public override string Highest(string total) => $" order by {total} desc";

        // EF Core keeps decimals as text, and as text 9 comes after 10.
        public override string Comparable(string column, PropertyModel property) =>
            property.Type == typeof(decimal) && property.ColumnType is { } type && (type.Contains("text", StringComparison.Ordinal) || type.Contains("char", StringComparison.Ordinal))
                ? $"cast({column} as real)" : column;

        public override string AsText(string column) => $"cast({column} as text)";

        public override string Unit(string column, DateUnit unit, bool isUtc) => unit switch
        {
            DateUnit.Day => $"strftime('%Y-%m-%d', {column})",
            DateUnit.Month => $"strftime('%Y-%m-01', {column})",
            _ => $"strftime('%Y-01-01', {column})",
        };

        public override string SumOfWhole(string column) => $"sum({column})";

        public override string AverageOfWhole(string column) => $"avg({column})";

        public override string Insert(string table, EntityModel entity, IReadOnlyList<PropertyModel> properties, IReadOnlyList<string> parameters, bool keepKey) =>
            $"insert into {table} {(properties.Count == 0 ? "default values" : $"({Columns(properties, this)}) values ({string.Join(", ", parameters)})")} returning {Columns(Keys(entity), this)}";
    }
}
