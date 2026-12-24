namespace Kalvato.Cli.Tests;

public sealed class CommandTests
{
    [Theory]
    [InlineData("Host=db;Database=shop;Username=me;Password=x", true, "shop", "db")]
    [InlineData("Server=db;Database=shop;Integrated Security=true", false, "shop", "db")]
    [InlineData("Data Source=db;Initial Catalog=shop;User ID=me;Password=x", false, "shop", "db")]
    [InlineData("postgres://me:p%40ss@db:6543/shop?sslmode=require", true, "shop", "db")]
    [InlineData("postgresql://me@db/my%20shop", true, "my shop", "db")]
    public void Recognizes_the_database(string text, bool isPostgres, string name, string server)
    {
        var database = new Database(text, null, []);
        Assert.Equal((isPostgres, name, server), (database.IsPostgres, database.Name, database.Server));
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
    [InlineData("Server=db;Password=hunter2")]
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
