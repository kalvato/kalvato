using System.Globalization;
using System.Text.RegularExpressions;
using Kalvato.Data;
using Kalvato.Storage;
using MongoDB.Bson;
using MongoDB.Driver;

namespace Kalvato.Mongo;

/// <summary>
/// Keeps the data of Kalvato in collections such as kalvato_history. The rest of Kalvato writes a small set of SQL statements for its own tables,
/// and this class runs the same statements on collections. No statement holds text of a user: those are all parameters.
/// </summary>
internal sealed partial class MongoStore(IMongoDatabase database, IClientSessionHandle? session, Stack<Func<Task>>? undo, CancellationToken cancellationToken) : StoreSession(Dialect.PostgreSql)
{
    public const string Prefix = "kalvato_";

    /// <summary>The tables that count their own ids.</summary>
    private static readonly HashSet<string> Counting = [.. StoreTables.Steps.SelectMany(step => CountingTable().Matches(step)).Select(match => match.Groups[1].Value)];

    [GeneratedRegex(@"create table kalvato\.(\w+) \(\s*id \{serial\}")]
    private static partial Regex CountingTable();

    [GeneratedRegex(@"create (unique )?index (\w+) on kalvato\.(\w+) \(([^)]+)\)")]
    private static partial Regex Index();

    [GeneratedRegex(@"@p\d+|'[^']*'|[A-Za-z_][A-Za-z0-9_.]*|\d+|<>|<=|>=|\S")]
    private static partial Regex Word();

    /// <summary>Collections need no preparation, but their indexes do.</summary>
    public override async Task<bool> PrepareAsync(bool canCreate)
    {
        foreach (var table in canCreate ? StoreTables.Steps.SelectMany(step => Index().Matches(step)).GroupBy(match => match.Groups[3].Value) : [])
        {
            await Collection(table.Key).Indexes.CreateManyAsync(table.Select(index => new CreateIndexModel<BsonDocument>(
                new BsonDocument(index.Groups[4].Value.Split(", ").Select(column => new BsonElement(Column(column), 1))),
                new CreateIndexOptions { Name = index.Groups[2].Value, Unique = index.Groups[1].Success })), cancellationToken);
        }

        return true;
    }

    public override async Task<int> ExecuteAsync(string sql, params object?[] values)
    {
        var rows = 0;
        foreach (var statement in sql.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var reader = new Reader(statement, values);
            rows = reader.Take() switch
            {
                "insert" => await InsertAsync(reader),
                "update" => await UpdateAsync(reader),
                "delete" => await DeleteAsync(reader),
                _ => throw new NotSupportedException(statement),
            };
        }

        return rows;
    }

    public override async Task<long> InsertAsync(string table, string columns, params object?[] values)
    {
        table = Table(table);
        var id = await NextAsync(table);
        var document = new BsonDocument("_id", id);
        document.AddRange(columns.Split(',', StringSplitOptions.TrimEntries).Zip(values, (column, value) => new BsonElement(Column(column), MongoValues.FromClr(value))));
        await AddAsync(table, document);
        return id;
    }

    public override async Task<object?> ScalarAsync(string sql, params object?[] values)
    {
        var reader = new Reader(sql, values);
        reader.Take("select");
        var isCount = reader.Take() == "count";
        reader.SkipTo("from");
        var (collection, filter) = (Collection(Table(reader.Take())), reader.Where());
        reader.End();
        if (isCount)
        {
            return await (session is null ? collection.CountDocumentsAsync(filter, cancellationToken: cancellationToken) : collection.CountDocumentsAsync(session, filter, cancellationToken: cancellationToken));
        }

        // The only other question is for the highest id.
        var last = await Find(collection, filter).Sort(new BsonDocument("_id", -1)).Limit(1).FirstOrDefaultAsync(cancellationToken);
        return last?["_id"].ToInt64() ?? 0L;
    }

    public override async Task<List<T>> ListAsync<T>(string sql, Func<StoreRow, T> read, params object?[] values)
    {
        var reader = new Reader(sql, values);
        reader.Take("select");
        var distinct = reader.TryTake("distinct") ? reader.Take() : null;
        reader.SkipTo("from");
        var (collection, filter) = (Collection(Table(reader.Take())), reader.Where());
        var order = reader.Order();
        var limit = reader.TryTake("limit") ? int.Parse(reader.Take(), CultureInfo.InvariantCulture) : (int?)null;
        reader.End();
        List<BsonDocument> documents;
        if (distinct is null)
        {
            documents = await Find(collection, filter).Sort(order).Limit(limit).ToListAsync(cancellationToken);
        }
        else
        {
            var stages = new List<BsonDocument> { new("$match", filter), new("$group", new BsonDocument("_id", "$" + distinct)), new("$sort", new BsonDocument("_id", 1)), new("$limit", limit ?? int.MaxValue), new("$project", new BsonDocument { ["_id"] = 0, [distinct] = "$_id" }) };
            documents = await AggregateAsync(collection, stages);
        }

        return [.. documents.Select(document => read(new StoreRow(name => MongoValues.ToClr(document.GetValue(Column(name), null)))))];
    }

    public override async Task<List<HistoryMove>> MovesAsync(long from, long later)
    {
        var rows = await AggregateAsync(Collection("history"),
        [
            new("$match", new BsonDocument("_id", new BsonDocument("$gt", from))),
            new("$group", new BsonDocument
            {
                ["_id"] = new BsonDocument { ["entity"] = "$entity", ["parent"] = "$parent_entity", ["panel"] = "$panel", ["tenant"] = "$tenant" },
                ["last"] = new BsonDocument("$max", "$_id"),
                ["total"] = new BsonDocument("$sum", 1),
                ["later"] = new BsonDocument("$sum", new BsonDocument("$cond", new BsonArray { new BsonDocument("$gt", new BsonArray { "$_id", later }), 1, 0 })),
            }),
        ]);
        return [.. rows.Select(row => new HistoryMove(
            Text(row, "entity") ?? "", Text(row, "parent"), Text(row, "panel") ?? "", Text(row, "tenant"), row["last"].ToInt64(), row["total"].ToInt64(), row["later"].ToInt64()))];

        static string? Text(BsonDocument row, string name) => MongoValues.ToClr(row["_id"].AsBsonDocument.GetValue(name, null)) as string;
    }

    private async Task<int> InsertAsync(Reader reader)
    {
        reader.Take("into");
        var table = Table(reader.Take());
        var columns = reader.List(reader.Take);
        if (reader.TryTake("select"))
        {
            // This is an insert that only happens when there is no such row yet.
            var document = new BsonDocument(columns.Select((column, index) =>
            {
                if (index > 0)
                {
                    reader.Take(",");
                }

                return new BsonElement(Column(column), reader.Value());
            }));
            reader.SkipTo("exists");
            reader.SkipTo("from");
            reader.Take();
            var filter = reader.Where();
            foreach (var name in filter.Names.ToList())
            {
                document.Remove(name);
            }

            var options = new UpdateOptions { IsUpsert = true };
            var change = new BsonDocument("$setOnInsert", document);
            var result = await (session is null ? Collection(table).UpdateOneAsync(filter, change, options, cancellationToken) : Collection(table).UpdateOneAsync(session, filter, change, options, cancellationToken));
            return result.UpsertedId is null ? 0 : 1;
        }

        reader.Take("values");
        var rows = 0;
        do
        {
            var document = new BsonDocument(columns.Zip(reader.List(reader.Value), (column, value) => new BsonElement(Column(column), value)));
            if (!document.Contains("_id"))
            {
                document.InsertAt(0, new BsonElement("_id", Counting.Contains(table) ? await NextAsync(table) : ObjectId.GenerateNewId()));
            }

            await AddAsync(table, document);
            rows++;
        }
        while (reader.TryTake(","));
        reader.End();
        return rows;
    }

    private async Task<int> UpdateAsync(Reader reader)
    {
        var collection = Collection(Table(reader.Take()));
        reader.Take("set");
        var (set, add) = (new BsonDocument(), new BsonDocument());
        do
        {
            var column = Column(reader.Take());
            reader.Take("=");
            if (reader.TryTake("coalesce"))
            {
                // The column keeps its value when the new one is missing.
                reader.Take("(");
                var value = reader.Value();
                reader.SkipTo(")");
                if (!value.IsBsonNull)
                {
                    set[column] = value;
                }
            }
            else if (reader.TryTake(column))
            {
                reader.Take("+");
                add[column] = reader.Value();
            }
            else
            {
                set[column] = reader.Value();
            }
        }
        while (reader.TryTake(","));
        var filter = reader.Where();
        reader.End();
        var change = new BsonDocument("$set", set);
        if (add.ElementCount > 0)
        {
            change["$inc"] = add;
        }

        return (int)(await (session is null ? collection.UpdateManyAsync(filter, change, cancellationToken: cancellationToken) : collection.UpdateManyAsync(session, filter, change, cancellationToken: cancellationToken))).MatchedCount;
    }

    private async Task<int> DeleteAsync(Reader reader)
    {
        reader.Take("from");
        var (collection, filter) = (Collection(Table(reader.Take())), reader.Where());
        reader.End();
        return (int)(await (session is null ? collection.DeleteManyAsync(filter, cancellationToken) : collection.DeleteManyAsync(session, filter, cancellationToken: cancellationToken))).DeletedCount;
    }

    private async Task AddAsync(string table, BsonDocument document)
    {
        await (session is null ? Collection(table).InsertOneAsync(document, cancellationToken: cancellationToken) : Collection(table).InsertOneAsync(session, document, cancellationToken: cancellationToken));
        undo?.Push(() => Collection(table).DeleteOneAsync(new BsonDocument("_id", document["_id"]), CancellationToken.None));
    }

    /// <summary>The next id of a table. This is outside the transaction, like a sequence in SQL, so that two changes do not wait for each other.</summary>
    private async Task<long> NextAsync(string table) => (await Collection("counter").FindOneAndUpdateAsync<BsonDocument>(
        new BsonDocument("_id", table), new BsonDocument("$inc", new BsonDocument("last", 1L)),
        new FindOneAndUpdateOptions<BsonDocument> { IsUpsert = true, ReturnDocument = ReturnDocument.After }, cancellationToken))["last"].ToInt64();

    private async Task<List<BsonDocument>> AggregateAsync(IMongoCollection<BsonDocument> collection, List<BsonDocument> stages)
    {
        var pipeline = PipelineDefinition<BsonDocument, BsonDocument>.Create(stages);
        using var cursor = await (session is null ? collection.AggregateAsync(pipeline, cancellationToken: cancellationToken) : collection.AggregateAsync(session, pipeline, cancellationToken: cancellationToken));
        return await cursor.ToListAsync(cancellationToken);
    }

    private IFindFluent<BsonDocument, BsonDocument> Find(IMongoCollection<BsonDocument> collection, BsonDocument filter) => session is null ? collection.Find(filter) : collection.Find(session, filter);

    private IMongoCollection<BsonDocument> Collection(string table) => database.GetCollection<BsonDocument>(Prefix + table);

    private static string Table(string name) => name.StartsWith("kalvato.", StringComparison.Ordinal) ? name[8..] : throw new NotSupportedException(name);

    private static string Column(string name) => name == "id" ? "_id" : name;

    /// <summary>Reads one statement word by word. Anything unexpected is an error, never a guess.</summary>
    private sealed class Reader(string sql, object?[] values)
    {
        private readonly List<string> _words = [.. Word().Matches(sql).Select(match => match.Value)];
        private int _next;

        public string Take() => _next < _words.Count ? _words[_next++] : throw Unexpected();

        public void Take(string word)
        {
            if (!TryTake(word))
            {
                throw Unexpected();
            }
        }

        public bool TryTake(string word)
        {
            if (_next >= _words.Count || _words[_next] != word)
            {
                return false;
            }

            _next++;
            return true;
        }

        public void SkipTo(string word)
        {
            while (Take() != word)
            {
            }
        }

        public void End()
        {
            if (_next < _words.Count)
            {
                throw Unexpected();
            }
        }

        public List<T> List<T>(Func<T> item)
        {
            Take("(");
            var items = new List<T> { item() };
            while (TryTake(","))
            {
                items.Add(item());
            }

            Take(")");
            return items;
        }

        public BsonValue Value()
        {
            var word = Take();
            var value = word[0] == '@' ? MongoValues.FromClr(values[int.Parse(word[2..], CultureInfo.InvariantCulture)])
                : word[0] == '\'' ? word[1..^1]
                : word is "true" or "false" ? word == "true"
                : int.TryParse(word, NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? (BsonValue)number
                : throw Unexpected();
            return TryTake("+") ? value.ToInt32() + Value().ToInt32() : value;
        }

        public BsonDocument Order()
        {
            var order = new BsonDocument();
            if (!TryTake("order"))
            {
                return order;
            }

            Take("by");
            do
            {
                var column = Column(Take());
                order[column] = TryTake("desc") ? -1 : 1;
            }
            while (TryTake(","));
            return order;
        }

        public BsonDocument Where() => TryTake("where") ? Any() : [];

        private BsonDocument Any() => Join("or", "$or", Every);

        private BsonDocument Every() => Join("and", "$and", Condition);

        private BsonDocument Join(string word, string symbol, Func<BsonDocument> part)
        {
            var parts = new List<BsonDocument> { part() };
            while (TryTake(word))
            {
                parts.Add(part());
            }

            // Equal values are written side by side, so that an upsert can take them over.
            return parts.Count == 1 ? parts[0]
                : symbol == "$and" && parts.TrueForAll(item => item.ElementCount == 1 && item.GetElement(0).Name[0] != '$') && parts.Select(item => item.GetElement(0).Name).Distinct().Count() == parts.Count
                    ? new BsonDocument(parts.SelectMany(item => item.Elements))
                : new BsonDocument(symbol, new BsonArray(parts));
        }

        private BsonDocument Condition()
        {
            if (TryTake("("))
            {
                var inner = Any();
                Take(")");
                return inner;
            }

            var column = Take();
            var isEmptyToo = column == "coalesce";
            if (isEmptyToo)
            {
                Take("(");
                column = Take();
                Take(",");
                Take("''");
                Take(")");
            }

            column = Column(column);
            var symbol = Take();
            if (symbol == "is")
            {
                var not = TryTake("not");
                Take("null");
                return new(column, not ? new BsonDocument("$ne", BsonNull.Value) : BsonNull.Value);
            }

            var value = Value();
            return new(column, symbol switch
            {
                "=" when isEmptyToo && value == "" => new BsonDocument("$in", new BsonArray { BsonNull.Value, "" }),

                // In SQL nothing equals a missing value. Here a missing field would.
                "=" when value.IsBsonNull => new BsonDocument("$in", new BsonArray()),
                "=" => value,
                "<>" => new BsonDocument("$nin", new BsonArray { value, BsonNull.Value }),
                "<" => new BsonDocument("$lt", value),
                "<=" => new BsonDocument("$lte", value),
                ">" => new BsonDocument("$gt", value),
                ">=" => new BsonDocument("$gte", value),
                "like" when value.AsString is ['%', .. var middle, '%'] => new BsonDocument("$regex", MongoWriter.Escape(middle)),
                _ => throw Unexpected(),
            });
        }

        private NotSupportedException Unexpected() => new($"Word {_next} of this statement has no meaning here: {sql}");
    }
}
