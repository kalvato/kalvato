using Kalvato.Sample.Shop.Data;
using Microsoft.EntityFrameworkCore;

namespace Kalvato.Data.Tests;

/// <summary>How the panel creates its own tables.</summary>
public sealed class StorageTests(Databases databases)
{
    public static readonly TheoryData<Source> Sources = [Source.PostgresEf, Source.SqlServerEf, Source.MySqlEf, Source.OracleEf, Source.SqliteEf, Source.Mongo];

    [Theory, MemberData(nameof(Sources))]
    public async Task Many_first_requests_at_once_find_a_new_database_ready(Source source)
    {
        // Skips the test when there is no such server.
        await using (databases.Scope(source))
        {
        }

        var server = Server.Of(source);
        var name = "kalvato_first_net" + Environment.Version.Major;
        var connection = server.Database(name)!;
        var mongo = source == Source.Mongo ? MongoShop.Database.Client : null;
        var options = new DbContextOptionsBuilder<ShopDb>();
        server.Use(options, connection);
        await using var db = new ShopDb(options.Options);
        for (var round = 0; round < 3; round++)
        {
            await server.DropAsync(db);
            await server.CreateAsync(db);
            if (mongo is not null)
            {
                await mongo.DropDatabaseAsync(name, TestContext.Current.CancellationToken);
            }

            // Every panel stands for a server of its own, and each of them gets two requests.
            var sessions = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => Session.OpenPlainAsync(panel =>
            {
                if (mongo is not null)
                {
                    panel.AddMongoDB(_ => mongo.GetDatabase(name));
                }
                else
                {
                    panel.AddSql(_ => server.Connect(connection));
                }
            })));
            await Task.WhenAll(sessions.SelectMany(session => new[] { session, session }).Select(session => Task.Run(() => session.Engine.PrepareStorageAsync(session.Context))));
            foreach (var session in sessions)
            {
                Assert.Empty((await session.Engine.InboxAsync(session.Context)).Items);
                await session.DisposeAsync();
            }
        }

        await server.DropAsync(db);
        if (mongo is not null)
        {
            await mongo.DropDatabaseAsync(name, TestContext.Current.CancellationToken);
        }
    }
}
