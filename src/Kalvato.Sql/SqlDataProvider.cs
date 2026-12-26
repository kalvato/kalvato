using System.Data.Common;
using System.Globalization;
using Kalvato.Data;

namespace Kalvato.Sql;

/// <summary>Reads and writes with SQL that Kalvato writes itself.</summary>
internal sealed class SqlDataProvider(Func<IServiceProvider, DbConnection> connect, SqlOptions options) : IDataProvider, IQuerySource, IDisposable
{
    private readonly SemaphoreSlim _reading = new(1, 1);
    private DataModel? _model;

    public async Task<DataModel> GetModelAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        if (_model is not null)
        {
            return _model;
        }

        await _reading.WaitAsync(cancellationToken);
        try
        {
            if (_model is null)
            {
                await using var connection = connect(services);
                await connection.OpenAsync(cancellationToken);
                _model = await Catalog.ReadAsync(connection, options, cancellationToken);
            }

            return _model;
        }
        finally
        {
            _reading.Release();
        }
    }

    public async Task<EntityModel> DescribeAsync(IServiceProvider services, string name, string query, string key, CancellationToken cancellationToken)
    {
        await using var connection = connect(services);
        await connection.OpenAsync(cancellationToken);
        var kind = Dialect.For(connection).Kind;
        var isPostgres = kind == DatabaseKind.PostgreSql;
        await using var command = Dialect.Command(connection, null, $"select * from ({query.Trim().TrimEnd(';')}) q where 1 = 0", []);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var properties = new List<PropertyModel>();
        for (var index = 0; index < reader.FieldCount; index++)
        {
            var type = reader.GetDataTypeName(index).ToLowerInvariant();
            type = type[(type.LastIndexOf('.') + 1)..];
            var column = reader.GetName(index);
            var property = Resources.Names.Pascal(column);
            var shortType = isPostgres ? PostgresName(type.Split('(')[0]) : kind == DatabaseKind.SqlServer ? type.Split('(')[0] : type;
            var (mapped, asText) = Catalog.MapType(shortType, kind);
            properties.Add(new PropertyModel
            {
                Name = property,
                Column = column,
                Type = mapped,
                ReadAsText = asText,
                IsNullable = true,
                IsReadOnly = true,
                IsUtc = shortType == "timestamptz",
                IsKey = property.Equals(Resources.Names.Pascal(key), StringComparison.OrdinalIgnoreCase),
            });
        }

        return new EntityModel
        {
            Name = name,
            Query = query,
            IsReadOnly = true,
            Properties = properties,
            Key = properties.Find(property => property.IsKey) is { } found
                ? [found.Name]
                : throw new KalvatoConfigurationException($"The query of {name} has no column called '{key}'. Override SourceKey with the name of a unique column."),
        };
    }

    /// <summary>The driver gives the long names of types, and the catalog has the short ones.</summary>
    private static string PostgresName(string type) => type switch
    {
        "integer" => "int4",
        "bigint" => "int8",
        "smallint" => "int2",
        "double precision" => "float8",
        "real" => "float4",
        "boolean" => "bool",
        "character varying" => "varchar",
        "character" => "bpchar",
        "timestamp with time zone" => "timestamptz",
        "timestamp without time zone" => "timestamp",
        "time without time zone" => "time",
        _ => type,
    };

    public async Task<T> RunAsync<T>(IServiceProvider services, bool transaction, Func<IDataSession, Task<T>> work, CancellationToken cancellationToken)
    {
        await using var connection = connect(services);
        try
        {
            await connection.OpenAsync(cancellationToken);
            if (!transaction)
            {
                return await work(new SqlSession(connection, null));
            }

            await using var current = await connection.BeginTransactionAsync(cancellationToken);
            var result = await work(new SqlSession(connection, current));
            await current.CommitAsync(cancellationToken);
            return result;
        }
        catch (Exception error) when (Dialect.IsCancelled(error, cancellationToken))
        {
            throw new OperationCanceledException(error.Message, error, cancellationToken);
        }
        catch (DbException error) when (Dialect.Explain(error) is { } known)
        {
            throw known;
        }
    }

    public void Dispose() => _reading.Dispose();
}

/// <summary>One open connection.</summary>
internal sealed class SqlSession(DbConnection connection, DbTransaction? transaction) : IDataSession
{
    private readonly Dialect _dialect = Dialect.For(connection);

    public DbConnection Connection => connection;

    public DbTransaction? Transaction => transaction;

    public async Task<IReadOnlyList<object?[]>> ListAsync(EntityQuery query, CancellationToken cancellationToken)
    {
        var rows = new List<object?[]>();
        await foreach (var row in StreamAsync(query, cancellationToken))
        {
            rows.Add(row);
        }

        return rows;
    }

    public IAsyncEnumerable<object?[]> StreamAsync(EntityQuery query, CancellationToken cancellationToken)
    {
        var writer = new SqlWriter(_dialect);
        return ReadAsync(writer.List(query), writer.Values, [.. query.Select.Select(path => DataPath.Resolve(query.Entity, path).Type)], cancellationToken);
    }

    public async Task<int> CountAsync(EntityQuery query, int limit, CancellationToken cancellationToken)
    {
        var writer = new SqlWriter(_dialect);
        await using var command = Dialect.Command(connection, transaction, writer.Count(query, limit), writer.Values);
        return Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken), CultureInfo.InvariantCulture);
    }

    public Task<long?> EstimateAsync(EntityModel entity, CancellationToken cancellationToken) => entity.Table is null
        ? Task.FromResult<long?>(null)
        : _dialect.EstimateAsync(connection, transaction, entity.Schema, entity.Table, cancellationToken);

    public Task<IReadOnlyList<object?[]>> AggregateAsync(
        EntityQuery query, IReadOnlyList<Grouping> groups, IReadOnlyList<Aggregate> aggregates, CancellationToken cancellationToken)
    {
        var writer = new SqlWriter(_dialect);
        var types = groups.Select(group => group.Unit is null ? DataPath.Resolve(query.Entity, group.Path).Type : typeof(DateOnly))
            .Concat(aggregates.Select(aggregate => aggregate.Function switch
            {
                AggregateFunction.Count => typeof(int),
                AggregateFunction.Min or AggregateFunction.Max => DataPath.Resolve(query.Entity, aggregate.Path!).Type,
                _ => DataPath.Resolve(query.Entity, aggregate.Path!).Type == typeof(decimal) ? typeof(decimal) : typeof(object),
            }));
        return QueryAsync(writer.Aggregate(query, groups, aggregates), writer.Values, [.. types], cancellationToken);
    }

    public async Task<IReadOnlyList<object>> InsertAsync(
        EntityModel entity, IReadOnlyDictionary<string, object?> values, bool keepKey, CancellationToken cancellationToken)
    {
        if (_dialect.NeedsGuidKeys && entity.Key.Where(name => entity.FindProperty(name)!.Type == typeof(Guid) && values.GetValueOrDefault(name) is null).ToList() is { Count: > 0 } missing)
        {
            values = new Dictionary<string, object?>([.. values.Where(pair => !missing.Contains(pair.Key)), .. missing.Select(name => KeyValuePair.Create(name, (object?)Guid.NewGuid()))]);
        }

        var writer = new SqlWriter(_dialect);
        var sql = writer.Insert(entity, values, keepKey);
        var identity = keepKey && _dialect == Dialect.SqlServer && await HasIdentityAsync(entity, cancellationToken);
        if (identity)
        {
            var table = _dialect.Table(entity.Schema, entity.Table!);
            sql = $"set identity_insert {table} on; {sql} set identity_insert {table} off;";
        }

        Type[] types = [.. entity.Key.Select(name => entity.FindProperty(name)!.Type)];
        if (_dialect.ReturnsParameters)
        {
            await using var command = Dialect.Command(connection, transaction, sql, writer.Values);
            return [.. (await Dialect.InsertAsync(command, types, cancellationToken)).Select(value => value!)];
        }

        var rows = await QueryAsync(sql, writer.Values, types, cancellationToken);
        return [.. rows[0].Select(value => value!)];
    }

    public Task<bool> UpdateAsync(EntityModel entity, IReadOnlyList<object> key, IReadOnlyDictionary<string, object?> values, CancellationToken cancellationToken)
    {
        var writer = new SqlWriter(_dialect);
        return values.Count == 0 ? Task.FromResult(true) : ExecuteAsync(writer.Update(entity, key, values), writer.Values, cancellationToken);
    }

    public Task<bool> DeleteAsync(EntityModel entity, IReadOnlyList<object> key, CancellationToken cancellationToken)
    {
        var writer = new SqlWriter(_dialect);
        return ExecuteAsync(writer.Delete(entity, key), writer.Values, cancellationToken);
    }

    public async Task LockAsync(EntityModel entity, IReadOnlyList<object> key, CancellationToken cancellationToken)
    {
        var writer = new SqlWriter(_dialect);
        await using var command = Dialect.Command(connection, transaction, writer.Lock(entity, key), writer.Values);
        await command.ExecuteScalarAsync(cancellationToken);
    }

    public Task LinkAsync(LinkedFrom from, IReadOnlyList<object> target, CancellationToken cancellationToken) => ChangeLinkAsync(from, target, true, cancellationToken);

    public Task UnlinkAsync(LinkedFrom from, IReadOnlyList<object> target, CancellationToken cancellationToken) => ChangeLinkAsync(from, target, false, cancellationToken);

    private Task<bool> ChangeLinkAsync(LinkedFrom from, IReadOnlyList<object> target, bool add, CancellationToken cancellationToken)
    {
        var writer = new SqlWriter(_dialect);
        return ExecuteAsync(writer.Link(from, target, add), writer.Values, cancellationToken);
    }

    private async Task<bool> HasIdentityAsync(EntityModel entity, CancellationToken cancellationToken)
    {
        await using var command = Dialect.Command(
            connection, transaction, "select objectproperty(object_id(@p0), 'TableHasIdentity')", [_dialect.Table(entity.Schema, entity.Table!)]);
        return await command.ExecuteScalarAsync(cancellationToken) is 1;
    }

    private async Task<bool> ExecuteAsync(string sql, IReadOnlyList<object?> values, CancellationToken cancellationToken)
    {
        await using var command = Dialect.Command(connection, transaction, sql, values);
        return await command.ExecuteNonQueryAsync(cancellationToken) != 0;
    }

    private async Task<IReadOnlyList<object?[]>> QueryAsync(string sql, IReadOnlyList<object?> values, Type[] types, CancellationToken cancellationToken)
    {
        var rows = new List<object?[]>();
        await foreach (var row in ReadAsync(sql, values, types, cancellationToken))
        {
            rows.Add(row);
        }

        return rows;
    }

    private async IAsyncEnumerable<object?[]> ReadAsync(
        string sql, IReadOnlyList<object?> values, Type[] types, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await using var command = Dialect.Command(connection, transaction, sql, values);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var row = new object?[types.Length];
            for (var index = 0; index < row.Length; index++)
            {
                row[index] = DatabaseValue.Read(_dialect.Read(reader, index, types[index]), types[index]);
            }

            yield return row;
        }
    }
}
