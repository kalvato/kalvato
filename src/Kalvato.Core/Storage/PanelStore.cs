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
    /// and run the script from <see cref="GetScript"/> yourself.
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
    public static string GetScript(bool sqlServer) =>
        string.Join("\n", StoreTables.Steps.Select((step, index) => $"{StoreTables.Write(step, sqlServer)}\ninsert into kalvato.version (number) values ({index + 1});")) + "\n";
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

    public static string Write(string step, bool sqlServer)
    {
        var text = System.Text.RegularExpressions.Regex.Replace(step, @"\{(\w+)(?::(\d+))?\}", match => (match.Groups[1].Value, sqlServer) switch
        {
            ("uuid", false) => "uuid",
            ("uuid", true) => "uniqueidentifier",
            ("string", false) => $"varchar({match.Groups[2].Value})",
            ("string", true) => $"nvarchar({match.Groups[2].Value})",
            ("text", false) => "text",
            ("text", true) => "nvarchar(max)",
            ("bool", false) => "boolean",
            ("bool", true) => "bit",
            ("time", false) => "timestamptz",
            ("time", true) => "datetime2(3)",
            ("int", _) => "int",
            ("long", _) => "bigint",
            ("serial", false) => "bigserial",
            ("serial", true) => "bigint identity(1,1)",
            _ => throw new InvalidOperationException(match.Value),
        });

        // SQL Server wants a new schema to be alone in its batch.
        return sqlServer ? text.Replace("create schema kalvato;", "exec('create schema kalvato');", StringComparison.Ordinal) : text;
    }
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
        return await provider.RunAsync(services, transaction, session => work(new StoreSession(session.Connection, session.Transaction, cancellationToken)), cancellationToken);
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
            await provider.RunAsync(services, true, async session =>
            {
                await UpgradeAsync(new StoreSession(session.Connection, session.Transaction, cancellationToken));
                return true;
            }, cancellationToken);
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

    private async Task UpgradeAsync(StoreSession session)
    {
        var current = await VersionAsync(session);
        if (current >= StoreTables.Steps.Count)
        {
            return;
        }

        if (!options.Storage.CreateTables)
        {
            throw new KalvatoConfigurationException("The tables of Kalvato are missing or too old. Run the script from StorageOptions.GetScript, or set Storage.CreateTables to true.");
        }

        // Two servers can start at the same time.
        await session.ExecuteAsync(session.IsSqlServer
            ? "exec sp_getapplock @Resource = 'kalvato', @LockMode = 'Exclusive', @LockTimeout = 30000"
            : "select pg_advisory_xact_lock(7215309441)");
        for (var step = await VersionAsync(session); step < StoreTables.Steps.Count; step++)
        {
            await session.ExecuteAsync(StoreTables.Write(StoreTables.Steps[step], session.IsSqlServer));
            await session.ExecuteAsync("insert into kalvato.version (number) values (@p0)", step + 1);
        }
    }

    private static async Task<int> VersionAsync(StoreSession session)
    {
        var exists = await session.ScalarAsync(session.IsSqlServer ? "select object_id('kalvato.version')" : "select to_regclass('kalvato.version')::text");
        return exists is null ? 0 : Convert.ToInt32(await session.ScalarAsync("select coalesce(max(number), 0) from kalvato.version"), CultureInfo.InvariantCulture);
    }
}

/// <summary>A connection for the tables of Kalvato. Names are the same on both databases.</summary>
internal sealed class StoreSession(DbConnection connection, DbTransaction? transaction, CancellationToken cancellationToken)
{
    public bool IsSqlServer { get; } = Dialect.For(connection) == Dialect.SqlServer;

    public async Task<int> ExecuteAsync(string sql, params object?[] values)
    {
        await using var command = Dialect.Command(connection, transaction, sql, values);
        return await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task<object?> ScalarAsync(string sql, params object?[] values)
    {
        await using var command = Dialect.Command(connection, transaction, sql, values);
        return await command.ExecuteScalarAsync(cancellationToken) is { } value and not DBNull ? value : null;
    }

    public async Task<List<T>> ListAsync<T>(string sql, Func<StoreRow, T> read, params object?[] values)
    {
        await using var command = Dialect.Command(connection, transaction, sql, values);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var rows = new List<T>();
        while (await reader.ReadAsync(cancellationToken))
        {
            rows.Add(read(new StoreRow(reader)));
        }

        return rows;
    }

    /// <summary>Limits a statement to some rows.</summary>
    public string Page(int take, int skip = 0) => string.Create(CultureInfo.InvariantCulture, $" offset {skip} rows fetch next {take} rows only");
}

/// <summary>Reads one row by column name.</summary>
internal readonly struct StoreRow(DbDataReader reader)
{
    public object? this[string name] => reader[name] is var value and not DBNull ? value : null;

    public string Text(string name) => (string)reader[name];

    public DateTime? Time(string name) => this[name] is DateTime time ? DateTime.SpecifyKind(time, DateTimeKind.Utc) : null;
}
