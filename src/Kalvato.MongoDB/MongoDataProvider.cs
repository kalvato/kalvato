using System.Data.Common;
using System.Runtime.CompilerServices;
using Kalvato.Data;
using Kalvato.Resources;
using Kalvato.Storage;
using Microsoft.Extensions.Logging;
using MongoDB.Bson;
using MongoDB.Driver;

namespace Kalvato.Mongo;

/// <summary>Reads and writes the documents of a MongoDB database.</summary>
internal sealed class MongoDataProvider(Func<IServiceProvider, IMongoDatabase> connect, MongoOptions options) : IDataProvider, IPlainSource, IDisposable
{
    private readonly SemaphoreSlim _reading = new(1, 1);
    private DataModel? _model;
    private IReadOnlyList<(Type Type, string? Table)> _classes = [];
    private bool? _hasTransactions;

    public void Expect(IReadOnlyList<(Type Type, string? Table)> classes)
    {
        if (!classes.SequenceEqual(_classes))
        {
            (_classes, _model) = (classes, null);
        }
    }

    public async Task<DataModel> GetModelAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        if (_model is not null)
        {
            return _model;
        }

        await _reading.WaitAsync(cancellationToken);
        try
        {
            return _model ??= await MongoCatalog.ReadAsync(connect(services), options, _classes, cancellationToken);
        }
        catch (Exception error) when (MongoProblem.Explain(error) is { } known)
        {
            throw known;
        }
        finally
        {
            _reading.Release();
        }
    }

    public async Task<T> RunAsync<T>(IServiceProvider services, bool transaction, Func<IDataSession, Task<T>> work, CancellationToken cancellationToken)
    {
        var database = connect(services);
        try
        {
            if (!transaction)
            {
                return await work(new MongoSession(database, null, null));
            }

            if (!await HasTransactionsAsync(database, services, cancellationToken))
            {
                return await UndoAsync(database, work);
            }

            // Everything in one transaction sees the same moment, and two changes of the same document make the later one start again.
            using var session = await database.Client.StartSessionAsync(cancellationToken: cancellationToken);
            return await session.WithTransactionAsync(
                (_, _) => work(new MongoSession(database, session, null)),
                new TransactionOptions(ReadConcern.Snapshot, ReadPreference.Primary, WriteConcern.WMajority), cancellationToken);
        }
        catch (Exception error) when (Dialect.IsCancelled(error, cancellationToken))
        {
            throw new OperationCanceledException(error.Message, error, cancellationToken);
        }
        catch (Exception error) when (MongoProblem.Explain(error) is { } known)
        {
            throw known;
        }
    }

    /// <summary>Without transactions, a change that is refused halfway is taken back step by step.</summary>
    private static async Task<T> UndoAsync<T>(IMongoDatabase database, Func<IDataSession, Task<T>> work)
    {
        var steps = new Stack<Func<Task>>();
        try
        {
            return await work(new MongoSession(database, null, steps));
        }
        catch
        {
            while (steps.TryPop(out var step))
            {
                await step();
            }

            throw;
        }
    }

    /// <summary>A single server has no transactions. The app still works then, but it should know.</summary>
    private async Task<bool> HasTransactionsAsync(IMongoDatabase database, IServiceProvider services, CancellationToken cancellationToken)
    {
        if (_hasTransactions is { } known)
        {
            return known;
        }

        var hello = await database.RunCommandAsync<BsonDocument>(new BsonDocument("hello", 1), cancellationToken: cancellationToken);
        var result = hello.Contains("setName") || hello.GetValue("msg", "") == "isdbgrid";
        if (!result)
        {
            (services.GetService(typeof(ILoggerFactory)) as ILoggerFactory)?.CreateLogger("Kalvato").LogWarning(
                "This MongoDB server is not a replica set, so it has no transactions. Kalvato saves each document on its own. When the app stops halfway, the first part of a change stays.");
        }

        _hasTransactions = result;
        return result;
    }

    public void Dispose() => _reading.Dispose();
}

/// <summary>One unit of work.</summary>
/// <param name="database">The database.</param>
/// <param name="session">The transaction, if there is one.</param>
/// <param name="undo">Gets what takes each step back, when there is no transaction that does it.</param>
internal sealed class MongoSession(IMongoDatabase database, IClientSessionHandle? session, Stack<Func<Task>>? undo) : IDataSession, IStoreSource
{
    private static readonly AggregateOptions Options = new() { AllowDiskUse = true };

    public DbConnection Connection => throw new NotSupportedException("MongoDB has no SQL connection. Use the IMongoDatabase of your app instead, with the session from GetMongoSession().");

    public DbTransaction? Transaction => null;

    public IClientSessionHandle? Handle => session;

    public StoreSession OpenStore(CancellationToken cancellationToken) => new MongoStore(database, session, undo, cancellationToken);

    public async Task<IReadOnlyList<object?[]>> ListAsync(EntityQuery query, CancellationToken cancellationToken)
    {
        var rows = new List<object?[]>();
        await foreach (var row in StreamAsync(query, cancellationToken))
        {
            rows.Add(row);
        }

        return rows;
    }

    public async IAsyncEnumerable<object?[]> StreamAsync(EntityQuery query, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var writer = new MongoWriter();
        writer.List(query, await ViaAsync(query, cancellationToken));
        var types = query.Select.Select(path => DataPath.Resolve(query.Entity, path).Type).ToList();
        using var cursor = await RunAsync(query.Entity, writer, cancellationToken);
        while (await cursor.MoveNextAsync(cancellationToken))
        {
            foreach (var document in cursor.Current)
            {
                yield return [.. types.Select((type, index) => MongoValues.Read(document.GetValue("c" + index, null), type))];
            }
        }
    }

    public async Task<int> CountAsync(EntityQuery query, int limit, CancellationToken cancellationToken)
    {
        var writer = new MongoWriter();
        writer.Count(query, await ViaAsync(query, cancellationToken), limit);
        using var cursor = await RunAsync(query.Entity, writer, cancellationToken);
        return (await cursor.FirstOrDefaultAsync(cancellationToken))?["c0"].ToInt32() ?? 0;
    }

    public async Task<long?> EstimateAsync(EntityModel entity, CancellationToken cancellationToken) =>
        entity.IsReadOnly || session is not null ? null : await Collection(entity).EstimatedDocumentCountAsync(cancellationToken: cancellationToken);

    public async Task<IReadOnlyList<object?[]>> AggregateAsync(
        EntityQuery query, IReadOnlyList<Grouping> groups, IReadOnlyList<Aggregate> aggregates, CancellationToken cancellationToken)
    {
        var writer = new MongoWriter();
        writer.Aggregate(query, await ViaAsync(query, cancellationToken), groups, aggregates);
        var keys = groups.Select(group => group.Unit is null ? DataPath.Resolve(query.Entity, group.Path).Type : typeof(DateOnly)).ToList();
        var totals = aggregates.Select(aggregate => aggregate.Function == AggregateFunction.Count ? typeof(int) : (aggregate.Function, DataPath.Resolve(query.Entity, aggregate.Path!).Type) switch
        {
            (AggregateFunction.Min or AggregateFunction.Max, var type) => type,
            (_, var type) when type == typeof(decimal) => type,
            (AggregateFunction.Sum, var type) when Defaults.IsWholeNumber(type) => typeof(long),
            _ => typeof(double),
        }).ToList();
        using var cursor = await RunAsync(query.Entity, writer, cancellationToken);
        var rows = (await cursor.ToListAsync(cancellationToken)).Select(document => (object?[])
        [
            .. keys.Select((type, index) => MongoValues.Read(document["_id"]["g" + index], type)),
            .. totals.Select((type, index) => document["n" + index] == 0 ? type == typeof(int) && aggregates[index].Function == AggregateFunction.Count ? 0 : null : MongoValues.Read(document["t" + index], type)),
        ]).ToList();

        // Without groups there is always one row, also when nothing was found.
        return rows.Count > 0 || groups.Count > 0 ? rows : [[.. aggregates.Select(aggregate => aggregate.Function == AggregateFunction.Count ? (object)0 : null)]];
    }

    public async Task<IReadOnlyList<object>> InsertAsync(
        EntityModel entity, IReadOnlyDictionary<string, object?> values, bool keepKey, CancellationToken cancellationToken)
    {
        var key = entity.FindProperty(entity.Key[0])!;
        var id = values.GetValueOrDefault(key.Name) is { } given ? MongoValues.ToBson(given, key, true) : key.ColumnType switch
        {
            "objectId" => ObjectId.GenerateNewId(),
            "uuid" or "legacy uuid" => MongoValues.ToBson(Guid.NewGuid(), key, true),
            _ when key.IsGenerated => MongoValues.ToBson(await NextIdAsync(entity, cancellationToken), key, true),
            _ => throw new KalvatoException(FailureReason.Invalid, "A required value is missing."),
        };
        var document = new BsonDocument("_id", id);
        foreach (var (name, value) in values.Where(pair => pair.Value is not null && !pair.Key.Equals(key.Name, StringComparison.OrdinalIgnoreCase)))
        {
            var property = DataPath.Resolve(entity, name).Property!;
            var parts = property.Column!.Split('.');
            var place = document;
            foreach (var part in parts[..^1])
            {
                place = place.Contains(part) ? place[part].AsBsonDocument : place.Add(part, new BsonDocument())[part].AsBsonDocument;
            }

            place[parts[^1]] = MongoValues.ToBson(value, property, true);
        }

        await (session is null ? Collection(entity).InsertOneAsync(document, cancellationToken: cancellationToken) : Collection(entity).InsertOneAsync(session, document, cancellationToken: cancellationToken));
        undo?.Push(() => Collection(entity).DeleteOneAsync(new BsonDocument("_id", id), CancellationToken.None));
        return [MongoValues.Read(id, key.Type)!];
    }

    /// <summary>The next number for a collection. It is never lower than the numbers that are already there.</summary>
    private async Task<long> NextIdAsync(EntityModel entity, CancellationToken cancellationToken)
    {
        var last = await Collection(entity).Find(FilterDefinition<BsonDocument>.Empty).Sort(new BsonDocument("_id", -1)).Limit(1).Project<BsonDocument>(new BsonDocument("_id", 1)).FirstOrDefaultAsync(cancellationToken);
        var highest = last?["_id"] is { IsNumeric: true } number ? number.ToInt64() : 0;
        var next = new BsonDocument("$set", new BsonDocument("last", new BsonDocument("$add", new BsonArray { new BsonDocument("$max", new BsonArray { "$last", highest }), 1L })));
        var counter = await database.GetCollection<BsonDocument>(MongoStore.Prefix + "counter").FindOneAndUpdateAsync<BsonDocument>(
            new BsonDocument("_id", "collection:" + entity.Table), PipelineDefinition<BsonDocument, BsonDocument>.Create(next),
            new FindOneAndUpdateOptions<BsonDocument> { IsUpsert = true, ReturnDocument = ReturnDocument.After }, cancellationToken);
        return counter["last"].ToInt64();
    }

    public async Task<bool> UpdateAsync(EntityModel entity, IReadOnlyList<object> key, IReadOnlyDictionary<string, object?> values, CancellationToken cancellationToken)
    {
        var (set, unset) = (new BsonDocument(), new BsonDocument());
        foreach (var (name, value) in values)
        {
            var property = DataPath.Resolve(entity, name).Property!;
            if (value is null)
            {
                // A missing field fits every class and every rule, and a field that holds null does not.
                unset[property.Column!] = "";
            }
            else
            {
                set[property.Column!] = MongoValues.ToBson(value, property, true);
            }
        }

        var change = new BsonDocument();
        if (set.ElementCount > 0)
        {
            change["$set"] = set;
        }

        if (unset.ElementCount > 0)
        {
            change["$unset"] = unset;
        }

        return change.ElementCount == 0 || await ChangeAsync(entity, Key(entity, key), change, cancellationToken) > 0;
    }

    public async Task<bool> DeleteAsync(EntityModel entity, IReadOnlyList<object> key, CancellationToken cancellationToken)
    {
        // MongoDB does not know about links, so Kalvato checks what a SQL database would check.
        var id = MongoValues.ToBson(key[0], entity.FindProperty(entity.Key[0]));
        foreach (var navigation in entity.Navigations.Where(navigation => !navigation.IsOwned && !navigation.HoldsForeignKey))
        {
            if (navigation.Join is not null)
            {
                if (!MongoWriter.HoldsArray(navigation))
                {
                    var list = MongoWriter.Ends(navigation).Remote;
                    await ChangeAllAsync(navigation.Target, new BsonDocument(list, id), new BsonDocument("$pull", new BsonDocument(list, id)), cancellationToken);
                }

                continue;
            }

            var linked = new BsonDocument(MongoWriter.Ends(navigation).Remote, id);
            var collection = Collection(navigation.Target);
            if (navigation.CascadesDelete)
            {
                foreach (var child in await (session is null ? collection.Find(linked) : collection.Find(session, linked)).Project<BsonDocument>(new BsonDocument("_id", 1)).ToListAsync(cancellationToken))
                {
                    await DeleteAsync(navigation.Target, [MongoValues.Read(child["_id"], navigation.Target.FindProperty(navigation.Target.Key[0])!.Type)!], cancellationToken);
                }

                continue;
            }

            if (await (session is null ? collection.Find(linked) : collection.Find(session, linked)).Limit(1).AnyAsync(cancellationToken))
            {
                throw new KalvatoException(FailureReason.Conflict, "Other records depend on this one, or a linked record no longer exists.");
            }
        }

        var filter = Key(entity, key);
        await RememberAsync(entity, filter, cancellationToken);
        var result = await (session is null ? Collection(entity).DeleteOneAsync(filter, cancellationToken) : Collection(entity).DeleteOneAsync(session, filter, cancellationToken: cancellationToken));
        return result.DeletedCount > 0;
    }

    /// <summary>MongoDB has no lock to ask for. Two transactions that write the same key cannot both go on, so this one writes a key and takes it away again.</summary>
    public async Task LockAsync(EntityModel entity, IReadOnlyList<object> key, CancellationToken cancellationToken)
    {
        if (session is null)
        {
            return;
        }

        var locks = database.GetCollection<BsonDocument>(MongoStore.Prefix + "lock");
        var mark = new BsonDocument("_id", new BsonDocument { ["collection"] = entity.Table!, ["key"] = MongoValues.ToBson(key[0], entity.FindProperty(entity.Key[0])) });
        if (!await locks.Find(session, mark).AnyAsync(cancellationToken))
        {
            await locks.InsertOneAsync(session, mark, cancellationToken: cancellationToken);
        }

        await locks.DeleteOneAsync(session, mark, cancellationToken: cancellationToken);
    }

    public Task LinkAsync(LinkedFrom from, IReadOnlyList<object> target, CancellationToken cancellationToken) => ChangeLinkAsync(from, target, "$addToSet", cancellationToken);

    public Task UnlinkAsync(LinkedFrom from, IReadOnlyList<object> target, CancellationToken cancellationToken) => ChangeLinkAsync(from, target, "$pull", cancellationToken);

    private async Task ChangeLinkAsync(LinkedFrom from, IReadOnlyList<object> target, string change, CancellationToken cancellationToken)
    {
        var (navigation, holds) = (from.Navigation, MongoWriter.HoldsArray(from.Navigation));
        var (local, remote) = MongoWriter.Ends(navigation);
        var (holder, holderKey, list) = holds ? (from.Parent, from.Key, local) : (navigation.Target, target, remote);
        var (other, otherKey) = holds ? (navigation.Target, target) : (from.Parent, from.Key);
        var filter = Key(holder, holderKey);

        // An empty list can be stored as null, and nothing can be added to that.
        var empty = new BsonDocument(filter) { [list] = BsonNull.Value };
        await ChangeAsync(holder, empty, new BsonDocument("$set", new BsonDocument(list, new BsonArray())), cancellationToken);
        await ChangeAsync(holder, filter, new BsonDocument(change, new BsonDocument(list, MongoValues.ToBson(otherKey[0], other.FindProperty(other.Key[0]), true))), cancellationToken);
    }

    /// <summary>Finds what the rows of a parent have in common. Null when there is no parent.</summary>
    private async Task<BsonDocument?> ViaAsync(EntityQuery query, CancellationToken cancellationToken)
    {
        if (query.Via is not { } via)
        {
            return null;
        }

        var (local, remote) = MongoWriter.Ends(via.Navigation);
        if (local == "_id")
        {
            return new BsonDocument(remote, MongoValues.ToBson(via.Key[0], via.Parent.FindProperty(via.Parent.Key[0])));
        }

        var collection = Collection(via.Parent);
        var filter = Key(via.Parent, via.Key);
        var parent = await (session is null ? collection.Find(filter) : collection.Find(session, filter)).Project<BsonDocument>(new BsonDocument(local, 1)).FirstOrDefaultAsync(cancellationToken);
        BsonValue? value = parent;
        foreach (var part in local.Split('.'))
        {
            value = value is BsonDocument document ? document.GetValue(part, null) : null;
        }

        return new BsonDocument(remote, new BsonDocument("$in", value as BsonArray ?? (value is null or BsonNull ? [] : [value])));
    }

    private Task<IAsyncCursor<BsonDocument>> RunAsync(EntityModel entity, MongoWriter writer, CancellationToken cancellationToken)
    {
        var pipeline = PipelineDefinition<BsonDocument, BsonDocument>.Create(writer.Stages);
        return session is null ? Collection(entity).AggregateAsync(pipeline, Options, cancellationToken) : Collection(entity).AggregateAsync(session, pipeline, Options, cancellationToken);
    }

    /// <summary>Keeps documents as they are now, to bring them back when the change fails.</summary>
    private async Task RememberAsync(EntityModel entity, BsonDocument filter, CancellationToken cancellationToken)
    {
        if (undo is null)
        {
            return;
        }

        foreach (var document in await Collection(entity).Find(filter).ToListAsync(cancellationToken))
        {
            undo.Push(() => Collection(entity).ReplaceOneAsync(new BsonDocument("_id", document["_id"]), document, new ReplaceOptions { IsUpsert = true }, CancellationToken.None));
        }
    }

    private async Task<long> ChangeAsync(EntityModel entity, BsonDocument filter, BsonDocument change, CancellationToken cancellationToken)
    {
        await RememberAsync(entity, filter, cancellationToken);
        return (await (session is null ? Collection(entity).UpdateOneAsync(filter, change, cancellationToken: cancellationToken) : Collection(entity).UpdateOneAsync(session, filter, change, cancellationToken: cancellationToken))).MatchedCount;
    }

    private async Task ChangeAllAsync(EntityModel entity, BsonDocument filter, BsonDocument change, CancellationToken cancellationToken)
    {
        await RememberAsync(entity, filter, cancellationToken);
        await (session is null ? Collection(entity).UpdateManyAsync(filter, change, cancellationToken: cancellationToken) : Collection(entity).UpdateManyAsync(session, filter, change, cancellationToken: cancellationToken));
    }

    private IMongoCollection<BsonDocument> Collection(EntityModel entity) => database.GetCollection<BsonDocument>(entity.Table!);

    private static BsonDocument Key(EntityModel entity, IReadOnlyList<object> key) => new("_id", MongoValues.ToBson(key[0], entity.FindProperty(entity.Key[0])));
}

/// <summary>What went wrong, in the same words as for the other databases.</summary>
internal static class MongoProblem
{
    public static Exception? Explain(Exception error)
    {
        var known = error switch
        {
            MongoWriteException { WriteError: { } write } => Say(write.Code, write.Category == ServerErrorCategory.DuplicateKey),
            MongoCommandException command => Say(command.Code, command.Code == 11000),
            _ => null,
        };

        // The rest of Kalvato knows errors of a database as this one type.
        return (Exception?)known ?? (error is MongoException or TimeoutException ? new MongoFailure(error) : null);
    }

    private static KalvatoException? Say(int code, bool isDuplicate) => isDuplicate ? new(FailureReason.Conflict, "Another record already has this value.") : code switch
    {
        121 => new(FailureReason.Invalid, "The database refused a value."),
        112 or 246 or 251 => new(FailureReason.Conflict, "Someone else is changing the same data. Try again."),
        _ => null,
    };
}

/// <summary>An error of MongoDB.</summary>
internal sealed class MongoFailure(Exception inner) : DbException(inner.Message, inner);
