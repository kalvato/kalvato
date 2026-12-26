using System.Data.Common;

namespace Kalvato.Data;

/// <summary>Reads and writes one database. EF Core and SQL each have one.</summary>
public interface IDataProvider
{
    /// <summary>Describes the entities. The result is cached by the panel.</summary>
    /// <param name="services">Services of the current scope.</param>
    /// <param name="cancellationToken">Stops the work.</param>
    Task<DataModel> GetModelAsync(IServiceProvider services, CancellationToken cancellationToken);

    /// <summary>
    /// Runs work on one connection. With a transaction, everything is saved together or not at all.
    /// The work can run again when the database asks for a retry.
    /// </summary>
    /// <typeparam name="T">The result.</typeparam>
    /// <param name="services">Services of the current scope.</param>
    /// <param name="transaction">True to use a transaction.</param>
    /// <param name="work">What to do.</param>
    /// <param name="cancellationToken">Stops the work.</param>
    Task<T> RunAsync<T>(IServiceProvider services, bool transaction, Func<IDataSession, Task<T>> work, CancellationToken cancellationToken);
}

/// <summary>A database connection, with a transaction when one was asked for.</summary>
public interface IDataSession
{
    /// <summary>Returns rows. Each row holds the selected values in the order they were asked for.</summary>
    Task<IReadOnlyList<object?[]>> ListAsync(EntityQuery query, CancellationToken cancellationToken);

    /// <summary>Returns the same rows as <see cref="ListAsync"/> one by one, so that a large table does not have to fit in memory.</summary>
    IAsyncEnumerable<object?[]> StreamAsync(EntityQuery query, CancellationToken cancellationToken);

    /// <summary>Counts rows, but stops at the limit because counting a large table is slow.</summary>
    Task<int> CountAsync(EntityQuery query, int limit, CancellationToken cancellationToken);

    /// <summary>Returns the database's own estimate of the table size, when it has one.</summary>
    Task<long?> EstimateAsync(EntityModel entity, CancellationToken cancellationToken);

    /// <summary>Returns totals, one row for each group. Each row holds the group values, then the totals.</summary>
    Task<IReadOnlyList<object?[]>> AggregateAsync(EntityQuery query, IReadOnlyList<Grouping> groups, IReadOnlyList<Aggregate> aggregates, CancellationToken cancellationToken);

    /// <summary>Adds a row and returns its key.</summary>
    /// <param name="entity">The entity.</param>
    /// <param name="values">The values by property name.</param>
    /// <param name="keepKey">True to store the given key even when the database would create one. Used to restore a record.</param>
    /// <param name="cancellationToken">Stops the work.</param>
    Task<IReadOnlyList<object>> InsertAsync(EntityModel entity, IReadOnlyDictionary<string, object?> values, bool keepKey, CancellationToken cancellationToken);

    /// <summary>Changes a row. Returns false when it no longer exists.</summary>
    Task<bool> UpdateAsync(EntityModel entity, IReadOnlyList<object> key, IReadOnlyDictionary<string, object?> values, CancellationToken cancellationToken);

    /// <summary>Deletes a row. Returns false when it no longer exists.</summary>
    Task<bool> DeleteAsync(EntityModel entity, IReadOnlyList<object> key, CancellationToken cancellationToken);

    /// <summary>Keeps others from changing a row until the transaction ends.</summary>
    Task LockAsync(EntityModel entity, IReadOnlyList<object> key, CancellationToken cancellationToken);

    /// <summary>Adds a many-to-many link.</summary>
    Task LinkAsync(LinkedFrom from, IReadOnlyList<object> target, CancellationToken cancellationToken);

    /// <summary>Removes a many-to-many link.</summary>
    Task UnlinkAsync(LinkedFrom from, IReadOnlyList<object> target, CancellationToken cancellationToken);

    /// <summary>The open connection.</summary>
    DbConnection Connection { get; }

    /// <summary>The current transaction.</summary>
    DbTransaction? Transaction { get; }
}

/// <summary>What to read from one entity.</summary>
/// <param name="Entity">The entity to read.</param>
public sealed record EntityQuery(EntityModel Entity)
{
    /// <summary>The paths to return.</summary>
    public IReadOnlyList<string> Select { get; init; } = [];

    /// <summary>The condition rows must meet.</summary>
    public Filter? Filter { get; init; }

    /// <summary>The order of rows.</summary>
    public IReadOnlyList<Sort> Sort { get; init; } = [];

    /// <summary>Rows to skip.</summary>
    public int Skip { get; init; }

    /// <summary>The most rows to return. For totals, the most groups, with the highest first total first.</summary>
    public int? Take { get; init; }

    /// <summary>Reads only rows that are linked from one parent row.</summary>
    public LinkedFrom? Via { get; init; }
}

/// <summary>Limits a query to rows that one parent row links to.</summary>
/// <param name="Parent">The parent entity.</param>
/// <param name="Key">The key of the parent row.</param>
/// <param name="Navigation">The link to follow.</param>
public sealed record LinkedFrom(EntityModel Parent, IReadOnlyList<object> Key, NavigationModel Navigation);

/// <summary>The order of rows.</summary>
/// <param name="Path">The path to sort by.</param>
/// <param name="Descending">True for highest first.</param>
public sealed record Sort(string Path, bool Descending = false);

/// <summary>How dates are grouped.</summary>
public enum DateUnit
{
    /// <summary>One group for each day.</summary>
    Day,

    /// <summary>One group for each month.</summary>
    Month,

    /// <summary>One group for each year.</summary>
    Year,
}

/// <summary>A value to group by.</summary>
/// <param name="Path">The path of the value.</param>
/// <param name="Unit">For dates, the size of a group.</param>
public sealed record Grouping(string Path, DateUnit? Unit = null);

/// <summary>A total.</summary>
/// <param name="Function">How rows are combined.</param>
/// <param name="Path">The path of the value. Not used for a count.</param>
public sealed record Aggregate(AggregateFunction Function, string? Path = null);

/// <summary>How rows are combined into one number.</summary>
public enum AggregateFunction
{
    /// <summary>The number of rows.</summary>
    Count,

    /// <summary>The total.</summary>
    Sum,

    /// <summary>The average.</summary>
    Average,

    /// <summary>The lowest value.</summary>
    Min,

    /// <summary>The highest value.</summary>
    Max,
}

/// <summary>A provider that finds its tables by name, because it knows no classes.</summary>
internal interface IPlainSource
{
    /// <summary>Tells which classes the panel uses, and the name of their table when the app gave one. They can have fields that no document has yet.</summary>
    void Expect(IReadOnlyList<(Type Type, string? Table)> classes);
}

/// <summary>A provider that can read a custom SELECT statement.</summary>
public interface IQuerySource
{
    /// <summary>Asks the database which columns a statement returns.</summary>
    /// <param name="services">Services of the current scope.</param>
    /// <param name="name">A name for the result.</param>
    /// <param name="query">The SELECT statement.</param>
    /// <param name="key">The name of the key column.</param>
    /// <param name="cancellationToken">Stops the work.</param>
    Task<EntityModel> DescribeAsync(IServiceProvider services, string name, string query, string key, CancellationToken cancellationToken);
}
