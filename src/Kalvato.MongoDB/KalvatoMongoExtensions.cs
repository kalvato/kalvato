using Kalvato.Mongo;
using MongoDB.Driver;

namespace Kalvato;

/// <summary>Connects a panel to MongoDB.</summary>
public static class KalvatoMongoExtensions
{
    /// <summary>
    /// Reads and writes the collections of a MongoDB database, version 5.0 or later.
    /// Changes that belong together are saved in one transaction when the server is a replica set, as MongoDB Atlas always is.
    /// A single server has no transactions, so there each document is saved on its own.
    /// </summary>
    /// <param name="panel">The panel.</param>
    /// <param name="database">Returns the database, for example from a registered IMongoClient.</param>
    /// <param name="configure">Names collections, classes and links that Kalvato cannot find by itself.</param>
    public static PanelBuilder AddMongoDB(this PanelBuilder panel, Func<IServiceProvider, IMongoDatabase> database, Action<MongoOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(panel);
        ArgumentNullException.ThrowIfNull(database);
        var options = new MongoOptions();
        configure?.Invoke(options);
        panel.Providers.Add(new MongoDataProvider(database, options));
        return panel;
    }
}

/// <summary>Settings for a MongoDB database.</summary>
public sealed class MongoOptions
{
    /// <summary>The collections to read. When empty, all of them are read.</summary>
    public ISet<string> Collections { get; } = new HashSet<string>(StringComparer.Ordinal);

    /// <summary>Shows everything but changes nothing, whatever the user may do.</summary>
    public bool ReadOnly { get; set; }

    /// <summary>How many documents of each collection are read at the start to learn which fields there are.</summary>
    public int SampleSize { get; set; } = 200;

    internal HashSet<string> Numbered { get; } = new(StringComparer.Ordinal);

    internal Dictionary<string, Type> Classes { get; } = new(StringComparer.Ordinal);

    internal List<(string Collection, string Field, string Target, bool DeletesTogether)> Links { get; } = [];

    /// <summary>
    /// Names the class of a collection, so that fields are known that no document has yet. The names and types of fields follow the class map of the driver.
    /// </summary>
    /// <typeparam name="T">The class of the documents.</typeparam>
    /// <param name="collection">The name of the collection.</param>
    public MongoOptions Collection<T>(string collection)
    {
        Classes[collection] = typeof(T);
        return this;
    }

    /// <summary>
    /// Lets Kalvato give new documents the next whole number as their _id. Use it only when nothing else in your app counts these numbers.
    /// Without it, the form asks for an _id that is a number or a text. An ObjectId or a UUID is always made for you.
    /// </summary>
    /// <param name="collections">The names of the collections.</param>
    public MongoOptions NumberIds(params string[] collections)
    {
        ArgumentNullException.ThrowIfNull(collections);
        Numbered.UnionWith(collections);
        return this;
    }

    /// <summary>
    /// Says that a field holds the _id of a document in another collection, or an array of them.
    /// Fields such as customerId and tagIds are found without this when there is a collection with that name.
    /// </summary>
    /// <param name="collection">The collection with the field.</param>
    /// <param name="field">The field, for example "customer" or "address.city".</param>
    /// <param name="target">The collection that it points to.</param>
    /// <param name="deletesTogether">True when these documents go together with the one that they point to, as the lines of an order do. Without it, a document that others point to cannot be deleted.</param>
    public MongoOptions Link(string collection, string field, string target, bool deletesTogether = false)
    {
        Links.Add((collection, field, target, deletesTogether));
        return this;
    }
}
