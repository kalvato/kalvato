using System.Data.Common;
using System.Text;
using Microsoft.Data.SqlClient;
using Npgsql;

[assembly: AssemblyFixture(typeof(Kalvato.Cli.Tests.Databases))]
[assembly: Xunit.v3.Parallelization(Mode = Xunit.Sdk.ParallelMode.None)]

namespace Kalvato.Cli.Tests;

/// <summary>
/// Creates a database of 50 tables on both servers, with the kinds of names and types that real databases have.
/// See the data tests for the connection variables.
/// </summary>
public sealed class Databases : IAsyncLifetime
{
    private static readonly string Name = "kalvato_test_cli_net" + Environment.Version.Major;
    private readonly Dictionary<bool, string> _connections = [];

    public async ValueTask InitializeAsync()
    {
        foreach (var isPostgres in new[] { true, false })
        {
            if (Environment.GetEnvironmentVariable(isPostgres ? "KALVATO_TEST_POSTGRES" : "KALVATO_TEST_SQLSERVER") is not { Length: > 0 } server)
            {
                continue;
            }

            await DropAsync(server, isPostgres);
            await RunAsync(server, isPostgres, null, $"create database {Name}");
            _connections[isPostgres] = new DbConnectionStringBuilder { ConnectionString = server, ["Database"] = Name }.ConnectionString;
            foreach (var part in Script(isPostgres).Split("\ngo\n"))
            {
                await RunAsync(server, isPostgres, Name, part);
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var isPostgres in _connections.Keys)
        {
            await DropAsync(_connections[isPostgres], isPostgres);
        }
    }

    public string Connection(bool isPostgres)
    {
        if (!_connections.TryGetValue(isPostgres, out var text))
        {
            Assert.SkipWhen(Environment.GetEnvironmentVariable("KALVATO_TEST_REQUIRE_ALL") is null, "No connection string for this database.");
            Assert.Fail("No connection string for this database.");
        }

        return text!;
    }

    public async Task<object?> ReadAsync(bool isPostgres, string sql) => await RunAsync(Connection(isPostgres), isPostgres, Name, sql);

    private static Task DropAsync(string server, bool isPostgres) => RunAsync(server, isPostgres, null, isPostgres
        ? $"drop database if exists {Name} with (force)"
        : $"if db_id('{Name}') is not null begin alter database {Name} set single_user with rollback immediate; drop database {Name}; end");

    private static async Task<object?> RunAsync(string server, bool isPostgres, string? database, string sql)
    {
        var text = new DbConnectionStringBuilder { ConnectionString = server, ["Database"] = database ?? (isPostgres ? "postgres" : "master"), ["Pooling"] = "false" }.ConnectionString;
        await using DbConnection connection = isPostgres ? new NpgsqlConnection(text) : new SqlConnection(text);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return await command.ExecuteScalarAsync();
    }

    private static string Script(bool isPostgres)
    {
        var id = isPostgres ? "int generated always as identity primary key" : "int identity primary key";
        var (text, time, guid, money, bit, bytes) = isPostgres
            ? ("text", "timestamptz", "uuid default gen_random_uuid()", "numeric(12,2)", "boolean", "bytea")
            : ("nvarchar(max)", "datetime2", "uniqueidentifier default newid()", "decimal(12,2)", "bit", "varbinary(max)");
        var yes = isPostgres ? "true" : "1";
        var now = isPostgres ? "now()" : "sysutcdatetime()";
        var script = new StringBuilder(isPostgres
            ? """
              create schema sales;
              create type sales."order status" as enum ('new', 'in-progress', 'Shipped');
              create type mood as enum ('happy', 'sad');
              """
            : "create schema sales");
        script.Append("\ngo\n");
        script.Append($"""
            create table customers (id {id}, name varchar(120) not null, email varchar(200) not null unique, credit_limit {money}, is_active {bit} not null default {yes},
                password_hash {text} not null default '', created_at {time} not null default {now}, deleted_at {time} null);
            create table status (code varchar(10) primary key, status varchar(50) not null);
            create table sales.orders (id {guid} not null primary key, number varchar(20) not null, customer_id int not null references customers(id), billed_to_id int null references customers(id),
                status_code varchar(10) null references status(code), {(isPostgres ? "state sales.\"order status\" not null default 'new', mood mood null, address inet null, data jsonb null," : "state varchar(20) not null default 'new', version rowversion,")}
                total {money} not null default 0, due date null, starts time null, notes {text} null, created_at {time} not null default {now});
            create table sales.order_lines (order_id {(isPostgres ? "uuid" : "uniqueidentifier")} not null references sales.orders(id) on delete cascade, line_no int not null, quantity int not null default 1, price {money} not null,
                amount {(isPostgres ? "numeric(14,2) generated always as (quantity * price) stored" : "as (quantity * price)")}, primary key (order_id, line_no));
            create table tags (id {id}, name varchar(50) not null);
            create table customer_tags (customer_id int not null references customers(id) on delete cascade, tag_id int not null references tags(id) on delete cascade, primary key (customer_id, tag_id));
            create table profiles (customer_id int primary key references customers(id) on delete cascade, bio {text} null, photo {bytes} null);
            create table employees (id {id}, full_name varchar(100) not null, manager_id int null references employees(id));
            create table tasks (id {id}, title varchar(100) not null, owner_id int not null references employees(id), {(isPostgres ? "\"class\"" : "[class]")} varchar(20) null, {(isPostgres ? "\"2nd line\"" : "[2nd line]")} varchar(20) null);
            create table log_entries (message {text} not null, at {time} not null);
            """);
        script.Append("\ngo\n");
        for (var number = 1; number <= 40; number++)
        {
            script.Append($"create table area_{number}_items (id {id}, name varchar(100) not null, amount {money} null, customer_id int null references customers(id));\n");
        }

        script.Append("\ngo\ncreate view sales.customer_totals as select customer_id, sum(total) as total from sales.orders group by customer_id\ngo\n");
        script.Append($"""
            insert into customers (name, email, credit_limit) values ('Ada Moyo', 'ada@example.com', 500), ('Ben Okafor', 'ben@example.com', null);
            insert into status values ('O', 'Open');
            insert into sales.orders (number, customer_id, status_code, total) values ('A-1', 1, 'O', 40);
            insert into tags (name) values ('VIP');
            insert into customer_tags values (1, 1);
            """);
        if (isPostgres)
        {
            script.Append("\ncomment on table customers is 'People & companies <who> buy';\ncomment on column customers.credit_limit is 'In \"USD\"';");
        }

        return script.ToString();
    }
}
