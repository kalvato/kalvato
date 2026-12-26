using System.Data.Common;
using Kalvato.Data;
using Microsoft.Data.SqlClient;
using Microsoft.Data.Sqlite;
using MySqlConnector;
using Npgsql;
using Oracle.ManagedDataAccess.Client;

[assembly: AssemblyFixture(typeof(Kalvato.Cli.Tests.Databases))]
[assembly: Xunit.v3.Parallelization(Mode = Xunit.Sdk.ParallelMode.None)]

namespace Kalvato.Cli.Tests;

/// <summary>
/// Creates a database of 50 tables on every server, with the kinds of names and types that real databases have.
/// See the data tests for the connection variables.
/// </summary>
public sealed class Databases : IAsyncLifetime
{
    private static readonly string Name = "kalvato_test_cli_net" + Environment.Version.Major;
    private readonly Dictionary<DatabaseKind, string> _connections = [];

    public static TheoryData<DatabaseKind> Kinds => [.. Enum.GetValues<DatabaseKind>()];

    public async ValueTask InitializeAsync()
    {
        foreach (var kind in Enum.GetValues<DatabaseKind>())
        {
            var server = kind == DatabaseKind.Sqlite ? "" : Environment.GetEnvironmentVariable($"KALVATO_TEST_{(kind == DatabaseKind.PostgreSql ? "POSTGRES" : kind.ToString().ToUpperInvariant())}");
            if (server is null or "" && kind != DatabaseKind.Sqlite)
            {
                continue;
            }

            await DropAsync(server!, kind);
            if (kind == DatabaseKind.Oracle)
            {
                // In Oracle, a user takes the place of a database.
                await RunAsync(server!, kind, null, $"create user {Name} identified by kalvato quota unlimited on users");
                await RunAsync(server!, kind, null, $"grant create session, create table, create view, create sequence to {Name}");
                _connections[kind] = new OracleConnectionStringBuilder(server) { UserID = Name, Password = "kalvato", Pooling = false }.ConnectionString;
            }
            else
                if (kind == DatabaseKind.Sqlite)
                {
                    _connections[kind] = "Data Source=" + SqliteFile;
                }
                else
                {
                    await RunAsync(server!, kind, null, $"create database {Name}");
                    _connections[kind] = new DbConnectionStringBuilder { ConnectionString = server!, ["Database"] = Name }.ConnectionString;
                }

            await using var connection = Open(_connections[kind], kind, Name);
            await connection.OpenAsync();
            foreach (var statement in Script(kind))
            {
                await using var command = connection.CreateCommand();
                command.CommandText = statement;
                await command.ExecuteNonQueryAsync();
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var (kind, connection) in _connections)
        {
            await DropAsync(kind == DatabaseKind.Oracle ? Environment.GetEnvironmentVariable("KALVATO_TEST_ORACLE")! : connection, kind);
        }
    }

    public string Connection(DatabaseKind kind)
    {
        if (!_connections.TryGetValue(kind, out var text))
        {
            Assert.SkipWhen(Environment.GetEnvironmentVariable("KALVATO_TEST_REQUIRE_ALL") is null || kind == DatabaseKind.Oracle, "No connection string for this database.");
            Assert.Fail("No connection string for this database.");
        }

        return text!;
    }

    /// <summary>A database for a test that is the same everywhere.</summary>
    public string Connection() => Connection(DatabaseKind.Sqlite);

    public async Task<object?> ReadAsync(DatabaseKind kind, string sql) => await RunAsync(Connection(kind), kind, Name, sql);

    private static string SqliteFile => Path.Combine(Path.GetTempPath(), Name + ".db");

    private static async Task DropAsync(string server, DatabaseKind kind)
    {
        if (kind == DatabaseKind.Sqlite)
        {
            SqliteConnection.ClearAllPools();
            File.Delete(SqliteFile);
            return;
        }

        await RunAsync(server, kind, null, kind switch
        {
            DatabaseKind.PostgreSql when server.Contains("Port=26257", StringComparison.OrdinalIgnoreCase) => $"drop database if exists {Name} cascade",
            DatabaseKind.PostgreSql => $"drop database if exists {Name} with (force)",
            DatabaseKind.SqlServer => $"if db_id('{Name}') is not null begin alter database {Name} set single_user with rollback immediate; drop database {Name}; end",
            DatabaseKind.Oracle => $"begin execute immediate 'drop user {Name} cascade'; exception when others then if sqlcode <> -1918 then raise; end if; end;",
            _ => $"drop database if exists {Name}",
        });
    }

    private static DbConnection Open(string server, DatabaseKind kind, string? database)
    {
        if (kind == DatabaseKind.Sqlite)
        {
            return new SqliteConnection(server);
        }

        if (kind == DatabaseKind.Oracle)
        {
            return new OracleConnection(server);
        }

        var main = kind switch { DatabaseKind.PostgreSql => "postgres", DatabaseKind.SqlServer => "master", _ => "" };
        var text = new DbConnectionStringBuilder { ConnectionString = server, ["Database"] = database ?? main, ["Pooling"] = "false" }.ConnectionString;
        return kind switch
        {
            DatabaseKind.PostgreSql => new NpgsqlConnection(text),
            DatabaseKind.SqlServer => new SqlConnection(text),
            _ => new MySqlConnection(text),
        };
    }

    private static async Task<object?> RunAsync(string server, DatabaseKind kind, string? database, string sql)
    {
        await using var connection = Open(server, kind, database);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return await command.ExecuteScalarAsync();
    }

    private static IEnumerable<string> Script(DatabaseKind kind)
    {
        var isPostgres = kind == DatabaseKind.PostgreSql;
        var (id, text, time, guid, money, bit, bytes, yes, now) = kind switch
        {
            DatabaseKind.PostgreSql => ("int generated always as identity primary key", "text", "timestamptz", "uuid", "numeric(12,2)", "boolean", "bytea", "true", "now()"),
            DatabaseKind.SqlServer => ("int identity primary key", "nvarchar(max)", "datetime2", "uniqueidentifier", "decimal(12,2)", "bit", "varbinary(max)", "1", "sysutcdatetime()"),
            DatabaseKind.Oracle => ("number(10) generated by default on null as identity primary key", "clob", "timestamp", "raw(16)", "number(12,2)", "number(1)", "blob", "1", "systimestamp"),
            DatabaseKind.MySql => ("int auto_increment primary key", "text", "datetime", "char(36)", "decimal(12,2)", "boolean", "blob", "true", "current_timestamp"),
            _ => ("integer primary key", "text", "datetime", "text", "decimal(12,2)", "boolean", "blob", "1", "current_timestamp"),
        };
        var newGuid = kind switch { DatabaseKind.PostgreSql => "gen_random_uuid()", DatabaseKind.SqlServer => "newid()", DatabaseKind.MySql => "(uuid())", DatabaseKind.Oracle => "sys_guid()", _ => "(lower(hex(randomblob(16))))" };
        var number = kind switch { DatabaseKind.Sqlite => "integer", DatabaseKind.Oracle => "number(10)", _ => "int" };

        // Oracle uses this word itself.
        var orderNumber = kind == DatabaseKind.Oracle ? "\"NUMBER\"" : "number";
        var (open, close) = kind switch { DatabaseKind.SqlServer => ('[', ']'), DatabaseKind.MySql => ('`', '`'), _ => ('"', '"') };

        // MySQL and SQLite have no schemas.
        var sales = kind is DatabaseKind.PostgreSql or DatabaseKind.SqlServer ? "sales." : "";
        var state = kind switch
        {
            DatabaseKind.PostgreSql => "sales.\"order status\"",
            DatabaseKind.MySql => "enum('new', 'in-progress', 'Shipped')",
            _ => "varchar(20)",
        };
        var more = kind switch { DatabaseKind.PostgreSql => "mood mood null, address inet null, data jsonb null,", DatabaseKind.SqlServer => "version rowversion,", _ => "" };
        var amount = kind == DatabaseKind.SqlServer ? "as (quantity * price)" : $"{(isPostgres ? "numeric" : "decimal")}(14,2) generated always as (quantity * price) {(kind == DatabaseKind.Oracle ? "virtual" : "stored")}";
        if (sales.Length > 0)
        {
            yield return "create schema sales";
        }

        if (isPostgres)
        {
            yield return "create type sales.\"order status\" as enum ('new', 'in-progress', 'Shipped')";
            yield return "create type mood as enum ('happy', 'sad')";
        }

        // MySQL reads a link beside a column and forgets it, so every link has a line of its own.
        yield return $"""
            create table customers (id {id}, name varchar(120) not null, email varchar(200) not null unique, credit_limit {money}, is_active {bit} default {yes} not null,
                password_hash varchar(200) default 'x' not null, created_at {time} default {now} not null, deleted_at {time} null)
            """;
        yield return "create table status (code varchar(10) not null primary key, status varchar(50) not null)";
        yield return $"""
            create table {sales}orders (id {guid} default {newGuid} not null primary key, {orderNumber} varchar(20) not null, customer_id {number} not null, billed_to_id {number} null, status_code varchar(10) null,
                state {state} default 'new' not null, {more} total {money} default 0 not null, due date null, starts {(kind == DatabaseKind.Oracle ? "interval day to second" : "time")} null, notes {text} null, created_at {time} default {now} not null,
                foreign key (customer_id) references customers(id), foreign key (billed_to_id) references customers(id), foreign key (status_code) references status(code))
            """;
        yield return $"""
            create table {sales}order_lines (order_id {guid} not null, line_no {number} not null, quantity {number} default 1 not null, price {money} not null, amount {amount},
                primary key (order_id, line_no), foreign key (order_id) references {sales}orders(id) on delete cascade)
            """;
        yield return $"create table tags (id {id}, name varchar(50) not null)";
        yield return $"""
            create table customer_tags (customer_id {number} not null, tag_id {number} not null, primary key (customer_id, tag_id),
                foreign key (customer_id) references customers(id) on delete cascade, foreign key (tag_id) references tags(id) on delete cascade)
            """;
        yield return $"create table profiles (customer_id {number} not null primary key, bio {text} null, photo {bytes} null, foreign key (customer_id) references customers(id) on delete cascade)";
        yield return $"create table employees (id {id}, full_name varchar(100) not null, manager_id {number} null, foreign key (manager_id) references employees(id))";
        yield return $"""
            create table tasks (id {id}, title varchar(100) not null, owner_id {number} not null, {open}class{close} varchar(20) null, {open}2nd line{close} varchar(20) null,
                foreign key (owner_id) references employees(id))
            """;
        yield return $"create table log_entries (message {text} not null, at {time} not null)";
        for (var area = 1; area <= 40; area++)
        {
            yield return $"create table area_{area}_items (id {id}, name varchar(100) not null, amount {money} null, customer_id {number} null, foreign key (customer_id) references customers(id))";
        }

        yield return $"create view {sales}customer_totals as select customer_id, sum(total) as total from {sales}orders group by customer_id";
        yield return "insert into customers (name, email, credit_limit) values ('Ada Moyo', 'ada@example.com', 500)";
        yield return "insert into customers (name, email, credit_limit) values ('Ben Okafor', 'ben@example.com', null)";
        yield return "insert into status values ('O', 'Open')";
        yield return $"insert into {sales}orders ({orderNumber}, customer_id, status_code, total) values ('A-1', 1, 'O', 40)";
        yield return "insert into tags (name) values ('VIP')";
        yield return "insert into customer_tags values (1, 1)";
        if (kind is DatabaseKind.PostgreSql or DatabaseKind.Oracle)
        {
            yield return "comment on table customers is 'People & companies <who> buy'";
            yield return "comment on column customers.credit_limit is 'In \"USD\"'";
        }
    }
}
