using Kalvato.Sample.Shop.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using MongoDB.Bson;
using MongoDB.Driver;

namespace Kalvato.Data.Tests;

/// <summary>Copies the shop to MongoDB, in the way that an app without a SQL database would keep it: tags are a list of ids in each product.</summary>
internal static class MongoShop
{
    private static readonly Lazy<IMongoClient> Client = new(() => new MongoClient(Environment.GetEnvironmentVariable("KALVATO_TEST_MONGO")));

    public static IMongoDatabase Database => Client.Value.GetDatabase("kalvato_test_net" + Environment.Version.Major);

    public static Task DropAsync() => Client.Value.DropDatabaseAsync(Database.DatabaseNamespace.DatabaseName);

    private static IEnumerable<IEntityType> Types(ShopDb db) => db.Model.GetEntityTypes().Where(type => !type.HasSharedClrType && !type.IsOwned());

    /// <summary>Copies everything from SQLite to MongoDB.</summary>
    public static async Task WriteAsync(ShopDb db)
    {
        foreach (var type in Types(db))
        {
            var collection = Database.GetCollection<BsonDocument>(type.GetTableName());
            var records = await ((IQueryable<object>)typeof(DbContext).GetMethod(nameof(DbContext.Set), [])!.MakeGenericMethod(type.ClrType).Invoke(db, null)!).IgnoreQueryFilters().ToListAsync();
            var tags = type.ClrType == typeof(Product) ? (await db.Products.Include(product => product.Tags).ToListAsync()).ToDictionary(product => product.Id, product => product.Tags.Select(tag => tag.Id).ToList()) : null;
            var documents = records.Select(record =>
            {
                var document = new BsonDocument(type.GetProperties().Select(property => (Name: property.IsPrimaryKey() ? "_id" : property.GetColumnName(), Value: db.Entry(record).Property(property.Name).CurrentValue))
                    .Where(pair => pair.Value is not null).Select(pair => new BsonElement(pair.Name, Value(pair.Value!))));
                if (record is Product { Id: var id })
                {
                    document["tag_ids"] = new BsonArray(tags![id]);
                }

                return document;
            }).ToList();
            await collection.DeleteManyAsync(new BsonDocument());
            if (documents.Count > 0)
            {
                await collection.InsertManyAsync(documents);
            }

            foreach (var index in type.GetIndexes())
            {
                await collection.Indexes.CreateOneAsync(new CreateIndexModel<BsonDocument>(
                    new BsonDocument(index.Properties.Select(property => new BsonElement(((IReadOnlyProperty)property).GetColumnName(), 1))), new CreateIndexOptions { Unique = index.IsUnique }));
            }
        }
    }

    /// <summary>Copies everything from MongoDB to SQLite.</summary>
    public static async Task ReadAsync(ShopDb db)
    {
        db.ChangeTracker.Clear();
        await db.Database.OpenConnectionAsync();
        try
        {
            await RunAsync("pragma foreign_keys = 0");
            foreach (var table in db.Model.GetEntityTypes().Select(type => type.GetTableName()).Distinct())
            {
                await RunAsync($"delete from \"{table}\"");
            }

            await RunAsync("pragma foreign_keys = 1");
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
        }

        var tags = new List<(Product Product, List<int> Ids)>();
        foreach (var type in Types(db))
        {
            foreach (var document in await Database.GetCollection<BsonDocument>(type.GetTableName()).Find(new BsonDocument()).ToListAsync())
            {
                var record = Activator.CreateInstance(type.ClrType)!;
                var entry = db.Entry(record);
                foreach (var property in type.GetProperties())
                {
                    if (document.TryGetValue(property.IsPrimaryKey() ? "_id" : property.GetColumnName(), out var value) && !value.IsBsonNull)
                    {
                        entry.Property(property.Name).CurrentValue = Value(value, Nullable.GetUnderlyingType(property.ClrType) ?? property.ClrType);
                    }
                }

                entry.State = EntityState.Added;
                if (record is Product product && document.TryGetValue("tag_ids", out var ids) && ids.IsBsonArray)
                {
                    tags.Add((product, [.. ids.AsBsonArray.Select(id => id.ToInt32())]));
                }
            }
        }

        foreach (var (product, ids) in tags)
        {
            product.Tags.AddRange(db.Tags.Local.Where(tag => ids.Contains(tag.Id)));
        }

        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        async Task RunAsync(string sql)
        {
            await using var command = db.Database.GetDbConnection().CreateCommand();
            command.CommandText = sql;
            await command.ExecuteNonQueryAsync();
        }
    }

    public static bool Holds(ShopDb db) => db.Database.GetConnectionString()!.EndsWith("_mongo.db", StringComparison.Ordinal);

    /// <summary>What a hook of an app could do: writes the total of an order in the same transaction.</summary>
    public static async Task SumAsync(IClientSessionHandle? session, int order)
    {
        var (lines, orders, mine) = (Database.GetCollection<BsonDocument>("order_lines"), Database.GetCollection<BsonDocument>("orders"), new BsonDocument("order_id", order));
        var found = await (session is null ? lines.Find(mine) : lines.Find(session, mine)).ToListAsync();
        var change = new BsonDocument("$set", new BsonDocument("total", new BsonDecimal128(found.Sum(line => line["quantity"].ToInt32() * line["unit_price"].ToDecimal()))));
        var filter = new BsonDocument("_id", order);
        await (session is null ? orders.UpdateOneAsync(filter, change) : orders.UpdateOneAsync(session, filter, change));
    }

    private static object Value(BsonValue value, Type type) =>
        type.IsEnum ? Enum.Parse(type, value.AsString)
        : type == typeof(DateTime) ? value.ToUniversalTime()
        : type == typeof(DateOnly) ? DateOnly.FromDateTime(value.ToUniversalTime())
        : type == typeof(TimeOnly) ? TimeOnly.Parse(value.AsString, System.Globalization.CultureInfo.InvariantCulture)
        : type == typeof(Guid) ? value.AsGuid
        : type == typeof(string) ? value.AsString
        : type == typeof(decimal) ? value.ToDecimal()
        : Convert.ChangeType(BsonTypeMapper.MapToDotNetValue(value), type, System.Globalization.CultureInfo.InvariantCulture);

    private static BsonValue Value(object value) => value switch
    {
        decimal number => new BsonDecimal128(number),
        DateTime time => new BsonDateTime(DateTime.SpecifyKind(time, DateTimeKind.Utc)),
        DateOnly date => new BsonDateTime(date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc)),
        TimeOnly time => time.ToString("HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture),
        Guid id => new BsonBinaryData(id, GuidRepresentation.Standard),
        Enum choice => choice.ToString(),
        _ => BsonValue.Create(value),
    };
}
