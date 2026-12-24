using System.Globalization;
using System.Text;
using Kalvato.Data;
using Kalvato.Languages;

namespace Kalvato.Sql;

/// <summary>
/// Writes one SQL statement. Table and column names come only from the database catalog, and every value becomes a parameter.
/// </summary>
internal sealed class SqlWriter(Dialect dialect)
{
    private readonly bool _isPostgres = dialect == Dialect.PostgreSql;
    private readonly Dictionary<string, string> _joins = new(StringComparer.Ordinal);
    private readonly StringBuilder _joinSql = new();
    private int _aliases;

    public List<object?> Values { get; } = [];

    public string List(EntityQuery query)
    {
        var root = Alias();
        var select = string.Join(", ", query.Select.Select(path => Read(root, query.Entity, DataPath.Resolve(query.Entity, path))));
        var where = Where(root, query);
        var order = string.Join(", ", query.Sort.Select(sort =>
            Path(root, query.Entity, DataPath.Resolve(query.Entity, sort.Path)) + (sort.Descending ? " desc" : "")));
        var sql = new StringBuilder($"select {(select.Length == 0 ? "1 as x" : select)} from {Source(query.Entity)} {root}{_joinSql}{where}");
        if (query.Take is null && query.Skip == 0)
        {
            return sql.Append(order.Length == 0 ? "" : $" order by {order}").ToString();
        }

        if (_isPostgres)
        {
            sql.Append(order.Length == 0 ? "" : $" order by {order}");
            sql.Append(query.Take is { } limit ? $" limit {Number(limit)}" : "").Append(query.Skip > 0 ? $" offset {Number(query.Skip)}" : "");
            return sql.ToString();
        }

        sql.Append(order.Length == 0 ? " order by (select null)" : $" order by {order}");
        return sql.Append(CultureInfo.InvariantCulture, $" offset {query.Skip} rows")
            .Append(query.Take is { } take ? $" fetch next {Number(take)} rows only" : "").ToString();
    }

    public string Count(EntityQuery query, int limit) =>
        $"select count(*) from ({List(query with { Select = [], Sort = [], Skip = 0, Take = limit })}) counted";

    public string Aggregate(EntityQuery query, IReadOnlyList<Grouping> groups, IReadOnlyList<Aggregate> aggregates)
    {
        var root = Alias();
        var keys = groups.Select(group => Unit(Path(root, query.Entity, DataPath.Resolve(query.Entity, group.Path)), DataPath.Resolve(query.Entity, group.Path), group.Unit)).ToList();
        var totals = aggregates.Select(aggregate => Total(root, query.Entity, aggregate)).ToList();
        var where = Where(root, query);
        var by = keys.Count == 0 ? "" : $" group by {string.Join(", ", keys)}";
        var limit = query.Take is not { } most ? "" : $" order by {totals[0]} desc" + (_isPostgres ? $" nulls last limit {Number(most)}" : $" offset 0 rows fetch next {Number(most)} rows only");
        return $"select {string.Join(", ", keys.Concat(totals))} from {Source(query.Entity)} {root}{_joinSql}{where}{by}{limit}";
    }

    public string Insert(EntityModel entity, IReadOnlyDictionary<string, object?> values, bool keepKey)
    {
        var properties = values.Keys.Select(name => entity.FindProperty(name)!).ToList();
        var columns = string.Join(", ", properties.Select(p => dialect.Quote(p.Column!)));
        var parameters = string.Join(", ", properties.Select(p => Parameter(values[p.Name], p)));
        var table = dialect.Table(entity.Schema, entity.Table!);
        var keys = entity.Key.Select(name => dialect.Quote(entity.FindProperty(name)!.Column!)).ToList();
        if (_isPostgres)
        {
            var body = properties.Count == 0 ? "default values" : $"({columns}) {(keepKey ? "overriding system value " : "")}values ({parameters})";
            return $"insert into {table} {body} returning {string.Join(", ", keys)}";
        }

        // OUTPUT without INTO fails on tables with triggers, so the key goes through a table variable.
        var types = string.Join(", ", entity.Key.Select((name, index) => $"k{index} {entity.FindProperty(name)!.ColumnType}{Precision(entity.FindProperty(name)!)}"));
        var into = $"output {string.Join(", ", keys.Select(key => $"inserted.{key}"))} into @keys";
        var insert = properties.Count == 0 ? $"insert into {table} {into} default values" : $"insert into {table} ({columns}) {into} values ({parameters})";
        return $"declare @keys table ({types}); {insert}; select * from @keys;";
    }

    public string Update(EntityModel entity, IReadOnlyList<object> key, IReadOnlyDictionary<string, object?> values)
    {
        var set = string.Join(", ", values.Select(pair => $"{dialect.Quote(entity.FindProperty(pair.Key)!.Column!)} = {Parameter(pair.Value, entity.FindProperty(pair.Key)!)}"));
        return $"update {dialect.Table(entity.Schema, entity.Table!)} set {set} where {Key(entity, key)}";
    }

    public string Delete(EntityModel entity, IReadOnlyList<object> key) => $"delete from {dialect.Table(entity.Schema, entity.Table!)} where {Key(entity, key)}";

    public string Lock(EntityModel entity, IReadOnlyList<object> key) => dialect.LockSql(dialect.Table(entity.Schema, entity.Table!), Key(entity, key));

    /// <summary>Adds or removes a row of a join table. The keys are read from both sides, so other unique keys work too.</summary>
    public string Link(LinkedFrom from, IReadOnlyList<object> target, bool add)
    {
        var navigation = from.Navigation;
        var join = navigation.Join!;
        var table = dialect.Table(join.Schema, join.Table);
        var local = navigation.LocalKey.Select(name => "a." + dialect.Quote(from.Parent.FindProperty(name)!.Column!)).ToList();
        var remote = navigation.TargetKey.Select(name => "b." + dialect.Quote(navigation.Target.FindProperty(name)!.Column!)).ToList();
        var pairs = join.LocalColumns.Zip(local).Concat(join.TargetColumns.Zip(remote)).ToList();
        var source = $"{Source(from.Parent)} a cross join {Source(navigation.Target)} b";
        var keys = $"{Key(from.Parent, from.Key, "a.")} and {Key(navigation.Target, target, "b.")}";
        var match = string.Join(" and ", pairs.Select(pair => $"j.{dialect.Quote(pair.First)} = {pair.Second}"));
        return add
            ? $"insert into {table} ({string.Join(", ", pairs.Select(pair => dialect.Quote(pair.First)))}) select {string.Join(", ", pairs.Select(pair => pair.Second))} from {source} where {keys} and not exists (select 1 from {table} j where {match})"
            : _isPostgres
                ? $"delete from {table} j using {source} where {keys} and {match}"
                : $"delete j from {table} j join ({source}) on {match} where {keys}";
    }

    private string Key(EntityModel entity, IReadOnlyList<object> key, string prefix = "") => string.Join(" and ", entity.Key.Zip(key, (name, value) =>
        $"{prefix}{dialect.Quote(entity.FindProperty(name)!.Column!)} = {Parameter(value, entity.FindProperty(name)!)}"));

    private string Source(EntityModel entity) => entity.Query is { } query ? $"({query.Trim().TrimEnd(';')})" : dialect.Table(entity.Schema, entity.Table!);

    private string Where(string root, EntityQuery query)
    {
        var parts = new List<string>();
        if (query.Via is { } via)
        {
            var (navigation, parent, link) = (via.Navigation, Alias(), Alias());
            var on = navigation.Join is { } join
                ? $" join {dialect.Table(join.Schema, join.Table)} {link} on {Pairs(link, join.LocalColumns, parent, Columns(via.Parent, navigation.LocalKey))} where {Pairs(link, join.TargetColumns, root, Columns(query.Entity, navigation.TargetKey))}"
                : $" where {Pairs(root, Columns(query.Entity, navigation.TargetKey), parent, Columns(via.Parent, navigation.LocalKey))}";
            parts.Add($"exists (select 1 from {Source(via.Parent)} {parent}{on} and {Key(via.Parent, via.Key, parent + ".")})");
        }

        if (query.Filter is not null)
        {
            parts.Add(Filter(root, query.Entity, query.Filter));
        }

        return parts.Count == 0 ? "" : " where " + string.Join(" and ", parts);
    }

    private string Filter(string root, EntityModel entity, Filter filter) => filter switch
    {
        FilterGroup { Items.Count: 0 } group => group.IsAny ? "1 = 0" : "1 = 1",
        FilterGroup group => "(" + string.Join(group.IsAny ? " or " : " and ", group.Items.Select(item => Filter(root, entity, item))) + ")",

        // A missing value makes a comparison neither true nor false in SQL. In C# it is simply false.
        FilterNot not => $"case when {Filter(root, entity, not.Inner)} then 1 else 0 end = 0",
        FilterLinked linked => Linked(root, entity, linked),
        FilterCondition condition => Condition(root, entity, condition),
        _ => throw new NotSupportedException(filter.GetType().Name),
    };

    private string Linked(string root, EntityModel entity, FilterLinked linked)
    {
        var navigation = entity.FindNavigation(linked.Navigation) ?? throw new KalvatoConfigurationException($"'{linked.Navigation}' is not a link on {entity.Name}.");

        // The inner condition needs its own joins, so it gets its own statement.
        var inner = new SqlWriter(dialect) { _aliases = _aliases + 100 };
        inner.Values.AddRange(Values);
        var target = inner.Alias();
        var condition = linked.Inner is null ? "" : " and " + inner.Filter(target, navigation.Target, linked.Inner);
        Values.AddRange(inner.Values.Skip(Values.Count));
        return $"exists (select 1 from {Source(navigation.Target)} {target}{inner._joinSql} where {On(root, entity, navigation, target)}{condition})";
    }

    /// <summary>Connects a row to linked rows, through the join table when there is one.</summary>
    private string On(string root, EntityModel entity, NavigationModel navigation, string target)
    {
        var local = Columns(entity, navigation.LocalKey);
        var remote = Columns(navigation.Target, navigation.TargetKey);
        if (navigation.Join is not { } join)
        {
            return Pairs(target, remote, root, local);
        }

        var link = Alias();
        return $"exists (select 1 from {dialect.Table(join.Schema, join.Table)} {link} where {Pairs(link, join.LocalColumns, root, local)} and {Pairs(link, join.TargetColumns, target, remote)})";
    }

    private string Condition(string root, EntityModel entity, FilterCondition condition)
    {
        var path = DataPath.Resolve(entity, condition.Path);
        var column = Path(root, entity, path);
        var property = path.Property;
        switch (condition.Operator)
        {
            case FilterOperator.IsNull:
                return $"{column} is null";
            case FilterOperator.IsNotNull:
                return $"{column} is not null";
            case FilterOperator.In:
                var items = ((System.Collections.IEnumerable)condition.Value!).Cast<object?>().Select(value => Parameter(value, property)).ToList();
                return items.Count == 0 ? "1 = 0" : $"{column} in ({string.Join(", ", items)})";
            case FilterOperator.Contains or FilterOperator.StartsWith or FilterOperator.EndsWith:
                var text = ((string)condition.Value!).Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal)
                    .Replace("_", "\\_", StringComparison.Ordinal).Replace("[", _isPostgres ? "[" : "\\[", StringComparison.Ordinal);
                Values.Add((condition.Operator == FilterOperator.StartsWith ? "" : "%") + text + (condition.Operator == FilterOperator.EndsWith ? "" : "%"));
                var isPlain = property?.ColumnType is "text" or "character varying" || !_isPostgres;
                return $"{column}{(isPlain ? "" : "::text")} {(_isPostgres ? "ilike" : "like")} @p{Values.Count - 1} escape '\\'";
            case FilterOperator.Equal:
                return $"{column} = {Parameter(condition.Value, property)}";
            case FilterOperator.NotEqual:
                return $"({column} <> {Parameter(condition.Value, property)} or {column} is null)";
        }

        if (path.Type == typeof(Guid) || path.Type == typeof(bool))
        {
            throw KalvatoException.Invalid(Text.Get("'{name}' cannot be compared by size.", ("name", path.Text)));
        }

        var symbol = condition.Operator switch
        {
            FilterOperator.Less => "<",
            FilterOperator.LessOrEqual => "<=",
            FilterOperator.Greater => ">",
            _ => ">=",
        };
        return $"{column} {symbol} {Parameter(condition.Value, property)}";
    }

    private string Read(string root, EntityModel entity, DataPath path)
    {
        var column = Path(root, entity, path);
        return path.Property?.ReadAsText != true ? column : _isPostgres ? $"{column}::text" : $"convert(nvarchar(max), {column})";
    }

    private string Path(string root, EntityModel entity, DataPath path)
    {
        var (alias, current, key) = (root, entity, root);
        foreach (var navigation in path.Navigations)
        {
            key += "." + navigation.Name;
            if (!_joins.TryGetValue(key, out var joined))
            {
                _joins[key] = joined = Alias();
                _joinSql.Append(CultureInfo.InvariantCulture, $" left join {Source(navigation.Target)} {joined} on {Pairs(joined, Columns(navigation.Target, navigation.TargetKey), alias, Columns(current, navigation.LocalKey))}");
            }

            (alias, current) = (joined, navigation.Target);
        }

        if (path.Counted is not { } counted)
        {
            return $"{alias}.{dialect.Quote(path.Property!.Column!)}";
        }

        var child = Alias();
        return $"(select count(*) from {Source(counted.Target)} {child} where {On(alias, current, counted, child)})";
    }

    private string Total(string root, EntityModel entity, Aggregate aggregate)
    {
        if (aggregate.Function == AggregateFunction.Count)
        {
            return "count(*)";
        }

        var path = DataPath.Resolve(entity, aggregate.Path!);
        var column = Path(root, entity, path);
        var isWhole = Resources.Defaults.IsWholeNumber(path.Type);
        return aggregate.Function switch
        {
            AggregateFunction.Sum => isWhole ? $"cast(sum(cast({column} as bigint)) as bigint)" : $"sum({column})",
            AggregateFunction.Average => isWhole ? $"avg(cast({column} as {(_isPostgres ? "double precision" : "float")}))" : $"avg({column})",
            AggregateFunction.Min => $"min({column})",
            _ => $"max({column})",
        };
    }

    private string Unit(string column, DataPath path, DateUnit? unit)
    {
        if (unit is null)
        {
            return column;
        }

        var name = unit.ToString()!.ToLowerInvariant();
        return _isPostgres
            ? $"date_trunc('{name}', {column}{(path.Property!.IsUtc ? " at time zone 'UTC'" : "")})::date"
            : unit switch
            {
                DateUnit.Day => $"cast({column} as date)",
                DateUnit.Month => $"datefromparts(year({column}), month({column}), 1)",
                _ => $"datefromparts(year({column}), 1, 1)",
            };
    }

    private string Parameter(object? value, PropertyModel? property)
    {
        Values.Add(SqlValues.ToDatabase(value, property));
        var name = "@p" + (Values.Count - 1).ToString(CultureInfo.InvariantCulture);

        // PostgreSQL does not compare text with enums, json and similar types unless it is told what the text means.
        return _isPostgres && property is { ColumnType: { } type } && (property.EnumValues is not null || !Plain.Contains(type)) ? $"cast({name} as {type})"
            : !_isPostgres && property?.ColumnType is { } ansi && (ansi.StartsWith("varchar", StringComparison.Ordinal) || ansi.StartsWith("char", StringComparison.Ordinal))
                ? $"cast({name} as {ansi})" : name;
    }

    private static readonly HashSet<string> Plain =
        ["text", "character varying", "integer", "bigint", "smallint", "boolean", "uuid", "numeric", "double precision", "real", "date", "timestamp with time zone", "timestamp without time zone", "time without time zone", "interval", "bytea"];

    private static string Precision(PropertyModel property) =>
        property.ColumnType is "decimal" or "numeric" ? $"(38, {property.Scale ?? 0})" : "";

    private string Pairs(string left, IReadOnlyList<string> leftColumns, string right, IReadOnlyList<string> rightColumns) =>
        string.Join(" and ", leftColumns.Zip(rightColumns, (l, r) => $"{left}.{dialect.Quote(l)} = {right}.{dialect.Quote(r)}"));

    private static IReadOnlyList<string> Columns(EntityModel entity, IReadOnlyList<string> names) => [.. names.Select(name => entity.FindProperty(name)!.Column!)];

    private string Number(int value)
    {
        Values.Add(value);
        return "@p" + (Values.Count - 1).ToString(CultureInfo.InvariantCulture);
    }

    private string Alias() => "t" + (_aliases++).ToString(CultureInfo.InvariantCulture);
}

/// <summary>Moves values between .NET types and the types the database driver uses.</summary>
internal static class SqlValues
{
    public static object? ToDatabase(object? value, PropertyModel? property) => value switch
    {
        Enum choice when property?.StoreType is { } store => store == typeof(string) ? choice.ToString() : Convert.ChangeType(choice, store, CultureInfo.InvariantCulture),
        Enum choice => choice.ToString(),
        TimeOnly time => time.ToTimeSpan(),
        _ => value,
    };

    public static object? FromDatabase(object? value, Type type)
    {
        if (value is null or DBNull)
        {
            return null;
        }

        return type.IsInstanceOfType(value) ? value : value switch
        {
            string text when type.IsEnum => Enum.TryParse(type, text.Replace("_", "", StringComparison.Ordinal), ignoreCase: true, out var choice) ? choice : null,
            _ when type.IsEnum => Enum.ToObject(type, value),
            DateTime date when type == typeof(DateOnly) => DateOnly.FromDateTime(date),
            TimeSpan time when type == typeof(TimeOnly) => TimeOnly.FromTimeSpan(time),
            IConvertible when typeof(IConvertible).IsAssignableFrom(type) => Convert.ChangeType(value, type, CultureInfo.InvariantCulture),
            _ => value,
        };
    }
}
