using System.Text.Json;
using Kalvato.Engine;
using Kalvato.History;
using Kalvato.Resources;
using MongoDB.Bson;
using MongoDB.Driver;

namespace Kalvato.Data.Tests;

/// <summary>What is different about MongoDB: keys that the driver makes, documents inside documents, lists of ids, missing fields, and no fixed schema.</summary>
public sealed class MongoTests : IAsyncLifetime
{
    private static CancellationToken Stop => TestContext.Current.CancellationToken;

    private readonly string _name = "kalvato_blog_net" + Environment.Version.Major;
    private IMongoClient? _client;

    private IMongoDatabase Database => _client!.GetDatabase(_name);

    public async ValueTask InitializeAsync()
    {
        if (Environment.GetEnvironmentVariable("KALVATO_TEST_MONGO") is not { Length: > 0 } text)
        {
            return;
        }

        _client = new MongoClient(text);
        await _client.DropDatabaseAsync(_name);
        ObjectId[] ids = [.. Enumerable.Range(0, 6).Select(_ => ObjectId.GenerateNewId())];
        await Database.GetCollection<BsonDocument>("authors").InsertManyAsync(
        [
            new() { ["_id"] = ids[0], ["name"] = "Ana", ["address"] = new BsonDocument { ["city"] = "Lima", ["zip"] = "15001" }, ["joined"] = new DateTime(2024, 5, 6, 0, 0, 0, DateTimeKind.Utc) },
            new() { ["_id"] = ids[1], ["name"] = "Bo", ["address"] = new BsonDocument { ["city"] = "Oslo" }, ["score"] = 7 },
        ]);
        await Database.GetCollection<BsonDocument>("tags").InsertManyAsync([new() { ["_id"] = ids[2], ["name"] = "News" }, new() { ["_id"] = ids[3], ["name"] = "Sport" }]);
        await Database.GetCollection<BsonDocument>("posts").InsertManyAsync(
        [
            new() { ["_id"] = ids[4], ["title"] = "First (1+1)", ["authorId"] = ids[0], ["tagIds"] = new BsonArray { ids[2], ids[3] }, ["words"] = new BsonArray { "a", "b" }, ["views"] = 10, ["price"] = new BsonDecimal128(1.10m), ["at"] = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc) },
            new() { ["_id"] = ids[5], ["title"] = "second", ["authorId"] = ids[1], ["tagIds"] = BsonNull.Value, ["views"] = 2.5, ["price"] = new BsonDecimal128(2.25m), ["at"] = new DateTime(2026, 2, 2, 0, 0, 0, DateTimeKind.Utc), ["blocks"] = new BsonArray { new BsonDocument("text", "x") } },
        ]);
        await Database.CreateCollectionAsync("rated", new CreateCollectionOptions<BsonDocument>
        {
            Validator = new BsonDocument("$jsonSchema", BsonDocument.Parse(
            """{ "bsonType": "object", "required": ["stars", "level"], "properties": { "stars": { "bsonType": "int", "maximum": 5, "description": "One to five." }, "level": { "enum": ["low", "high"], "bsonType": "string" }, "note": { "bsonType": "string", "maxLength": 20 } } }"""))
        });
        await Database.GetCollection<BsonDocument>("tags").Indexes.CreateOneAsync(new CreateIndexModel<BsonDocument>(new BsonDocument("name", 1), new() { Unique = true }));
    }

    public async ValueTask DisposeAsync()
    {
        if (_client is not null)
        {
            await _client.DropDatabaseAsync(_name);
        }
    }

    [Fact]
    public async Task Fields_and_links_are_found_in_the_documents()
    {
        var model = await ModelAsync();
        Assert.Equal(["Author", "Post", "Rated", "Tag"], model.Entities.Select(entity => entity.Name));
        var post = model.Find("Post")!;
        Assert.Equal(["At", "AuthorId", "Blocks", "Id", "Price", "Title", "Views", "Words"], post.Properties.Select(property => property.Name).Order());
        Assert.Equal(typeof(double), post.FindProperty("Views")!.Type);
        Assert.True(post.FindProperty("Blocks")!.IsReadOnly);
        Assert.False(post.FindProperty("Words")!.IsReadOnly);
        Assert.Equal((NavigationKind.Reference, "Author"), (post.FindNavigation("Author")!.Kind, post.FindNavigation("Author")!.Target.Name));
        Assert.Equal((NavigationKind.ManyToMany, "Tag"), (post.FindNavigation("Tags")!.Kind, post.FindNavigation("Tags")!.Target.Name));
        Assert.Equal(NavigationKind.ManyToMany, model.Find("Tag")!.FindNavigation("Posts")!.Kind);
        Assert.Equal(["City", "Zip"], model.Find("Author")!.FindNavigation("Address")!.Target.Properties.Select(property => property.Name).Order());

        // This collection is empty, so only its rules tell what belongs in it.
        var rated = model.Find("Rated")!;
        Assert.Equal((typeof(int), false, "One to five."), (rated.FindProperty("Stars")!.Type, rated.FindProperty("Stars")!.IsNullable, rated.FindProperty("Stars")!.Comment));
        Assert.Equal(["low", "high"], rated.FindProperty("Level")!.EnumValues);
        Assert.Equal(20, rated.FindProperty("Note")!.MaxLength);
    }

    [Fact]
    public async Task Records_are_saved_changed_linked_and_deleted()
    {
        await using var session = await OpenAsync();
        var posts = await session.ViewAsync("posts");
        var author = (await session.ListAsync("authors")).Rows.Single(row => row.Title == "Ana").Key;
        var tags = (await session.ListAsync("tags")).Rows.ToDictionary(row => row.Title, row => row.Key);

        var key = await SaveAsync(session, posts, null, new { Title = "Third", Author = author, Views = 3, Price = "9.99", Words = new[] { "x", "y" }, At = "2026-03-04T05:06:07Z" });
        var stored = await FindAsync("posts", key);
        Assert.Equal((BsonType.ObjectId, BsonType.Double, BsonType.Decimal128, BsonType.DateTime), (stored["authorId"].BsonType, stored["views"].BsonType, stored["price"].BsonType, stored["at"].BsonType));
        Assert.Equal(new DateTime(2026, 3, 4, 5, 6, 7, DateTimeKind.Utc), stored["at"].ToUniversalTime());

        // A value that is taken away leaves no field behind.
        await SaveAsync(session, posts, key, new { Title = "Third again", At = (string?)null });
        stored = await FindAsync("posts", key);
        Assert.Equal(("Third again", false), (stored["title"].AsString, stored.Contains("at")));
        Assert.Equal([HistoryKind.Updated, HistoryKind.Created], (await session.Engine.HistoryAsync(session.Context, posts, key)).Entries.Select(entry => entry.Kind));

        var linked = await session.Engine.OpenAsync(session.Context, "posts", key, "Tags");
        await session.Engine.LinkAsync(session.Context, linked, [tags["News"], tags["Sport"]], true);
        Assert.Equal(2, (await FindAsync("posts", key))["tagIds"].AsBsonArray.Count);
        await session.Engine.LinkAsync(session.Context, linked, [tags["News"]], false);
        Assert.Equal(["Sport"], (await session.Engine.ListAsync(session.Context, linked, new())).Rows.Select(row => row.Title));

        // Nothing in MongoDB keeps an author with posts. Kalvato does.
        var authors = await session.ViewAsync("authors");
        var kept = await Assert.ThrowsAsync<KalvatoException>(() => session.Engine.ChangeAsync(session.Context, authors, Ability.Delete, new() { Keys = [author] }));
        Assert.Equal(FailureReason.Conflict, kept.Reason);

        // A tag leaves the lists that it is in.
        await session.Engine.ChangeAsync(session.Context, await session.ViewAsync("tags"), Ability.Delete, new() { Keys = [tags["Sport"]] });
        Assert.Empty((await FindAsync("posts", key))["tagIds"].AsBsonArray);

        await session.Engine.ChangeAsync(session.Context, posts, Ability.Delete, new() { Keys = [key] });
        Assert.Null(await FindAsync("posts", key));
        var gone = (await session.Engine.ListHistoryAsync(session.Context, posts, new(Kind: HistoryKind.Removed))).Entries.First();
        await session.Engine.RestoreRemovedAsync(session.Context, posts, gone.Id);
        Assert.Equal("Third again", (await FindAsync("posts", key))["title"]);
    }

    [Fact]
    public async Task Search_filters_and_order_follow_links_and_parts()
    {
        await using var session = await OpenAsync();
        async Task<string[]> TitlesAsync(string resource, ListRequest request) => [.. (await session.ListAsync(resource, request)).Rows.Select(row => row.Title)];

        // Signs with a meaning in a pattern are plain letters here.
        Assert.Equal(["First (1+1)"], await TitlesAsync("posts", new() { Search = "(1+1" }));
        Assert.Equal(["second"], await TitlesAsync("posts", new() { Search = "SECOND" }));
        Assert.Empty(await TitlesAsync("posts", new() { Search = ".*" }));
        Assert.Equal(["second", "First (1+1)"], await TitlesAsync("posts", new() { Sort = [new("Author.Name", true)] }));
        Assert.Equal(["Bo", "Ana"], await TitlesAsync("authors", new() { Sort = [new("Address.City", true)] }));
        Assert.Equal(["Bo"], await TitlesAsync("authors", new() { Search = "oslo" }));
    }

    [Fact]
    public async Task Refused_values_and_equal_values_are_explained()
    {
        await using var session = await OpenAsync();
        var tags = await session.ViewAsync("tags");
        var twice = await Assert.ThrowsAsync<KalvatoException>(() => SaveAsync(session, tags, null, new { Name = "News" }));
        Assert.Contains("Name", twice.Errors!.Keys);
        var refused = await Assert.ThrowsAsync<KalvatoException>(async () => await SaveAsync(session, await session.ViewAsync("rateds"), null, new { Stars = 9, Level = "low" }));
        Assert.Equal(FailureReason.Invalid, refused.Reason);
        Assert.Equal(0, await Database.GetCollection<BsonDocument>("rated").CountDocumentsAsync(new BsonDocument(), cancellationToken: Stop));
    }

    [Fact]
    public async Task A_class_brings_fields_that_no_document_has()
    {
        await using var session = await OpenAsync();
        var authors = await session.ViewAsync("authors");
        Assert.Equal((typeof(DateTime), "retiredAt"), (authors.Resource.Entity.FindProperty("RetiredAt")!.Type, authors.Resource.Entity.FindProperty("RetiredAt")!.Column));
        var key = await SaveAsync(session, authors, null, new Dictionary<string, object> { ["Name"] = "Cy", ["RetiredAt"] = "2026-05-01T00:00:00Z", ["Address.City"] = "Rome" });
        var stored = await FindAsync("authors", key);
        Assert.Equal((new DateTime(2026, 5, 1, 0, 0, 0, DateTimeKind.Utc), "Rome"), (stored["retiredAt"].ToUniversalTime(), stored["address"]["city"].AsString));
    }

    [Fact]
    public async Task Ids_can_be_numbers_that_Kalvato_counts()
    {
        Assert.SkipWhen(_client is null, "No connection string for MongoDB.");
        await Database.GetCollection<BsonDocument>("seats").InsertOneAsync(new() { ["_id"] = 41, ["name"] = "A" }, cancellationToken: Stop);
        await using var session = await Session.OpenPlainAsync(panel => panel.AddMongoDB(_ => Database, options => options.NumberIds("seats")).AddAllTables());
        var seats = await session.ViewAsync("seats");
        Assert.Equal(["42", "43"], [await SaveAsync(session, seats, null, new { Name = "B" }), await SaveAsync(session, seats, null, new { Name = "C" })]);
    }

    private sealed class Author
    {
        public ObjectId Id { get; set; }

        public string Name { get; set; } = "";

        public Address? Address { get; set; }

        public int? Score { get; set; }

        public DateTime? RetiredAt { get; set; }
    }

    private sealed class Address
    {
        public string? City { get; set; }
    }

    private sealed class Authors : Resource<Author>
    {
        public override void Configure(ResourceBuilder<Author> r) => r.Table(t => t.Column(a => a.Name).Searchable().Column(a => a.Address!.City).Searchable().Sortable());
    }

    private async Task<DataModel> ModelAsync()
    {
        Assert.SkipWhen(_client is null, "No connection string for MongoDB.");
        var panel = new PanelBuilder("blog").AddMongoDB(_ => Database);
        return await panel.Providers[0].GetModelAsync(null!, Stop);
    }

    private async Task<Session> OpenAsync()
    {
        Assert.SkipWhen(_client is null, "No connection string for MongoDB.");
        return await Session.OpenPlainAsync(panel => panel.AddMongoDB(_ => Database).AddResource<Authors>().AddAllTables());
    }

    private async Task<BsonDocument> FindAsync(string collection, string key) =>
        await Database.GetCollection<BsonDocument>(collection).Find(new BsonDocument("_id", ObjectId.Parse(key))).FirstOrDefaultAsync(Stop);

    private static Task<string> SaveAsync(Session session, ResourceView view, string? key, object values) =>
        session.Engine.SaveAsync(session.Context, view, key, new() { Values = JsonSerializer.SerializeToElement(values).EnumerateObject().ToDictionary(value => value.Name, value => value.Value) });
}
