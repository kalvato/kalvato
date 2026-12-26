using System.Text.RegularExpressions;
using Kalvato.Data;
using Kalvato.Languages;
using MongoDB.Bson;

namespace Kalvato.Mongo;

/// <summary>
/// Writes one aggregation. Collections and fields come only from the model, and values are always BSON values, so no text of a user becomes part of a command.
/// </summary>
internal sealed class MongoWriter
{
    /// <summary>A condition that no document meets.</summary>
    private static readonly BsonDocument Nothing = new("$nor", new BsonArray { new BsonDocument() });

    private readonly Dictionary<string, string> _joins = new(StringComparer.Ordinal);
    private int _aliases;

    public List<BsonDocument> Stages { get; } = [];

    public void List(EntityQuery query, BsonDocument? via)
    {
        Where(query, via);
        if (query.Sort.Count > 0)
        {
            var order = new BsonDocument();
            foreach (var sort in query.Sort)
            {
                var field = Field(query.Entity, DataPath.Resolve(query.Entity, sort.Path));
                if (!order.Contains(field))
                {
                    order.Add(field, sort.Descending ? -1 : 1);
                }
            }

            Stages.Add(new("$sort", order));
        }

        if (query.Skip > 0)
        {
            Stages.Add(new("$skip", query.Skip));
        }

        if (query.Take is { } take)
        {
            Stages.Add(take > 0 ? new("$limit", take) : new("$match", Nothing));
        }

        // Links that are only shown are read last, for the rows of this page.
        var fields = query.Select.Select(path => Field(query.Entity, DataPath.Resolve(query.Entity, path))).ToList();
        var show = new BsonDocument("_id", 0);
        show.AddRange(fields.Select((field, index) => new BsonElement("c" + index, "$" + field)));
        Stages.Add(new("$project", fields.Count == 0 ? new BsonDocument("_id", 1) : show));
    }

    public void Count(EntityQuery query, BsonDocument? via, int limit)
    {
        Where(query, via);
        if (query.Skip > 0)
        {
            Stages.Add(new("$skip", query.Skip));
        }

        Stages.Add(limit > 0 ? new("$limit", limit) : new("$match", Nothing));
        Stages.Add(new("$count", "c0"));
    }

    /// <summary>Puts groups into g0, g1 and so on, totals into t0, t1, and the number of values behind a total into n0, n1.</summary>
    public void Aggregate(EntityQuery query, BsonDocument? via, IReadOnlyList<Grouping> groups, IReadOnlyList<Aggregate> aggregates)
    {
        Where(query, via);
        var keys = new BsonDocument();
        foreach (var (group, index) in groups.Select((group, index) => (group, index)))
        {
            var path = DataPath.Resolve(query.Entity, group.Path);
            BsonValue field = "$" + Field(query.Entity, path);
            if (group.Unit is { } unit)
            {
                var date = path.Property?.ColumnType == "date" ? field : new BsonDocument("$convert", new BsonDocument { ["input"] = field, ["to"] = "date", ["onError"] = BsonNull.Value, ["onNull"] = BsonNull.Value });
                field = new BsonDocument("$dateTrunc", new BsonDocument { ["date"] = date, ["unit"] = unit.ToString().ToLowerInvariant() });
            }

            keys["g" + index] = new BsonDocument("$ifNull", new BsonArray { field, BsonNull.Value });
        }

        var totals = new BsonDocument("_id", keys.ElementCount == 0 ? BsonNull.Value : keys);
        foreach (var (aggregate, index) in aggregates.Select((aggregate, index) => (aggregate, index)))
        {
            if (aggregate.Function == AggregateFunction.Count)
            {
                totals["t" + index] = new BsonDocument("$sum", 1);
                totals["n" + index] = new BsonDocument("$sum", 1);
                continue;
            }

            var field = "$" + Field(query.Entity, DataPath.Resolve(query.Entity, aggregate.Path!));
            totals["t" + index] = new BsonDocument(aggregate.Function switch
            {
                AggregateFunction.Sum => "$sum",
                AggregateFunction.Average => "$avg",
                AggregateFunction.Min => "$min",
                _ => "$max",
            }, field);
            totals["n" + index] = new BsonDocument("$sum", new BsonDocument("$cond", new BsonArray { new BsonDocument("$eq", new BsonArray { new BsonDocument("$ifNull", new BsonArray { field, BsonNull.Value }), BsonNull.Value }), 0, 1 }));
        }

        Stages.Add(new("$group", totals));
        if (query.Take is { } take)
        {
            Stages.Add(new("$sort", new BsonDocument { ["t0"] = -1, ["_id"] = 1 }));
            Stages.Add(new("$limit", Math.Max(take, 1)));
        }
    }

    private void Where(EntityQuery query, BsonDocument? via)
    {
        if (via is not null)
        {
            Stages.Add(new("$match", via));
        }

        // Conditions on the document itself come first. They can use an index, and leave fewer documents to follow links from.
        var parts = Parts(query.Filter).ToList();
        foreach (var isPlain in new[] { true, false })
        {
            var conditions = parts.Where(part => IsPlain(query.Entity, part) == isPlain).Select(part => Filter(query.Entity, part)).ToList();
            if (conditions.Count > 0)
            {
                Stages.Add(new("$match", All(conditions)));
            }
        }
    }

    private static IEnumerable<Filter> Parts(Filter? filter) => filter switch
    {
        null => [],
        FilterGroup { IsAny: false } group => group.Items.SelectMany(Parts),
        _ => [filter],
    };

    private static bool IsPlain(EntityModel entity, Filter filter) => filter switch
    {
        FilterGroup group => group.Items.All(item => IsPlain(entity, item)),
        FilterNot not => IsPlain(entity, not.Inner),
        FilterCondition condition => DataPath.Resolve(entity, condition.Path) is { Counted: null } path && path.Navigations.All(navigation => navigation.IsOwned),
        _ => false,
    };

    private static BsonDocument All(IReadOnlyList<BsonDocument> conditions) => conditions.Count == 1 ? conditions[0] : new BsonDocument("$and", new BsonArray(conditions));

    private BsonDocument Filter(EntityModel entity, Filter filter) => filter switch
    {
        FilterGroup { Items.Count: 0 } group => group.IsAny ? Nothing.DeepClone().AsBsonDocument : [],
        FilterGroup group => new BsonDocument(group.IsAny ? "$or" : "$and", new BsonArray(group.Items.Select(item => Filter(entity, item)))),
        FilterNot not => new BsonDocument("$nor", new BsonArray { Filter(entity, not.Inner) }),
        FilterLinked linked => Linked(entity, linked),
        FilterCondition condition => Condition(entity, condition),
        _ => throw new NotSupportedException(filter.GetType().Name),
    };

    private BsonDocument Linked(EntityModel entity, FilterLinked linked)
    {
        var navigation = entity.FindNavigation(linked.Navigation) ?? throw new KalvatoConfigurationException($"'{linked.Navigation}' is not a link on {entity.Name}.");
        var inner = new MongoWriter { _aliases = _aliases + 100 };
        if (linked.Inner is not null)
        {
            inner.Where(new EntityQuery(navigation.Target) { Filter = linked.Inner }, null);
        }

        inner.Stages.Add(new("$limit", 1));
        inner.Stages.Add(new("$project", new BsonDocument("_id", 1)));
        return new BsonDocument(Lookup("", navigation, inner.Stages), new BsonDocument("$ne", new BsonArray()));
    }

    private BsonDocument Condition(EntityModel entity, FilterCondition condition)
    {
        var path = DataPath.Resolve(entity, condition.Path);
        var field = Field(entity, path);
        var property = path.Property;
        BsonDocument Compare(string symbol, BsonValue value) => new(field, new BsonDocument(symbol, value));
        switch (condition.Operator)
        {
            case FilterOperator.IsNull:
                return Compare("$eq", BsonNull.Value);
            case FilterOperator.IsNotNull:
                return Compare("$ne", BsonNull.Value);
            case FilterOperator.In:
                return Compare("$in", new BsonArray(((System.Collections.IEnumerable)condition.Value!).Cast<object?>().Select(value => MongoValues.ToBson(value, property))));
            case FilterOperator.Contains or FilterOperator.StartsWith or FilterOperator.EndsWith:
                var pattern = (condition.Operator == FilterOperator.StartsWith ? "^" : "") + Escape((string)condition.Value!) + (condition.Operator == FilterOperator.EndsWith ? "$" : "");
                return property?.ColumnType is "string" or MongoValues.Array
                    ? new BsonDocument(field, new BsonRegularExpression(pattern, "i"))
                    : new BsonDocument("$expr", new BsonDocument("$regexMatch", new BsonDocument
                    {
                        ["input"] = new BsonDocument("$convert", new BsonDocument { ["input"] = "$" + field, ["to"] = "string", ["onError"] = "", ["onNull"] = "" }),
                        ["regex"] = pattern,
                        ["options"] = "i",
                    }));
            case FilterOperator.Equal:
                return Compare("$eq", MongoValues.ToBson(condition.Value, property));
            case FilterOperator.NotEqual:
                return Compare("$ne", MongoValues.ToBson(condition.Value, property));
        }

        if (path.Type == typeof(Guid) || path.Type == typeof(bool))
        {
            throw KalvatoException.Invalid(Text.Get("'{name}' cannot be compared by size.", ("name", path.Text)));
        }

        return Compare(condition.Operator switch
        {
            FilterOperator.Less => "$lt",
            FilterOperator.LessOrEqual => "$lte",
            FilterOperator.Greater => "$gt",
            _ => "$gte",
        }, MongoValues.ToBson(condition.Value, property));
    }

    /// <summary>The server reads the pattern in its own way, so only signs that mean something there are marked.</summary>
    private static string Escape(string text) => Regex.Replace(text, @"[\\^$.|?*+()\[\]{}/#-]", @"\$0");

    /// <summary>Returns the name of a field, and adds the stages that follow the links to it.</summary>
    private string Field(EntityModel entity, DataPath path)
    {
        var (prefix, key) = ("", "");
        foreach (var navigation in path.Navigations.Where(navigation => !navigation.IsOwned))
        {
            key += "." + navigation.Name;
            if (!_joins.TryGetValue(key, out var joined))
            {
                _joins[key] = joined = Lookup(prefix, navigation, null);
                Stages.Add(new("$set", new BsonDocument(joined, new BsonDocument("$first", "$" + joined))));
            }

            prefix = joined + ".";
        }

        if (path.Counted is not { } counted)
        {
            return prefix + path.Property!.Column!;
        }

        if (!_joins.TryGetValue(key + ".#" + counted.Name, out var count))
        {
            _joins[key + ".#" + counted.Name] = count = Lookup(prefix, counted, [new("$project", new BsonDocument("_id", 1))]);
            Stages.Add(new("$set", new BsonDocument(count, new BsonDocument("$size", "$" + count))));
        }

        return count;
    }

    private string Lookup(string prefix, NavigationModel navigation, List<BsonDocument>? pipeline)
    {
        var alias = "_l" + _aliases++;
        var (local, remote) = Ends(navigation);
        var lookup = new BsonDocument { ["from"] = navigation.Target.Table!, ["localField"] = prefix + local, ["foreignField"] = remote };
        if (pipeline is not null)
        {
            lookup["pipeline"] = new BsonArray(pipeline);
        }

        lookup["as"] = alias;
        Stages.Add(new("$lookup", lookup));
        return alias;
    }

    /// <summary>The fields that connect two collections. For a many-to-many link one of them is an array.</summary>
    public static (string Local, string Remote) Ends(NavigationModel navigation)
    {
        if (navigation.Join is not { } join)
        {
            // Both ends are known by name. The entity of this side is not needed, because a collection always starts at the key.
            return (navigation.HoldsForeignKey ? navigation.LocalColumn! : "_id", navigation.HoldsForeignKey ? "_id" : navigation.Target.FindProperty(navigation.TargetKey[0])!.Column!);
        }

        return HoldsArray(navigation) ? (join.TargetColumns[0], "_id") : ("_id", join.LocalColumns[0]);
    }

    /// <summary>True when the array of a many-to-many link is in the documents of this side.</summary>
    public static bool HoldsArray(NavigationModel navigation) => navigation.Join!.LocalColumns[0] == "_id";
}
