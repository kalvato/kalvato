using Kalvato.Data;

namespace Kalvato.Cli.Tests;

public sealed class CommandTests
{
    [Theory]
    [InlineData("Host=db;Database=shop;Username=me;Password=x", DatabaseKind.PostgreSql, "shop", "db")]
    [InlineData("Server=db;Database=shop;Integrated Security=true", DatabaseKind.SqlServer, "shop", "db")]
    [InlineData("Data Source=db;Initial Catalog=shop;User ID=me;Password=x", DatabaseKind.SqlServer, "shop", "db")]
    [InlineData("postgres://me:p%40ss@db:6543/shop?sslmode=require", DatabaseKind.PostgreSql, "shop", "db")]
    [InlineData("postgresql://me@db/my%20shop", DatabaseKind.PostgreSql, "my shop", "db")]
    [InlineData("Server=db;Port=3306;Database=shop;User=me;Password=x", DatabaseKind.MySql, "shop", "db")]
    [InlineData("Server=db;Database=shop;Uid=me;Pwd=x;AllowPublicKeyRetrieval=true", DatabaseKind.MySql, "shop", "db")]
    [InlineData("Data Source=db:1521/SHOP;User Id=me;Password=x", DatabaseKind.Oracle, "me", "db:1521/SHOP")]
    [InlineData("mysql://me:p%40ss@db/shop?ssl-mode=REQUIRED", DatabaseKind.MySql, "shop", "db")]
    public void Recognizes_the_database(string text, DatabaseKind kind, string name, string server)
    {
        var database = new Database(text, null, []);
        Assert.Equal((kind, name, server), (database.Kind, database.Name, database.Server));
    }

    [Fact]
    public async Task Knows_MongoDB_and_what_it_cannot_do_with_it()
    {
        var database = new Database("mongodb://me:x@db:27018/shop", null, []);
        Assert.Equal((true, "shop", "db:27018"), (database.IsMongo, database.Name, database.Server));
        var error = new StringWriter();
        Assert.Equal(1, await CommandLine.RunAsync(["generate", "mongodb://db/shop"], TextWriter.Null, error, TestContext.Current.CancellationToken));
        Assert.Contains("AddMongoDB", error.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Data Source=data/shop.db")]
    [InlineData("Filename=data/shop.db")]
    [InlineData("Data Source=data/shop.db;Mode=ReadOnly")]
    public async Task Opens_a_file_and_never_makes_one(string text)
    {
        var database = new Database(text, null, []);
        Assert.Equal((DatabaseKind.Sqlite, "shop.db"), (database.Kind, database.Name));
        await Assert.ThrowsAsync<CommandException>(() => database.CheckAsync(TestContext.Current.CancellationToken));
        Assert.False(File.Exists("data/shop.db"));
    }

    [Fact]
    public void Reads_every_part_of_an_address()
    {
        using var connection = new Database("postgres://me:p%40ss@db:6543/shop?sslmode=verify-full", null, []).Connect();
        var parts = new Npgsql.NpgsqlConnectionStringBuilder(connection.ConnectionString);
        Assert.Equal(("me", "p@ss", 6543, Npgsql.SslMode.VerifyFull), (parts.Username, parts.Password, parts.Port, parts.SslMode));
    }

    [Theory]
    [InlineData("Host=db;Pasword=hunter2")]
    [InlineData("Host=db;Port=hunter2")]
    [InlineData("postgres://me:hunter2@db:port/shop")]
    [InlineData("hunter2")]
    [InlineData("mysql://me:hunter2@db:port/shop")]
    [InlineData("mysql://me:hunter2@db")]
    [InlineData("Server=db;Password=hunter2")]
    [InlineData("mongodb://me:hunter2@db:port/shop")]
    [InlineData("mongodb://me:hunter2@db")]
    public async Task Never_repeats_the_password(string text)
    {
        var (output, error) = (new StringWriter(), new StringWriter());
        Assert.Equal(1, await CommandLine.RunAsync(["generate", text], output, error, TestContext.Current.CancellationToken));
        Assert.NotEqual("", error.ToString());
        Assert.DoesNotContain("hunter2", output.ToString() + error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("serve", "--port")]
    [InlineData("serve", "--port", "0", "Host=x")]
    [InlineData("serve", "--output", "x")]
    [InlineData("generate", "--for", "java")]
    [InlineData("generate", "--namespace", "1x")]
    [InlineData("destroy")]
    public async Task Explains_a_wrong_command(params string[] args)
    {
        var error = new StringWriter();
        Assert.Equal(1, await CommandLine.RunAsync(args, TextWriter.Null, error, TestContext.Current.CancellationToken));
        Assert.NotEqual("", error.ToString());
    }
}
