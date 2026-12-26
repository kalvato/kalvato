using System.Reflection;
using System.Security.Claims;
using Kalvato.Data;
using Kalvato.Engine;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.Extensions.DependencyInjection;

namespace Kalvato.Cli.Tests;

public sealed class GenerateTests(Databases databases)
{
    private const string ImplicitUsings = """
        global using System; global using System.Collections.Generic; global using System.IO; global using System.Linq; global using System.Net.Http; global using System.Threading;
        global using System.Threading.Tasks; global using Microsoft.AspNetCore.Builder; global using Microsoft.AspNetCore.Hosting; global using Microsoft.AspNetCore.Http;
        global using Microsoft.AspNetCore.Routing; global using Microsoft.Extensions.Configuration; global using Microsoft.Extensions.DependencyInjection;
        global using Microsoft.Extensions.Hosting; global using Microsoft.Extensions.Logging;
        """;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public static MatrixTheoryData<DatabaseKind, bool> Everything => new(Enum.GetValues<DatabaseKind>(), [false, true]);

    [Theory, MemberData(nameof(Everything))]
    public async Task Code_compiles_and_shows_the_same_panel(DatabaseKind kind, bool forEf)
    {
        // Older versions of the EF provider need another way to map database enums, and another driver.
        Assert.SkipWhen(kind == DatabaseKind.PostgreSql && forEf && Environment.Version.Major < 10, "The printed setup is for EF Core 10 and later.");

        var database = new Database(databases.Connection(kind), kind.ToString(), []);
        var generator = await GenerateCommand.ReadAsync(database, new("Shop.Admin", forEf ? "ShopDb" : null, kind), Token);
        var assembly = Compile([.. generator.Files().Values, Setup(generator.Program())]);

        await using var services = Build(assembly, databases.Connection(kind));
        await using var scope = services.CreateAsyncScope();
        var actual = await Panel.BuildAsync(services.GetRequiredService<PanelBuilder>(), scope.ServiceProvider, Token);
        var expected = await Panel.BuildAsync(database.AddTo(new PanelBuilder("serve"), readOnly: false).AddAllTables(), scope.ServiceProvider, Token);

        Assert.Equal(expected.Resources.Select(resource => resource.Name).Order(), actual.Resources.Select(resource => resource.Name).Order());
        var engine = new PanelEngine(actual);
        var context = new KalvatoContext(new ClaimsPrincipal(new ClaimsIdentity("test")), scope.ServiceProvider, Token);
        foreach (var resource in expected.Resources)
        {
            var same = actual.Find(resource.Name)!;
            Assert.Equal((resource.Label, resource.PluralLabel, resource.Group, resource.TitlePath, resource.SoftDelete?.Name), (same.Label, same.PluralLabel, same.Group, same.TitlePath, same.SoftDelete?.Name));

            // EF Core cannot map types such as inet, so those columns are left out on purpose.
            Assert.Equal(resource.Table.Columns.Where(column => !forEf || !column.Path!.Property!.ReadAsText).Select(column => (column.Name, column.Label, column.IsHidden)),
                same.Table.Columns.Select(column => (column.Name, column.Label, column.IsHidden)));
            Assert.Equal(resource.Table.Filters.Select(filter => filter.Name), same.Table.Filters.Select(filter => filter.Name));
            Assert.Equal(resource.Table.DefaultSort, same.Table.DefaultSort);
            if (!resource.Entity.IsReadOnly)
            {
                // EF Core always sends a value, so a column with a database default has to be filled in there.
                Assert.Equal(
                    resource.Form.Fields.Select(field => (field.Name, field.Kind, field.IsRequired || (forEf && field.Property is { IsGenerated: true, IsNullable: false } value && value.Type != typeof(bool)))),
                    same.Form.Fields.Select(field => (field.Name, field.Kind, field.IsRequired)));
            }

            // Every list also runs, so the names and types fit the database.
            await engine.ListAsync(context, await engine.OpenAsync(context, resource.Name), new());
        }
    }

    [Fact]
    public async Task A_changed_file_is_never_overwritten()
    {
        var folder = Directory.CreateTempSubdirectory("kalvato-generate").FullName;
        try
        {
            var first = await GeneratedFiles.WriteAsync(folder, Files("one", "one", "one"), Token);
            Assert.Equal(3, first.Written.Count);

            await File.WriteAllTextAsync(Path.Combine(folder, "a.cs"), "mine", Token);
            await File.WriteAllTextAsync(Path.Combine(folder, "sub/b.cs"), "one\r\n", Token);
            File.Delete(Path.Combine(folder, "c.cs"));
            var second = await GeneratedFiles.WriteAsync(folder, Files("two", "two", "two"), Token);

            Assert.Equal(["sub/b.cs"], second.Written);
            Assert.Equal(["a.cs", "c.cs"], second.Kept);
            Assert.Equal("mine", await File.ReadAllTextAsync(Path.Combine(folder, "a.cs"), Token));
            Assert.False(File.Exists(Path.Combine(folder, "c.cs")));

            // A file that was there before the first run is not ours either.
            await File.WriteAllTextAsync(Path.Combine(folder, "d.cs"), "older", Token);
            Assert.Equal(["d.cs"], (await GeneratedFiles.WriteAsync(folder, new Dictionary<string, string> { ["d.cs"] = "new" }, Token)).Kept);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }

        static Dictionary<string, string> Files(string a, string b, string c) => new() { ["a.cs"] = a + "\n", ["sub/b.cs"] = b + "\n", ["c.cs"] = c + "\n" };
    }

    [Fact]
    public async Task The_command_writes_files_with_the_namespace_of_the_project()
    {
        var folder = Directory.CreateTempSubdirectory("kalvato-generate").FullName;
        try
        {
            await File.WriteAllTextAsync(Path.Combine(folder, "My-Shop.Web.csproj"), "<Project />", Token);
            var (output, error) = (new StringWriter(), new StringWriter());
            var code = await CommandLine.RunAsync(["generate", databases.Connection(DatabaseKind.PostgreSql), "--schema", "sales", "--output", Path.Combine(folder, "Back office")], output, error, Token);

            Assert.Equal("", error.ToString());
            Assert.Equal(0, code);
            Assert.Contains("namespace MyShop.Web.BackOffice;", await File.ReadAllTextAsync(Path.Combine(folder, "Back office", "OrderResource.cs"), Token), StringComparison.Ordinal);
            Assert.False(File.Exists(Path.Combine(folder, "Back office", "CustomerResource.cs")));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>Runs the lines that the command tells the developer to add.</summary>
    private static string Setup(string program)
    {
        var lines = program.ReplaceLineEndings("\n").Split('\n');
        var usings = lines.Where(line => line.StartsWith("  using ", StringComparison.Ordinal));
        var body = lines.SkipWhile(line => !line.Contains("var connection", StringComparison.Ordinal)).Skip(1).TakeWhile(line => !line.Contains("app.MapKalvato", StringComparison.Ordinal));
        return $$"""
            {{string.Join('\n', usings)}}
            using Microsoft.Data.SqlClient;
            using Microsoft.Data.Sqlite;
            using Microsoft.EntityFrameworkCore;
            using MySqlConnector;
            using Npgsql;
            using Oracle.ManagedDataAccess.Client;
            public sealed record Builder(IServiceCollection Services);
            public static class Setup
            {
                public static void Run(IServiceCollection services, string connection)
                {
                    var builder = new Builder(services);
                    {{string.Join('\n', body)}}
                }
            }
            """;
    }

    private static ServiceProvider Build(Assembly assembly, string connection)
    {
        var services = new ServiceCollection();
        assembly.GetType("Setup")!.GetMethod("Run")!.Invoke(null, [services, connection]);
        return services.BuildServiceProvider();
    }

    private static Assembly Compile(IEnumerable<string> files)
    {
        // The test program references everything that a web project with Kalvato has.
        _ = (typeof(KalvatoEntityFrameworkExtensions), typeof(Npgsql.EntityFrameworkCore.PostgreSQL.Infrastructure.NpgsqlDbContextOptionsBuilder),
            typeof(Microsoft.EntityFrameworkCore.ServerVersion), typeof(Microsoft.EntityFrameworkCore.OracleSQLCompatibility), typeof(Microsoft.EntityFrameworkCore.Infrastructure.SqliteDbContextOptionsBuilder));
        var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator).Select(path => MetadataReference.CreateFromFile(path));
        var compilation = CSharpCompilation.Create(
            "Generated" + Guid.NewGuid().ToString("N"),
            files.Append(ImplicitUsings).Select(text => CSharpSyntaxTree.ParseText(text)),
            references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable,
                // The .NET SDK turns these two off as well: a driver was built against an older patch version.
                specificDiagnosticOptions: [new("CS1701", ReportDiagnostic.Suppress), new("CS1702", ReportDiagnostic.Suppress)]));
        using var stream = new MemoryStream();
        var result = compilation.Emit(stream);

        // Hidden messages are about unused usings.
        Assert.Empty(result.Diagnostics.Where(diagnostic => diagnostic.Severity >= DiagnosticSeverity.Warning).Take(10));
        return Assembly.Load(stream.ToArray());
    }
}
