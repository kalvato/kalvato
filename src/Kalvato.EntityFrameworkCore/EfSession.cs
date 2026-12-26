using System.Data.Common;
using System.Linq.Expressions;
using System.Reflection;
using Kalvato.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Storage;

namespace Kalvato.EntityFrameworkCore;

/// <summary>One unit of work on a DbContext.</summary>
internal sealed class EfSession(DbContext context) : IDataSession
{
    private readonly EfRules _rules = EfRules.Of(context);

    public DbConnection Connection => context.Database.GetDbConnection();

    public DbTransaction? Transaction => context.Database.CurrentTransaction?.GetDbTransaction();

    public async Task<IReadOnlyList<object?[]>> ListAsync(EntityQuery query, CancellationToken cancellationToken) => await Rows(query).ToListAsync(cancellationToken);

    public IAsyncEnumerable<object?[]> StreamAsync(EntityQuery query, CancellationToken cancellationToken) => Rows(query).AsAsyncEnumerable();

    private IQueryable<object?[]> Rows(EntityQuery query)
    {
        var source = Source(query);
        var ordered = false;
        foreach (var sort in query.Sort)
        {
            var key = EfExpressions.Lambda(query.Entity, row => EfExpressions.Sortable(EfExpressions.Path(row, DataPath.Resolve(query.Entity, sort.Path)), _rules));
            var method = (ordered ? "ThenBy" : "OrderBy") + (sort.Descending ? "Descending" : "");
            source = Call(source, method, [query.Entity.ClrType!, key.ReturnType], Expression.Quote(key));
            ordered = true;
        }

        if (query.Skip > 0)
        {
            source = Call(source, nameof(Queryable.Skip), [query.Entity.ClrType!], Constant(query.Skip));
        }

        if (query.Take is { } take)
        {
            source = Call(source, nameof(Queryable.Take), [query.Entity.ClrType!], Constant(take));
        }

        var select = EfExpressions.Lambda(query.Entity, row => Expression.NewArrayInit(
            typeof(object), query.Select.Select(path => EfExpressions.Box(EfExpressions.Path(row, DataPath.Resolve(query.Entity, path))))));
        return (IQueryable<object?[]>)Call(source, nameof(Queryable.Select), [query.Entity.ClrType!, typeof(object[])], Expression.Quote(select));
    }

    public async Task<int> CountAsync(EntityQuery query, int limit, CancellationToken cancellationToken)
    {
        var type = query.Entity.ClrType!;
        var source = Call(Source(query), nameof(Queryable.Take), [type], Constant(limit));
        return await Invoke<int>(nameof(EntityFrameworkQueryableExtensions.CountAsync), type, source, cancellationToken);
    }

    public async Task<long?> EstimateAsync(EntityModel entity, CancellationToken cancellationToken)
    {
        if (entity.Table is null)
        {
            return null;
        }

        await context.Database.OpenConnectionAsync(cancellationToken);
        try
        {
            return await Dialect.For(Connection).EstimateAsync(Connection, Transaction, entity.Schema, entity.Table, cancellationToken);
        }
        finally
        {
            await context.Database.CloseConnectionAsync();
        }
    }

    public async Task<IReadOnlyList<object?[]>> AggregateAsync(
        EntityQuery query, IReadOnlyList<Grouping> groups, IReadOnlyList<Aggregate> aggregates, CancellationToken cancellationToken)
    {
        if (groups.Count > 2)
        {
            throw KalvatoException.Invalid("Totals can be grouped by at most two values.");
        }

        var type = query.Entity.ClrType!;
        Type[] keyTypes = [typeof(int), typeof(int)];
        var key = EfExpressions.Lambda(query.Entity, row =>
        {
            var parts = new Expression[] { Expression.Constant(1), Expression.Constant(1) };
            for (var index = 0; index < groups.Count; index++)
            {
                parts[index] = GroupValue(EfExpressions.Path(row, DataPath.Resolve(query.Entity, groups[index].Path)), groups[index].Unit);
                keyTypes[index] = parts[index].Type;
            }

            var keyType = typeof(GroupKey<,>).MakeGenericType(keyTypes);
            return Expression.New(keyType.GetConstructors()[0], parts, keyType.GetProperty("First")!, keyType.GetProperty("Second")!);
        });
        var grouped = Call(Source(query), nameof(Queryable.GroupBy), [type, key.ReturnType], Expression.Quote(key));

        var group = Expression.Parameter(typeof(IGrouping<,>).MakeGenericType(key.ReturnType, type), "g");
        var values = new List<Expression>();
        string[] names = ["First", "Second"];
        values.AddRange(names.Take(groups.Count).Select(name => EfExpressions.Box(Expression.Property(Expression.Property(group, "Key"), name))));
        values.AddRange(aggregates.Select(aggregate => EfExpressions.Box(Total(group, query.Entity, aggregate, _rules))));
        var select = Expression.Lambda(Expression.NewArrayInit(typeof(object), values), group);
        if (query.Take is { } most)
        {
            // PostgreSQL would put groups without a value first.
            var total = Total(group, query.Entity, aggregates[0], _rules);
            var order = Expression.Lambda(total, group);
            var isEmpty = Expression.Lambda(total.Type.IsValueType && Nullable.GetUnderlyingType(total.Type) is null ? Expression.Constant(false) : Expression.Equal(total, Expression.Constant(null, total.Type)), group);
            if (isEmpty.Body is not ConstantExpression)
            {
                grouped = Call(grouped, nameof(Queryable.OrderBy), [group.Type, typeof(bool)], Expression.Quote(isEmpty));
            }

            grouped = Call(grouped, isEmpty.Body is ConstantExpression ? nameof(Queryable.OrderByDescending) : nameof(Queryable.ThenByDescending), [group.Type, order.ReturnType], Expression.Quote(order));
            grouped = Call(grouped, nameof(Queryable.Take), [group.Type], Expression.Constant(most));
        }

        var rows = await ((IQueryable<object?[]>)Call(grouped, nameof(Queryable.Select), [group.Type, typeof(object[])], Expression.Quote(select))).ToListAsync(cancellationToken);
        foreach (var row in rows)
        {
            for (var index = 0; index < groups.Count; index++)
            {
                row[index] = (groups[index].Unit, row[index]) switch
                {
                    (DateUnit.Month, int month) => new DateOnly(month / 100, month % 100, 1),
                    (DateUnit.Year, int year) => new DateOnly(year, 1, 1),
                    (DateUnit.Day, DateTime day) => DateOnly.FromDateTime(day),
                    _ => row[index],
                };
            }

            // Some totals had to be made of another type.
            for (var index = 0; _rules.IsSqlite && index < aggregates.Count; index++)
            {
                if (aggregates[index].Path is { } text && DataPath.Resolve(query.Entity, text).Type is var wanted && (wanted == typeof(decimal) || wanted == typeof(DateTimeOffset)))
                {
                    row[groups.Count + index] = DatabaseValue.Read(row[groups.Count + index], wanted);
                }
            }
        }

        return rows.Count > 0 || groups.Count > 0
            ? rows
            : [[.. aggregates.Select(aggregate => aggregate.Function == AggregateFunction.Count ? (object?)0 : null)]];
    }

    public async Task<IReadOnlyList<object>> InsertAsync(
        EntityModel entity, IReadOnlyDictionary<string, object?> values, bool keepKey, CancellationToken cancellationToken)
    {
        var item = Create(entity.ClrType!);
        var entry = context.Entry(item);
        Set(entry, values);
        entry.State = EntityState.Added;

        var identity = keepKey && !_rules.IgnoreCase && entity.Key.Any(name =>
            entry.Metadata.FindProperty(name)!.FindAnnotation("SqlServer:ValueGenerationStrategy")?.Value?.ToString() == "IdentityColumn"
            || (entity.FindProperty(name)!.IsGenerated && entity.FindProperty(name)!.Type != typeof(Guid)));
        var table = Dialect.SqlServer.Table(entity.Schema, entity.Table!);
        if (identity)
        {
            await ExecuteAsync($"set identity_insert {table} on", [], cancellationToken);
        }

        try
        {
            await HistoryInterceptor.SaveOwnAsync(context, cancellationToken);
        }
        finally
        {
            if (identity)
            {
                await ExecuteAsync($"set identity_insert {table} off", [], cancellationToken);
            }
        }

        return [.. entity.Key.Select(name => entry.Property(name).CurrentValue!)];
    }

    public async Task<bool> UpdateAsync(
        EntityModel entity, IReadOnlyList<object> key, IReadOnlyDictionary<string, object?> values, CancellationToken cancellationToken)
    {
        if (await LoadAsync(entity, key, cancellationToken) is not { } item)
        {
            return false;
        }

        Set(context.Entry(item), values);
        await HistoryInterceptor.SaveOwnAsync(context, cancellationToken);
        return true;
    }

    public async Task<bool> DeleteAsync(EntityModel entity, IReadOnlyList<object> key, CancellationToken cancellationToken)
    {
        if (await LoadAsync(entity, key, cancellationToken) is not { } item)
        {
            return false;
        }

        context.Remove(item);
        await HistoryInterceptor.SaveOwnAsync(context, cancellationToken);
        return true;
    }

    public async Task LockAsync(EntityModel entity, IReadOnlyList<object> key, CancellationToken cancellationToken)
    {
        if (entity.Table is null)
        {
            return;
        }

        var dialect = Dialect.For(Connection);
        var type = context.Model.FindEntityType(entity.ClrType!)!;
        var values = entity.Key.Zip(key, (name, value) =>
            dialect.Value(type.FindProperty(name)!.GetRelationalTypeMapping().Converter?.ConvertToProvider(value) ?? value, entity.FindProperty(name))).ToList();
        var where = string.Join(" and ", entity.Key.Select((name, index) => $"{dialect.Quote(entity.FindProperty(name)!.Column!)} = @p{index}"));
        await ExecuteAsync(dialect.LockSql(dialect.Table(entity.Schema, entity.Table), where), values, cancellationToken);
    }

    public async Task LinkAsync(LinkedFrom from, IReadOnlyList<object> target, CancellationToken cancellationToken)
    {
        var (collection, _) = await OpenLinkAsync(from, target, cancellationToken);
        var item = await LoadAsync(from.Navigation.Target, target, cancellationToken) ?? throw KalvatoException.NotFound();
        if (collection.CurrentValue?.Cast<object>().Contains(item) != true)
        {
            Change(collection, item, "Add");
            await HistoryInterceptor.SaveOwnAsync(context, cancellationToken);
        }
    }

    public async Task UnlinkAsync(LinkedFrom from, IReadOnlyList<object> target, CancellationToken cancellationToken)
    {
        var (collection, _) = await OpenLinkAsync(from, target, cancellationToken);
        var item = await LoadAsync(from.Navigation.Target, target, cancellationToken) ?? throw KalvatoException.NotFound();
        if (collection.CurrentValue?.Cast<object>().Contains(item) == true)
        {
            Change(collection, item, "Remove");
            await HistoryInterceptor.SaveOwnAsync(context, cancellationToken);
        }
    }

    private async Task<(CollectionEntry Collection, object Parent)> OpenLinkAsync(LinkedFrom from, IReadOnlyList<object> target, CancellationToken cancellationToken)
    {
        var parent = await LoadAsync(from.Parent, from.Key, cancellationToken) ?? throw KalvatoException.NotFound();
        var collection = context.Entry(parent).Collection(from.Navigation.Name);

        // Loads only the link in question, because the whole collection could be large.
        var filter = EfExpressions.Lambda(from.Navigation.Target, row => EfExpressions.Filter(
            row, from.Navigation.Target, Engine.PanelEngine.KeyFilter(from.Navigation.Target, target), _rules));
        var query = Call(collection.Query(), nameof(Queryable.Where), [from.Navigation.Target.ClrType!], Expression.Quote(filter));
        await InvokeTask(nameof(EntityFrameworkQueryableExtensions.LoadAsync), from.Navigation.Target.ClrType!, query, cancellationToken);
        return (collection, parent);
    }

    private static void Change(CollectionEntry collection, object item, string method)
    {
        var accessor = ((Microsoft.EntityFrameworkCore.Metadata.INavigationBase)collection.Metadata).GetCollectionAccessor()!;
        var owner = collection.EntityEntry.Entity;
        if (method == "Add")
        {
            accessor.Add(owner, item, forMaterialization: false);
        }
        else
        {
            accessor.Remove(owner, item);
        }
    }

    private async Task ExecuteAsync(string sql, IReadOnlyList<object?> values, CancellationToken cancellationToken)
    {
        await using var command = Dialect.Command(Connection, Transaction, sql, values);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private async Task<object?> LoadAsync(EntityModel entity, IReadOnlyList<object> key, CancellationToken cancellationToken)
    {
        var query = new EntityQuery(entity) { Filter = Engine.PanelEngine.KeyFilter(entity, key) };
        var method = typeof(EfSession).GetMethod(nameof(FirstAsync), BindingFlags.NonPublic | BindingFlags.Static)!.MakeGenericMethod(entity.ClrType!);
        return await (Task<object?>)method.Invoke(null, [Source(query, tracked: true), cancellationToken])!;
    }

    private static async Task<object?> FirstAsync<T>(IQueryable source, CancellationToken cancellationToken) =>
        await ((IQueryable<T>)source).FirstOrDefaultAsync(cancellationToken);

    private void Set(EntityEntry entry, IReadOnlyDictionary<string, object?> values)
    {
        foreach (var (path, value) in values)
        {
            var parts = path.Split('.');
            if (parts.Length == 1)
            {
                entry.Property(path).CurrentValue = value;
            }
            else if (entry.Metadata.FindComplexProperty(parts[0]) is not null)
            {
                entry.ComplexProperty(parts[0]).Property(parts[1]).CurrentValue = value;
            }
            else
            {
                var owned = entry.Reference(parts[0]);
                if (owned.CurrentValue is null)
                {
                    owned.CurrentValue = Create(owned.Metadata.TargetEntityType.ClrType);
                    context.ChangeTracker.DetectChanges();
                }

                owned.TargetEntry!.Property(parts[1]).CurrentValue = value;
            }
        }
    }

    private static object Create(Type type)
    {
        try
        {
            return Activator.CreateInstance(type, nonPublic: true)!;
        }
        catch (MissingMethodException)
        {
            throw new KalvatoConfigurationException($"{type.Name} needs a constructor without parameters, which can be private, before the panel can create records.");
        }
    }

    private IQueryable Source(EntityQuery query, bool tracked = false)
    {
        var type = query.Entity.ClrType!;
        IQueryable source;
        if (query.Via is { } via)
        {
            var parent = (IQueryable)SetMethod.MakeGenericMethod(via.Parent.ClrType!).Invoke(context, null)!;
            var where = EfExpressions.Lambda(via.Parent, row => EfExpressions.Filter(row, via.Parent, Engine.PanelEngine.KeyFilter(via.Parent, via.Key), _rules));
            var row = Expression.Parameter(via.Parent.ClrType!, "p");
            var many = Expression.Lambda(
                typeof(Func<,>).MakeGenericType(via.Parent.ClrType!, typeof(IEnumerable<>).MakeGenericType(type)), EfExpressions.Collection(row, via.Navigation), row);
            source = Call(
                Call(parent, nameof(Queryable.Where), [via.Parent.ClrType!], Expression.Quote(where)),
                nameof(Queryable.SelectMany), [via.Parent.ClrType!, type], Expression.Quote(many));
        }
        else
        {
            source = (IQueryable)SetMethod.MakeGenericMethod(type).Invoke(context, null)!;
        }

        if (!tracked)
        {
            source = (IQueryable)typeof(EntityFrameworkQueryableExtensions).GetMethod(nameof(EntityFrameworkQueryableExtensions.AsNoTracking))!
                .MakeGenericMethod(type).Invoke(null, [source])!;
        }

        return query.Filter is null ? source : Call(
            source, nameof(Queryable.Where), [type],
            Expression.Quote(EfExpressions.Lambda(query.Entity, row => EfExpressions.Filter(row, query.Entity, query.Filter, _rules))));
    }

    private static Expression GroupValue(Expression value, DateUnit? unit)
    {
        if (unit is null)
        {
            return value;
        }

        var type = Nullable.GetUnderlyingType(value.Type) ?? value.Type;
        var isNullable = type != value.Type;
        var date = isNullable ? Expression.Property(value, "Value") : value;
        var part = unit switch
        {
            DateUnit.Year => Expression.Property(date, "Year"),
            DateUnit.Month => Expression.Add(Expression.Multiply(Expression.Property(date, "Year"), Expression.Constant(100)), Expression.Property(date, "Month")),
            _ => type == typeof(DateOnly) ? date : Expression.Property(date, "Date"),
        };
        if (!isNullable)
        {
            return part;
        }

        var result = typeof(Nullable<>).MakeGenericType(part.Type);
        return Expression.Condition(
            Expression.Equal(value, Expression.Constant(null, value.Type)), Expression.Constant(null, result), Expression.Convert(part, result));
    }

    private static Expression Total(ParameterExpression group, EntityModel entity, Aggregate aggregate, EfRules rules)
    {
        var type = entity.ClrType!;
        if (aggregate.Function == AggregateFunction.Count)
        {
            return Expression.Call(typeof(Enumerable), nameof(Enumerable.Count), [type], group);
        }

        var path = DataPath.Resolve(entity, aggregate.Path!);
        var target = typeof(Nullable<>).MakeGenericType(path.Type);
        if (aggregate.Function is AggregateFunction.Sum or AggregateFunction.Average)
        {
            target = path.Type == typeof(decimal) ? typeof(decimal?) : path.Type == typeof(double) || path.Type == typeof(float) ? typeof(double?) : typeof(long?);
        }

        var selector = EfExpressions.Lambda(entity, row => EfExpressions.Sortable(Expression.Convert(EfExpressions.Path(row, path), target), rules));
        target = selector.ReturnType;
        return aggregate.Function is AggregateFunction.Sum or AggregateFunction.Average
            ? Expression.Call(typeof(Enumerable), aggregate.Function.ToString(), [type], group, selector)
            : Expression.Call(typeof(Enumerable), aggregate.Function.ToString(), [type, target], group, selector);
    }

    private static readonly MethodInfo SetMethod = typeof(DbContext).GetMethod(nameof(DbContext.Set), Type.EmptyTypes)!;

    private static IQueryable Call(IQueryable source, string method, Type[] types, params Expression[] arguments) =>
        source.Provider.CreateQuery(Expression.Call(typeof(Queryable), method, types, [source.Expression, .. arguments]));

    /// <summary>Keeps paging numbers out of the query text, so that EF Core can reuse the plan.</summary>
    private static MemberExpression Constant(int value) => Expression.Field(Expression.Constant(new Number { Value = value }), nameof(Number.Value));

    private static async Task<T> Invoke<T>(string method, Type type, IQueryable source, CancellationToken cancellationToken) =>
        await (Task<T>)Extension(method, type).Invoke(null, [source, cancellationToken])!;

    private static async Task InvokeTask(string method, Type type, IQueryable source, CancellationToken cancellationToken) =>
        await (Task)Extension(method, type).Invoke(null, [source, cancellationToken])!;

    private static MethodInfo Extension(string method, Type type) => typeof(EntityFrameworkQueryableExtensions).GetMethods()
        .Single(item => item.Name == method && item.IsGenericMethodDefinition && item.GetGenericArguments().Length == 1 && item.GetParameters().Length == 2)
        .MakeGenericMethod(type);

    private sealed class Number
    {
        public int Value;
    }

    private sealed class GroupKey<TFirst, TSecond>(TFirst first, TSecond second)
    {
        public TFirst First { get; } = first;

        public TSecond Second { get; } = second;
    }
}
