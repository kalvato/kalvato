using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using Kalvato.Data;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Driver;

namespace Kalvato.Cli.Tests;

public sealed class ServeTests(Databases databases)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory, MemberData(nameof(Databases.Kinds), MemberType = typeof(Databases))]
    public async Task Opens_an_unknown_database_quickly_and_read_only(DatabaseKind kind)
    {
        var watch = Stopwatch.StartNew();
        await using var app = await Running.StartAsync(new Database(databases.Connection(kind), kind.ToString(), []), canWrite: false);
        var panel = await app.Client.GetFromJsonAsync<JsonElement>("admin/api/meta", Token);
        var response = await app.PostAsync("resources/customers/list", new { });
        var list = await response.Content.ReadFromJsonAsync<JsonElement>(Token);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), $"The first page took {watch.Elapsed}.");

        // 50 tables, one of them only links two others, and a view.
        Assert.Equal(50, panel.GetProperty("resources").GetArrayLength());
        Assert.Equal(2, list.GetProperty("rows").GetArrayLength());
        Assert.DoesNotContain("password", list.GetRawText(), StringComparison.OrdinalIgnoreCase);

        var refused = await app.PostAsync("resources/tags/records", new { values = new { Name = "New" } });
        Assert.False(refused.IsSuccessStatusCode);
        Assert.Equal(1L, Convert.ToInt64(await databases.ReadAsync(kind, "select count(*) from tags"), System.Globalization.CultureInfo.InvariantCulture));
    }

    [Theory, MemberData(nameof(Databases.Kinds), MemberType = typeof(Databases))]
    public async Task Saves_when_writing_is_allowed(DatabaseKind kind)
    {
        await using var app = await Running.StartAsync(new Database(databases.Connection(kind), kind.ToString(), []), canWrite: true);
        var saved = await app.PostAsync("resources/employees/records", new { values = new { FullName = "Cleo" } });
        Assert.True(saved.IsSuccessStatusCode, await saved.Content.ReadAsStringAsync(Token));
        Assert.Equal("Cleo", await databases.ReadAsync(kind, "select max(full_name) from employees"));
    }

    [Fact]
    public async Task Opens_MongoDB_and_adds_nothing_to_it()
    {
        var address = Environment.GetEnvironmentVariable("KALVATO_TEST_MONGO");
        Assert.SkipWhen(string.IsNullOrEmpty(address), "No connection string for MongoDB.");
        var url = new MongoUrlBuilder(address) { DatabaseName = "kalvato_cli_net" + Environment.Version.Major };
        var client = new MongoClient(address);
        await client.DropDatabaseAsync(url.DatabaseName, Token);
        var mongo = client.GetDatabase(url.DatabaseName);
        await mongo.GetCollection<MongoDB.Bson.BsonDocument>("customers").InsertOneAsync(new() { ["name"] = "Ana", ["address"] = new MongoDB.Bson.BsonDocument("city", "Lima") }, cancellationToken: Token);
        try
        {
            await using var app = await Running.StartAsync(new Database(url.ToString(), null, []), canWrite: false);
            var response = await app.PostAsync("resources/customers/list", new { });
            Assert.Contains("Ana", await response.Content.ReadAsStringAsync(Token), StringComparison.Ordinal);
            Assert.False((await app.PostAsync("resources/customers/records", new { values = new { Name = "Bo" } })).IsSuccessStatusCode);
            Assert.Equal(["customers"], await (await mongo.ListCollectionNamesAsync(cancellationToken: Token)).ToListAsync(Token));
        }
        finally
        {
            await client.DropDatabaseAsync(url.DatabaseName, Token);
        }
    }

    [Fact]
    public async Task Exported_files_are_gone_when_the_tool_stops()
    {
        string folder;
        await using (var app = await Running.StartAsync(new Database(databases.Connection(), null, []), canWrite: false))
        {
            var response = await app.PostAsync("resources/customers/export", new { format = "csv" });
            var job = await response.Content.ReadFromJsonAsync<JsonElement>(Token);
            for (var tries = 0; job.GetProperty("state").GetString() is "waiting" or "running" && tries < 100; tries++)
            {
                await Task.Delay(100, Token);
                job = await app.Client.GetFromJsonAsync<JsonElement>("admin/api/jobs/" + job.GetProperty("id").GetString(), Token);
            }

            var file = await app.Client.GetStringAsync($"admin/api/jobs/{job.GetProperty("id").GetString()}/file", Token);
            Assert.Equal(3, file.Split("\r\n", StringSplitOptions.RemoveEmptyEntries).Length);
            Assert.DoesNotContain("password", file, StringComparison.OrdinalIgnoreCase);
            folder = app.Folder;
            Assert.NotEmpty(Directory.GetFiles(folder, "*", SearchOption.AllDirectories));
        }

        Assert.False(Directory.Exists(folder));
    }

    [Fact]
    public async Task Refuses_a_name_that_only_points_to_this_computer()
    {
        await using var app = await Running.StartAsync(new Database(databases.Connection(), null, []), canWrite: false);
        using var request = new HttpRequestMessage(HttpMethod.Get, "admin/api/meta");
        request.Headers.Host = "evil.example";
        Assert.Equal(HttpStatusCode.BadRequest, (await app.Client.SendAsync(request, Token)).StatusCode);
    }

    private sealed class Running : IAsyncDisposable
    {
        private readonly Microsoft.AspNetCore.Builder.WebApplication _app;

        private Running(Microsoft.AspNetCore.Builder.WebApplication app, int port) =>
            (_app, Client) = (app, new HttpClient { BaseAddress = new($"http://localhost:{port}/") });

        public HttpClient Client { get; }

        /// <summary>Where the tool keeps files while it runs.</summary>
        public string Folder => ((Files.LocalFileStore)_app.Services.GetRequiredService<Files.IFileStore>()).Folder;

        public static async Task<Running> StartAsync(Database database, bool canWrite)
        {
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            var app = ServeCommand.Create(database, canWrite, port);
            await app.StartAsync(Token);
            return new(app, port);
        }

        public async Task<HttpResponseMessage> PostAsync(string address, object body)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "admin/api/" + address) { Content = JsonContent.Create(body) };
            request.Headers.Add("X-Kalvato", "1");
            return await Client.SendAsync(request, Token);
        }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await _app.StopAsync(CancellationToken.None);
            await _app.DisposeAsync();
        }
    }
}
