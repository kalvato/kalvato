using Kalvato.Data;
using Kalvato.Resources;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Bson.Serialization.Serializers;
using MongoDB.Driver;

namespace Kalvato.Mongo;

/// <summary>
/// Learns which fields a collection has. MongoDB does not keep that anywhere, so it follows from some documents, the class of the app and the validation rules.
/// </summary>
internal static class MongoCatalog
{
    /// <summary>A document with more different names than this is a list of values and not a set of fields.</summary>
    private const int MostFields = 40;

    private const int MostLevels = 4;

    /// <summary>Fields that drivers and libraries keep for themselves.</summary>
    private static readonly HashSet<string> Hidden = new(StringComparer.Ordinal) { "__v", "_class", "_t" };

    public static async Task<DataModel> ReadAsync(IMongoDatabase database, MongoOptions options, IReadOnlyList<(Type Type, string? Table)> classes, CancellationToken cancellationToken)
    {
        var entities = new Dictionary<string, (EntityModel Entity, Field Root)>(StringComparer.Ordinal);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var found = await (await database.ListCollectionsAsync(cancellationToken: cancellationToken)).ToListAsync(cancellationToken);
        var known = Classes([.. found.Select(info => info["name"].AsString)], options, classes);
        var missing = known.Keys.Where(name => !found.Exists(info => info["name"] == name)).Select(name => new BsonDocument("name", name));
        foreach (var info in found.Concat(missing).OrderBy(info => info["name"].AsString, StringComparer.Ordinal))
        {
            var collection = info["name"].AsString;
            if (collection.StartsWith("system.", StringComparison.Ordinal) || collection.StartsWith(MongoStore.Prefix, StringComparison.Ordinal)
                || (options.Collections.Count > 0 && !options.Collections.Contains(collection) && !known.ContainsKey(collection)))
            {
                continue;
            }

            var kind = info.GetValue("type", "collection").AsString;
            var root = await SampleAsync(database.GetCollection<BsonDocument>(collection), kind, options.SampleSize, cancellationToken);
            if (known.GetValueOrDefault(collection) is { } type)
            {
                AddClass(root, type, 0, null, known.ContainsValue);
            }

            var rules = info.GetValue("options", null) is BsonDocument settings && settings.GetValue("validator", null) is BsonDocument validator && validator.GetValue("$jsonSchema", null) is BsonDocument schema ? schema : [];
            AddRules(root, rules);
            var indexes = kind == "view" ? [] : await (await database.GetCollection<BsonDocument>(collection).Indexes.ListAsync(cancellationToken)).ToListAsync(cancellationToken);
            var name = Names.Pascal(Names.Singular(collection));
            while (!names.Add(name))
            {
                name += "2";
            }

            // A key of several values has no place in an address, so such a collection can only be read.
            var id = root.Child("_id");
            id.Kinds.UnionWith(id.Kinds.Count == 0 ? ["objectId"] : []);
            var hasKey = kind != "view" && id.Kind() is not (MongoValues.Json or MongoValues.Array);
            var entity = new EntityModel
            {
                Name = name,
                Table = collection,
                Comment = rules.GetValue("description", null) as BsonString is { } comment ? comment.Value : null,
                IsReadOnly = options.ReadOnly || kind != "collection" || !hasKey,
                Key = id.Kind() is MongoValues.Json or MongoValues.Array ? [] : ["Id"],
                Properties = Properties(root, "", indexes, options.Numbered.Contains(collection)),
            };
            AddParts(entity, root, "", indexes);
            entities[collection] = (entity, root);
        }

        AddLinks(entities, options);
        return new DataModel { Entities = [.. entities.Values.Select(pair => pair.Entity).OrderBy(entity => entity.Name, StringComparer.Ordinal)] };
    }

    /// <summary>Reads the newest and the oldest documents, because the fields of a collection change over time.</summary>
    private static async Task<Field> SampleAsync(IMongoCollection<BsonDocument> collection, string kind, int size, CancellationToken cancellationToken)
    {
        var root = new Field("");
        var oldest = await collection.Find(FilterDefinition<BsonDocument>.Empty).Limit(size).ToListAsync(cancellationToken);
        var newest = oldest.Count < size || kind != "collection" ? [] : await collection.Find(FilterDefinition<BsonDocument>.Empty).Sort(new BsonDocument("_id", -1)).Limit(size).ToListAsync(cancellationToken);
        foreach (var document in oldest.Concat(newest))
        {
            root.Add(document, 0);
        }

        return root;
    }

    /// <summary>Finds the class of each collection, from the options and from the resources of the panel.</summary>
    private static Dictionary<string, Type> Classes(List<string> collections, MongoOptions options, IReadOnlyList<(Type Type, string? Table)> classes)
    {
        var known = new Dictionary<string, Type>(options.Classes, StringComparer.Ordinal);
        var names = collections.Where(name => !name.StartsWith(MongoStore.Prefix, StringComparison.Ordinal)).GroupBy(name => Names.Pascal(Names.Singular(name)), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);
        var waiting = new Queue<(Type Type, string? Table)>(classes);
        while (waiting.TryDequeue(out var next))
        {
            if ((next.Table ?? names.GetValueOrDefault(next.Type.Name) ?? names.GetValueOrDefault(Names.Singular(next.Type.Name))) is not { } collection || known.ContainsValue(next.Type) || !known.TryAdd(collection, next.Type))
            {
                continue;
            }

            // An order knows its customer, and the customer can have fields that no document has either.
            foreach (var member in next.Type.GetProperties())
            {
                var target = Item(member.PropertyType) ?? member.PropertyType;
                if (target.IsClass && target != typeof(string))
                {
                    waiting.Enqueue((target, null));
                }
            }
        }

        return known;
    }

    /// <summary>The type of the values in a list, or null when it is not a list.</summary>
    private static Type? Item(Type type) => type == typeof(string) || !typeof(System.Collections.IEnumerable).IsAssignableFrom(type) ? null
        : type.IsArray ? type.GetElementType() : type.IsGenericType ? type.GetGenericArguments()[^1] : null;

    /// <summary>Adds the fields of a class.</summary>
    /// <param name="field">What is known from the documents.</param>
    /// <param name="type">The class.</param>
    /// <param name="level">How deep this is inside the document.</param>
    /// <param name="write">Turns the name of a property into the name of a field, in the way of the other documents.</param>
    /// <param name="isCollection">True for a class with a collection of its own.</param>
    private static void AddClass(Field field, Type type, int level, Func<string, string>? write, Func<Type, bool> isCollection)
    {
        var others = field.Children.Select(child => child.Name).Where(name => name[0] != '_').ToList();
        write = others.Exists(name => name.Contains('_', StringComparison.Ordinal)) ? name => string.Join('_', Names.Words(name)).ToLowerInvariant()
            : others.Count > 0 && others.TrueForAll(name => char.IsLower(name[0])) ? name => char.ToLowerInvariant(name[0]) + name[1..]
            : write ?? (name => name);
        foreach (var member in BsonClassMap.LookupClassMap(type).AllMemberMaps)
        {
            var memberType = Nullable.GetUnderlyingType(member.MemberType) ?? member.MemberType;
            if (isCollection(Item(memberType) ?? memberType))
            {
                continue;
            }

            // Names that the app gave to the driver count. Otherwise the documents show how fields are written.
            var child = field.Child(member.ElementName != member.MemberName || others.Contains(member.ElementName) ? member.ElementName
                : others.Find(name => Names.Pascal(name).Equals(member.MemberName, StringComparison.OrdinalIgnoreCase)) ?? write(member.MemberName));
            child.IsInClass = true;
            child.IsRequired |= member.MemberType.IsValueType && memberType == member.MemberType;
            var representation = (member.GetSerializer() as IRepresentationConfigurable)?.Representation;
            var known = representation switch
            {
                BsonType.ObjectId => "objectId",
                BsonType.String => "string",
                BsonType.Int32 => "int",
                BsonType.Int64 => "long",
                BsonType.Double => "double",
                BsonType.Decimal128 => "decimal",
                BsonType.Boolean => "bool",
                BsonType.DateTime => "date",
                _ => memberType switch
                {
                    _ when memberType == typeof(string) => "string",
                    _ when memberType == typeof(ObjectId) => "objectId",
                    _ when memberType == typeof(Guid) => "uuid",
                    _ when memberType == typeof(DateTime) || memberType == typeof(DateOnly) => "date",
                    _ when memberType == typeof(bool) => "bool",
                    _ when memberType == typeof(decimal) => "decimal",
                    _ when memberType == typeof(byte[]) => "binData",
                    { IsEnum: true } => "int",
                    _ => null,
                },
            };

            // The documents are right when they say something else.
            if (known is not null)
            {
                child.Kinds.UnionWith(child.Kinds.Count == 0 ? [known] : []);
            }
            else if (memberType != typeof(string) && typeof(System.Collections.IEnumerable).IsAssignableFrom(memberType))
            {
                child.Kinds.UnionWith(child.Kinds.Count == 0 ? [MongoValues.Array] : []);
                var item = Item(memberType);
                child.Items.UnionWith(child.Items.Count > 0 ? [] : item == typeof(string) ? ["string"] : item == typeof(ObjectId) ? ["objectId"] : item == typeof(Guid) ? ["uuid"] : item == typeof(int) ? ["int"] : [MongoValues.Json]);
            }
            else if (memberType is { IsClass: true } && memberType != typeof(object) && !typeof(BsonValue).IsAssignableFrom(memberType) && level < MostLevels)
            {
                child.IsDocument = true;
                AddClass(child, memberType, level + 1, write, isCollection);
            }
            else
            {
                child.Kinds.UnionWith(child.Kinds.Count == 0 && !child.IsDocument ? [MongoValues.Json] : []);
            }
        }
    }

    /// <summary>Reads the validation rules of a collection.</summary>
    private static void AddRules(Field field, BsonDocument schema)
    {
        if (schema.GetValue("properties", null) is BsonDocument properties)
        {
            foreach (var (name, value) in properties.Elements.Where(element => element.Value is BsonDocument).Select(element => (element.Name, element.Value.AsBsonDocument)))
            {
                var child = field.Child(name);
                child.Rules = value;
                string[] types = value.GetValue("bsonType", value.GetValue("type", null)) switch
                {
                    BsonString one => [one.Value],
                    BsonArray several => [.. several.OfType<BsonString>().Select(item => item.Value)],
                    _ => [],
                };
                if (types.Contains("object"))
                {
                    child.IsDocument = true;
                    AddRules(child, value);
                }
                else if (child.Kinds.Count == 0 && !child.IsDocument)
                {
                    child.Kinds.UnionWith(types.Where(type => type != "null").Select(type => type switch
                    {
                        "number" => "double",
                        "integer" => "long",
                        "boolean" => "bool",
                        "array" => MongoValues.Array,
                        _ when MongoValues.ClrType(type) is not null => type,
                        _ => MongoValues.Json,
                    }));
                    if (types.Contains("array") && value.GetValue("items", null) is BsonDocument items && items.GetValue("bsonType", null) is BsonString item)
                    {
                        child.Items.Add(item.Value);
                    }
                }
            }
        }

        if (schema.GetValue("required", null) is BsonArray required)
        {
            foreach (var name in required.OfType<BsonString>())
            {
                field.Child(name.Value).IsRequired = true;
            }
        }
    }

    private static List<PropertyModel> Properties(Field parent, string path, List<BsonDocument> indexes, bool isNumbered = false)
    {
        var properties = new List<PropertyModel>();
        foreach (var field in parent.Children.Where(field => !field.IsPart && !Hidden.Contains(field.Name)))
        {
            var column = path + field.Name;
            var name = column == "_id" ? "Id" : Names.Pascal(field.Name);
            while (properties.Exists(property => property.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
            {
                name += "2";
            }

            var kind = field.Kind();
            var isKey = column == "_id";
            var values = field.Rules.GetValue("enum", null) is BsonArray choices && choices.All(choice => choice is BsonString or BsonNull) ? choices.OfType<BsonString>().Select(choice => choice.Value).ToList() : null;
            properties.Add(new PropertyModel
            {
                Name = name,
                Column = column,
                ColumnType = kind,
                Type = MongoValues.ClrType(kind)!,
                IsLoose = kind != MongoValues.Json,
                ReadAsText = kind == MongoValues.Json,
                IsReadOnly = kind == MongoValues.Json,
                IsNullable = !isKey && !field.IsRequired,
                IsKey = isKey,
                IsGenerated = isKey && (kind is "objectId" or "uuid" or "legacy uuid" || (isNumbered && kind is "int" or "long")),
                IsUnique = isKey || indexes.Exists(index => index.GetValue("unique", false).ToBoolean() && !index.Contains("partialFilterExpression") && index["key"].AsBsonDocument is { ElementCount: 1 } only && only.GetElement(0).Name == column),
                IsIndexed = isKey || indexes.Exists(index => index["key"].AsBsonDocument is { ElementCount: > 0 } keys && keys.GetElement(0).Name == column),
                IsUtc = kind == "date",
                EnumValues = kind == "string" && values is { Count: > 0 } ? values : null,
                MaxLength = field.Rules.GetValue("maxLength", null) is { IsNumeric: true } length ? length.ToInt32() : null,
                Comment = field.Rules.GetValue("description", null) as BsonString is { } comment ? comment.Value : null,
            });
        }

        return properties;
    }

    /// <summary>A document inside a document, such as an address, is part of the record.</summary>
    private static void AddParts(EntityModel entity, Field parent, string path, List<BsonDocument> indexes)
    {
        foreach (var field in parent.Children.Where(field => field.IsPart))
        {
            var inner = path + field.Name + ".";
            var part = new EntityModel { Name = entity.Name + Names.Pascal(field.Name), Table = entity.Table, Properties = Properties(field, inner, indexes) };
            AddParts(part, field, inner, indexes);
            entity.AddNavigation(new NavigationModel
            {
                Name = Free(entity, Names.Pascal(field.Name)),
                Kind = NavigationKind.Reference,
                Target = part,
                LocalKey = ["Id"],
                TargetKey = ["Id"],
                IsOwned = true,
            });
        }
    }

    private static void AddLinks(Dictionary<string, (EntityModel Entity, Field Root)> entities, MongoOptions options)
    {
        foreach (var (collection, field, target, _) in options.Links)
        {
            if (!entities.ContainsKey(collection) || !entities.ContainsKey(target))
            {
                throw new KalvatoConfigurationException($"The link from '{collection}.{field}' to '{target}' names a collection that does not exist.");
            }
        }

        // All links are found first, because names depend on how many there are between two collections.
        var links = entities.SelectMany(pair => pair.Value.Root.Leaves("").Select(leaf => (Child: pair.Value.Entity, Collection: pair.Key, leaf.Path, leaf.Field)))
            .Where(link => link.Path != "_id")
            .Select(link => (link.Child, link.Path, link.Field, Target: FindTarget(entities, options, link.Collection, link.Path, link.Field)))
            .Where(link => link.Target is not null).ToList();
        foreach (var (child, path, field, target) in links)
        {
            var (parent, stem) = target!.Value;
            var isMainRole = links.Count(link => link.Child == child && link.Target!.Value.Entity == parent) == 1 || stem == parent.Name;
            var many = Names.Pascal(Names.Plural(string.Join(' ', Names.Words(child.Name))));
            if (field.Kind() == MongoValues.Array)
            {
                var plural = Free(child, Names.Pascal(Names.Plural(string.Join(' ', Names.Words(stem)))));
                child.AddNavigation(new NavigationModel
                {
                    Name = plural,
                    Kind = NavigationKind.ManyToMany,
                    Target = parent,
                    LocalKey = child.Key,
                    TargetKey = parent.Key,
                    Join = new JoinTable(null, child.Table!, ["_id"], [path]),
                });
                parent.AddNavigation(new NavigationModel
                {
                    Name = Free(parent, isMainRole ? many : $"{many}As{plural}"),
                    Kind = NavigationKind.ManyToMany,
                    Target = child,
                    LocalKey = parent.Key,
                    TargetKey = child.Key,
                    Join = new JoinTable(null, child.Table!, [path], ["_id"]),
                });

                // The list of ids is shown as links, unless the class of the app has it as a value.
                if (!field.IsInClass && child.Properties.FirstOrDefault(value => value.Column == path) is { } ids)
                {
                    child.RemoveProperty(ids.Name);
                }

                continue;
            }

            // A link from inside a part has no place in the model of the whole record, so only fields of the document itself are linked.
            if (child.Properties.FirstOrDefault(property => property.Column == path) is not { } property)
            {
                continue;
            }

            var name = Free(child, stem);
            child.AddNavigation(new NavigationModel
            {
                Name = name,
                Kind = NavigationKind.Reference,
                Target = parent,
                LocalKey = [property.Name],
                LocalColumn = property.Column,
                TargetKey = parent.Key,
                HoldsForeignKey = true,
                IsRequired = !property.IsNullable,
            });
            parent.AddNavigation(new NavigationModel
            {
                Name = Free(parent, property.IsUnique ? child.Name : isMainRole ? many : $"{many}As{name}"),
                Kind = property.IsUnique ? NavigationKind.Reference : NavigationKind.Collection,
                Target = child,
                LocalKey = parent.Key,
                TargetKey = [property.Name],
                CascadesDelete = options.Links.Exists(link => link.Collection == child.Table && link.Field == path && link.DeletesTogether),
            });
        }
    }

    /// <summary>Finds the collection that a field points to, and the name of the link.</summary>
    private static (EntityModel Entity, string Stem)? FindTarget(
        Dictionary<string, (EntityModel Entity, Field Root)> entities, MongoOptions options, string collection, string path, Field field)
    {
        var words = Names.Words(field.Name).ToList();
        var isList = field.Kind() == MongoValues.Array;
        var hasId = words.Count > 1 && (words[^1].Equals("id", StringComparison.OrdinalIgnoreCase) || (isList && words[^1].Equals("ids", StringComparison.OrdinalIgnoreCase)));
        var stem = Names.Pascal(hasId ? string.Join(' ', words[..^1]) : isList ? Names.Singular(field.Name) : field.Name);
        var said = options.Links.Find(link => link.Collection == collection && link.Field == path);
        if (said.Target is not null)
        {
            return entities[said.Target].Entity.Key.Count == 1 ? (entities[said.Target].Entity, stem) : null;
        }

        var kinds = isList ? field.Items : [field.Kind()];
        var isId = kinds.Count == 1 && kinds.First() == "objectId";
        if (!isId && !hasId)
        {
            return null;
        }

        bool Fits((EntityModel Entity, Field Root) other) => other.Entity.Key.Count == 1 && kinds.Count == 1 && Same(kinds.First(), other.Root.Child("_id").Kind());
        var exact = entities.Values.FirstOrDefault(other => other.Entity.Name.Equals(stem, StringComparison.OrdinalIgnoreCase) && Fits(other));
        if (exact.Entity is not null)
        {
            return (exact.Entity, stem);
        }

        // An ObjectId is always a link, so "billingAddress" and "parent" are worth a second look.
        var last = words.Count > (hasId ? 2 : 1) ? Names.Pascal(words[hasId ? ^2 : ^1]) : stem;
        var close = stem == "Parent" ? entities[collection] : !isId ? default : entities.Values.FirstOrDefault(other => other.Entity.Name.Equals(last, StringComparison.OrdinalIgnoreCase));
        return close.Entity is not null && Fits(close) ? (close.Entity, stem) : null;
    }

    private static bool Same(string one, string other) => one == other || (one is "int" or "long" && other is "int" or "long");

    private static string Free(EntityModel entity, string name)
    {
        var free = name;
        for (var number = 2; entity.FindNavigation(free) is not null || entity.FindProperty(free) is not null; number++)
        {
            free = name + (number == 2 && entity.FindNavigation(name) is null ? "Link" : number.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        return free;
    }

    /// <summary>What is known about one field.</summary>
    private sealed class Field(string name)
    {
        private readonly Dictionary<string, Field> _children = new(StringComparer.Ordinal);
        private bool _isOpen;

        public string Name => name;

        public HashSet<string> Kinds { get; } = new(StringComparer.Ordinal);

        /// <summary>The kinds of the values in an array.</summary>
        public HashSet<string> Items { get; } = new(StringComparer.Ordinal);

        public BsonDocument Rules { get; set; } = [];

        public bool IsRequired { get; set; }

        public bool IsDocument { get; set; }

        public bool IsInClass { get; set; }

        public IEnumerable<Field> Children => _children.Values;

        /// <summary>True for a document whose fields are shown one by one.</summary>
        public bool IsPart => IsDocument && Kinds.Count == 0 && !_isOpen && _children.Count is > 0 and <= MostFields;

        public Field Child(string child)
        {
            if (!_children.TryGetValue(child, out var found))
            {
                _children[child] = found = new Field(child);
            }

            return found;
        }

        public void Add(BsonDocument document, int level)
        {
            foreach (var element in document)
            {
                // Such names cannot be used in a query.
                if (element.Name.Length == 0 || element.Name.Contains('.', StringComparison.Ordinal) || element.Name.StartsWith('$'))
                {
                    _isOpen = true;
                    continue;
                }

                var child = Child(element.Name);
                switch (element.Value)
                {
                    case BsonNull or BsonUndefined:
                        break;
                    case BsonDocument inner when level < MostLevels && element.Name != "_id":
                        child.IsDocument = true;
                        child.Add(inner, level + 1);
                        break;
                    case BsonArray list:
                        child.Kinds.Add(MongoValues.Array);
                        child.Items.UnionWith(list.Take(20).Select(item => item is BsonDocument or BsonArray ? MongoValues.Json : MongoValues.Kind(item)));
                        break;
                    default:
                        child.Kinds.Add(MongoValues.Kind(element.Value));
                        break;
                }
            }
        }

        /// <summary>The one kind that fits all values. Text when there is none.</summary>
        public string Kind()
        {
            if (IsDocument)
            {
                return MongoValues.Json;
            }

            return Kinds.Count switch
            {
                // Only empty values so far.
                0 => "string",
                1 when Kinds.First() == MongoValues.Array => Items.Count > 1 || Items.Contains(MongoValues.Json) ? MongoValues.Json : MongoValues.Array,
                1 => Kinds.First(),
                _ when Kinds.IsSubsetOf(["int", "long", "double", "decimal"]) => new[] { "decimal", "double", "long" }.First(Kinds.Contains),
                _ => MongoValues.Json,
            };
        }

        /// <summary>All fields below this one that hold values, with their paths.</summary>
        public IEnumerable<(string Path, Field Field)> Leaves(string path) => Children.SelectMany(child =>
            child.IsPart ? child.Leaves(path + child.Name + ".") : [(path + child.Name, child)]);
    }
}
