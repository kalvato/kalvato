using System.Collections.Concurrent;
using System.Data.Common;
using System.Globalization;
using Kalvato.Data;

namespace Kalvato.Storage;

/// <summary>
/// Where Kalvato keeps its own data, such as saved views and notifications: a few tables in a schema of their own, beside the tables of the app.
/// </summary>
public sealed class StorageOptions
{
    /// <summary>False to keep nothing. Saved views, the inbox and the history are then hidden.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// True to create the tables when they are first needed. Turn this off when the app may not change the database,
    /// and run the script from <see cref="GetScript(DatabaseKind)"/> yourself.
    /// </summary>
    public bool CreateTables { get; set; } = true;

    /// <summary>The policy of the host app that a user must meet to share a view with others. Null lets everyone share.</summary>
    public string? ShareViewsPolicy { get; set; }

    /// <summary>False to stop recording who changed what. Earlier versions and removed records can then not come back.</summary>
    public bool History { get; set; } = true;

    /// <summary>How long the history is kept, for example 365 days. Null keeps it forever. The calls of agents follow the same time.</summary>
    public TimeSpan? KeepHistory { get; set; }

    /// <summary>
    /// The policy of the host app that a user must meet to see what the agents of other users did. Null shows everybody only their own.
    /// </summary>
    public string? AgentCallsPolicy { get; set; }

    /// <summary>The policy of the host app that a user must meet to send a message to everyone. Null leaves that to your own code.</summary>
    public string? AnnouncePolicy { get; set; }

    /// <summary>The longest time that a personal token can work.</summary>
    public TimeSpan MaxTokenLifetime { get; set; } = TimeSpan.FromDays(365);

    /// <summary>Returns the statements that create the tables.</summary>
    /// <param name="sqlServer">True for SQL Server, false for PostgreSQL.</param>
    public static string GetScript(bool sqlServer) => GetScript(sqlServer ? DatabaseKind.SqlServer : DatabaseKind.PostgreSql);

    /// <summary>Returns the statements that create the tables.</summary>
    /// <param name="database">The database that the script is for.</param>
    public static string GetScript(DatabaseKind database)
    {
        var dialect = Dialect.For(database);
        return string.Join("\n", StoreTables.Steps.Select((step, index) =>
            $"{StoreTables.Write(step, dialect)}\n{dialect.Store($"insert into kalvato.version (number) values ({index + 1});")}")) + "\n";
    }
}

/// <summary>The tables of Kalvato. A step never changes after a release: a new version adds a step.</summary>
internal static class StoreTables
{
    public static readonly IReadOnlyList<string> Steps =
    [
        """
        create schema kalvato;
        create table kalvato.version (number int not null primary key);
        create table kalvato.saved_view (
            id {uuid} not null primary key,
            panel {string:100} not null,
            tenant {string:200} null,
            resource {string:200} not null,
            user_id {string:450} not null,
            name {string:100} not null,
            state {text} not null,
            is_shared {bool} not null,
            created_at {time} not null
        );
        create index ix_saved_view on kalvato.saved_view (panel, resource);
        create table kalvato.notification (
            id {uuid} not null primary key,
            panel {string:100} not null,
            user_id {string:450} not null,
            title {string:300} not null,
            body {text} null,
            tone {string:20} not null,
            icon {string:100} null,
            link {string:2000} null,
            created_at {time} not null,
            read_at {time} null
        );
        create index ix_notification on kalvato.notification (user_id, created_at);
        """,
        """
        create table kalvato.job (
            id {uuid} not null primary key,
            panel {string:100} not null,
            user_id {string:450} not null,
            title {string:300} not null,
            state {string:20} not null,
            done {int} not null,
            total {int} null,
            failed {int} not null,
            message {text} null,
            file_name {string:400} null,
            problems_name {string:400} null,
            created_at {time} not null,
            updated_at {time} not null
        );
        create index ix_job on kalvato.job (updated_at);
        """,
        """
        create table kalvato.history (
            id {serial} not null primary key,
            change_id {uuid} not null,
            panel {string:100} not null,
            tenant {string:200} null,
            entity {string:200} not null,
            record_key {string:450} not null,
            parent_entity {string:200} null,
            parent_key {string:450} null,
            title {string:300} null,
            kind {string:20} not null,
            origin {string:20} not null,
            user_id {string:450} null,
            user_name {string:300} null,
            data {text} not null,
            is_complete {bool} not null,
            created_at {time} not null
        );
        create index ix_history_record on kalvato.history (entity, record_key, id);
        create index ix_history_parent on kalvato.history (parent_entity, parent_key, id);
        create index ix_history_time on kalvato.history (created_at);
        """,
        """
        create table kalvato.token (
            id {uuid} not null primary key,
            panel {string:100} not null,
            tenant {string:200} null,
            user_id {string:450} not null,
            name {string:100} not null,
            hash {string:64} not null,
            hint {string:10} not null,
            can_write {bool} not null,
            created_at {time} not null,
            expires_at {time} not null,
            used_at {time} null
        );
        create unique index ix_token_hash on kalvato.token (hash);
        create index ix_token_user on kalvato.token (user_id, panel);
        create table kalvato.agent_call (
            id {serial} not null primary key,
            panel {string:100} not null,
            tenant {string:200} null,
            user_id {string:450} not null,
            user_name {string:300} null,
            token_name {string:100} null,
            tool {string:50} not null,
            resource {string:200} null,
            record_key {string:450} null,
            details {string:2000} null,
            state {string:20} not null,
            message {string:1000} null,
            created_at {time} not null
        );
        create index ix_agent_call_user on kalvato.agent_call (panel, user_id, id);
        create index ix_agent_call_time on kalvato.agent_call (created_at);
        """,
        """
        create table kalvato.question (
            id {uuid} not null primary key,
            panel {string:100} not null,
            tenant {string:200} null,
            user_id {string:450} not null,
            name {string:100} not null,
            question {text} not null,
            dashboard {string:200} null,
            is_shared {bool} not null,
            created_at {time} not null
        );
        create index ix_question_panel on kalvato.question (panel, user_id);
        """,
        """
        create table kalvato.comment (
            id {serial} not null primary key,
            panel {string:100} not null,
            tenant {string:200} null,
            entity {string:200} not null,
            record_key {string:450} not null,
            user_id {string:450} not null,
            user_name {string:300} null,
            body {text} not null,
            created_at {time} not null,
            changed_at {time} null
        );
        create index ix_comment_record on kalvato.comment (entity, record_key, id);
        create table kalvato.announcement (
            id {uuid} not null primary key,
            panel {string:100} not null,
            title {string:300} not null,
            body {text} null,
            tone {string:20} not null,
            icon {string:100} null,
            link {string:2000} null,
            created_at {time} not null
        );
        create index ix_announcement on kalvato.announcement (panel, created_at);
        create table kalvato.announcement_read (
            announcement_id {uuid} not null,
            user_id {string:450} not null,
            state {int} not null
        );
        create index ix_announcement_read on kalvato.announcement_read (user_id, announcement_id);
        create table kalvato.setting (
            id {uuid} not null primary key,
            panel {string:100} not null,
            tenant {string:200} not null,
            name {string:200} not null,
            data {text} not null,
            version {int} not null,
            user_name {string:300} null,
            updated_at {time} not null
        );
        create unique index ix_setting on kalvato.setting (panel, tenant, name);
        """,
    ];

    public static string Write(string step, Dialect dialect) => dialect.Store(System.Text.RegularExpressions.Regex.Replace(
        step, @"\{(\w+)(?::(\d+))?\}(?<key> not null primary key)?", match =>
            dialect.StoreType(match.Groups[1].Value, match.Groups[2].Value, match.Groups["key"].Value) ?? throw new InvalidOperationException(match.Value)));
}

/// <summary>Runs statements on the tables of Kalvato, and creates the tables when they are missing.</summary>
internal sealed class PanelStore(PanelBuilder options)
{
    private static readonly TimeSpan RetryAfter = TimeSpan.FromMinutes(1);

    private readonly ConcurrentDictionary<IDataProvider, bool> _ready = new();
    private (long Time, KalvatoConfigurationException Error)? _failure;

    public bool IsEnabled => options.Storage.Enabled && options.Providers.Count > 0;

    /// <summary>Runs work on the first database of the panel.</summary>
    public async Task<T> RunAsync<T>(IServiceProvider services, bool transaction, Func<StoreSession, Task<T>> work, CancellationToken cancellationToken)
    {
        if (!IsEnabled)
        {
            throw KalvatoException.NotFound("This panel does not keep its own data.");
        }

        var provider = options.Providers[0];
        await PrepareAsync(provider, services, cancellationToken);
        return await provider.RunAsync(services, transaction, session => work(StoreSession.Of(session, cancellationToken)), cancellationToken);
    }

    /// <summary>Makes sure that the tables exist in a database.</summary>
    public async Task PrepareAsync(IDataProvider provider, IServiceProvider services, CancellationToken cancellationToken)
    {
        if (_ready.ContainsKey(provider))
        {
            return;
        }

        if (_failure is { } failure && System.Diagnostics.Stopwatch.GetElapsedTime(failure.Time) < RetryAfter)
        {
            throw failure.Error;
        }

        try
        {
            // Most of the time there is nothing to do, and that needs no transaction.
            var isWhole = false;
            var isReady = await provider.RunAsync(services, false, async session =>
            {
                var store = StoreSession.Of(session, cancellationToken);
                if (await store.PrepareAsync(options.Storage.CreateTables) || await VersionAsync(store) >= StoreTables.Steps.Count)
                {
                    return true;
                }

                if (!options.Storage.CreateTables)
                {
                    throw new KalvatoConfigurationException("The tables of Kalvato are missing or too old. Run the script from StorageOptions.GetScript, or set Storage.CreateTables to true.");
                }

                // CockroachDB speaks the language of PostgreSQL, but it cannot create tables inside a transaction.
                isWhole = store.Dialect.KeepsTablesInTransaction && (store.Dialect != Dialect.PostgreSql || (await store.ScalarAsync("select version()"))?.ToString()?.Contains("CockroachDB", StringComparison.Ordinal) != true);
                return false;
            }, cancellationToken);
            if (!isReady)
            {
                await provider.RunAsync(services, isWhole, async session =>
                {
                    await UpgradeAsync(StoreSession.Of(session, cancellationToken), isWhole);
                    return true;
                }, cancellationToken);
            }
        }
        catch (Exception error) when (cancellationToken.IsCancellationRequested && error is not OperationCanceledException)
        {
            // SQL Server reports a cancelled statement as an error of its own. Nothing is wrong with the database, so the next request tries again.
            throw new OperationCanceledException("The request was cancelled while Kalvato prepared its tables.", error, cancellationToken);
        }
        catch (Exception error) when (error is DbException or KalvatoException or KalvatoConfigurationException)
        {
            var problem = error as KalvatoConfigurationException ?? new KalvatoConfigurationException(
                "Kalvato could not create its tables in the schema 'kalvato'. Give the database user the right to do so, or run the script from StorageOptions.GetScript and set Storage.CreateTables to false. " +
                "Set Storage.Enabled to false to work without them.", error);
            _failure = (System.Diagnostics.Stopwatch.GetTimestamp(), problem);
            throw problem;
        }

        _ready[provider] = true;
    }

    /// <param name="session">The connection.</param>
    /// <param name="isWhole">True when a transaction keeps all steps together.</param>
    private static async Task UpgradeAsync(StoreSession session, bool isWhole)
    {
        // Two servers can start at the same time.
        if (session.Dialect.StoreLock is { } wait)
        {
            await session.ExecuteAsync(wait);
        }

        for (var step = await VersionAsync(session); step < StoreTables.Steps.Count; step++)
        {
            var script = StoreTables.Write(StoreTables.Steps[step], session.Dialect);
            if (isWhole)
            {
                await session.ExecuteAsync(script);
                await session.ExecuteAsync("insert into kalvato.version (number) values (@p0)", step + 1);
                continue;
            }

            // Here every statement is final at once. After an interruption, the next start goes on where this one ended.
            foreach (var statement in script.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            {
                await session.TryAsync(statement);
            }

            await session.TryAsync("insert into kalvato.version (number) values (@p0)", step + 1);
        }

        if (session.Dialect.StoreUnlock is { } done)
        {
            await session.ExecuteAsync(done);
        }
    }

    private static async Task<int> VersionAsync(StoreSession session)
    {
        var exists = await session.ScalarAsync(session.Dialect.StoreExists);
        return exists is null ? 0 : Convert.ToInt32(await session.ScalarAsync("select coalesce(max(number), 0) from kalvato.version"), CultureInfo.InvariantCulture);
    }
}

/// <summary>
/// A connection for the tables of Kalvato. Statements name them kalvato.history and so on.
/// Databases without schemas get kalvato_history instead.
/// </summary>
internal class StoreSession
{
    private readonly DbConnection _connection = null!;
    private readonly DbTransaction? _transaction;
    private readonly CancellationToken _cancellationToken;

    public StoreSession(DbConnection connection, DbTransaction? transaction, CancellationToken cancellationToken)
        : this(Dialect.For(connection)) => (_connection, _transaction, _cancellationToken) = (connection, transaction, cancellationToken);

    /// <summary>For a database without SQL, which overrides everything that runs a statement.</summary>
    /// <param name="dialect">The kind of SQL in which it wants to get the statements.</param>
    protected StoreSession(Dialect dialect) => Dialect = dialect;

    public Dialect Dialect { get; }

    /// <summary>Opens the tables of Kalvato on the connection that a session uses.</summary>
    public static StoreSession Of(IDataSession session, CancellationToken cancellationToken) =>
        session is IStoreSource source ? source.OpenStore(cancellationToken) : new StoreSession(session.Connection, session.Transaction, cancellationToken);

    /// <summary>Prepares a database that needs no tables. Returns false when it needs them.</summary>
    /// <param name="canCreate">False when the app may not change how the database is built.</param>
    public virtual Task<bool> PrepareAsync(bool canCreate) => Task.FromResult(false);

    /// <summary>The value true, as a statement writes it.</summary>
    public string True => Dialect.True;

    public virtual async Task<int> ExecuteAsync(string sql, params object?[] values)
    {
        var rows = 0;
        foreach (var statement in Dialect.TakesMany ? [sql] : sql.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            await using var command = Dialect.StoreCommand(_connection, _transaction, statement, values);
            rows = await command.ExecuteNonQueryAsync(_cancellationToken);
        }

        return rows;
    }

    /// <summary>Runs a statement that does no harm when it already ran.</summary>
    public async Task TryAsync(string sql, params object?[] values)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await ExecuteAsync(sql, values);
                return;
            }
            catch (DbException error) when (Dialect.Reason(error) is Dialect.Problem.Exists or Dialect.Problem.Duplicate)
            {
                return;
            }
            catch (DbException error) when (attempt < 10 && Dialect.Reason(error) is Dialect.Problem.Busy)
            {
                // Another server is working on the same table.
                await Task.Delay(100 * attempt, _cancellationToken);
            }
        }
    }

    public virtual async Task<object?> ScalarAsync(string sql, params object?[] values)
    {
        await using var command = Dialect.StoreCommand(_connection, _transaction, sql, values);
        return await command.ExecuteScalarAsync(_cancellationToken) is { } value and not DBNull ? value : null;
    }

    /// <summary>Adds a row to a table that counts its own ids, and returns the id.</summary>
    /// <param name="table">The table.</param>
    /// <param name="columns">The columns, with commas.</param>
    /// <param name="values">One value for each column.</param>
    public virtual async Task<long> InsertAsync(string table, string columns, params object?[] values)
    {
        var sql = Dialect.StoreInsert(table, columns, string.Join(", ", Enumerable.Range(0, values.Length).Select(index => "@p" + index.ToString(CultureInfo.InvariantCulture))));
        if (!Dialect.ReturnsParameters)
        {
            return Convert.ToInt64(await ScalarAsync(sql, values), CultureInfo.InvariantCulture);
        }

        await using var command = Dialect.StoreCommand(_connection, _transaction, sql, values);
        return (long)(await Dialect.InsertAsync(command, [typeof(long)], _cancellationToken))[0]!;
    }

    public virtual async Task<List<T>> ListAsync<T>(string sql, Func<StoreRow, T> read, params object?[] values)
    {
        await using var command = Dialect.StoreCommand(_connection, _transaction, sql, values);
        await using var reader = await command.ExecuteReaderAsync(_cancellationToken);
        var rows = new List<T>();
        while (await reader.ReadAsync(_cancellationToken))
        {
            rows.Add(read(new StoreRow(name => reader[name])));
        }

        return rows;
    }

    /// <summary>Counts the new entries of the history, in groups that belong to the same pages.</summary>
    /// <param name="from">Only entries after this one count.</param>
    /// <param name="later">Entries after this one are also counted on their own.</param>
    public virtual Task<List<HistoryMove>> MovesAsync(long from, long later) => ListAsync(
        $"""
        select entity, parent_entity, panel, tenant, max(id) as last, count(*) as total, sum(case when id > @p1 then 1 else 0 end) as later
        from kalvato.history{Hint} where id > @p0 group by entity, parent_entity, panel, tenant
        """,
        row => new HistoryMove(row.Text("entity"), row["parent_entity"] as string, row.Text("panel"), row["tenant"] as string, Count(row["last"]), Count(row["total"]), Count(row["later"])),
        from, later);

    /// <summary>A change that is still being saved must not hold up the reader. It is found later.</summary>
    public string Hint => Dialect == Dialect.SqlServer ? " with (readpast)" : "";

    private static long Count(object? value) => Convert.ToInt64(value, CultureInfo.InvariantCulture);

    /// <summary>Limits a statement to some rows.</summary>
    public string Page(int take) => Dialect.Page(" ", take.ToString(CultureInfo.InvariantCulture), null);
}

/// <summary>New entries of the history that belong to the same pages.</summary>
internal sealed record HistoryMove(string Entity, string? Parent, string Panel, string? Tenant, long Last, long Total, long Later);

/// <summary>A session of a database without SQL, which keeps the data of Kalvato in its own way.</summary>
internal interface IStoreSource
{
    StoreSession OpenStore(CancellationToken cancellationToken);
}

/// <summary>Reads one row by column name.</summary>
internal readonly struct StoreRow(Func<string, object?> read)
{
    public object? this[string name] => read(name) is var value and not DBNull ? value : null;

    public string Text(string name) => this[name] as string ?? "";

    public Guid Id(string name) => (Guid)DatabaseValue.Read(this[name], typeof(Guid))!;

    public bool Flag(string name) => (bool)DatabaseValue.Read(this[name], typeof(bool))!;

    public int? Number(string name) => (int?)DatabaseValue.Read(this[name], typeof(int));

    public DateTime? Time(string name) => DatabaseValue.Read(this[name], typeof(DateTime)) is DateTime time ? DateTime.SpecifyKind(time, DateTimeKind.Utc) : null;
}
