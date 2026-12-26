using System.Xml;
using System.Xml.Linq;
using Kalvato.Resources;
using Microsoft.Extensions.DependencyInjection;

namespace Kalvato.Cli;

/// <summary>Turns a database into C# files that belong to the developer.</summary>
internal static class GenerateCommand
{
    public static async Task RunAsync(Arguments arguments, TextWriter output, CancellationToken cancellationToken)
    {
        var forEf = arguments.Get("for")?.ToLowerInvariant() switch
        {
            null or "sql" => false,
            "ef" => true,
            var other => throw new CommandException($"--for must be sql or ef, not '{other}'."),
        };
        var folder = Path.GetFullPath(arguments.Get("output") ?? "Admin");
        var space = arguments.Get("namespace") ?? FindNamespace(folder);
        var context = arguments.Get("context") ?? "AppDbContext";
        if (!space.Split('.').All(IsName) || !IsName(context))
        {
            throw new CommandException("--namespace and --context must be names that C# accepts.");
        }

        var database = Database.From(arguments);
        if (database.IsMongo)
        {
            throw new CommandException("generate works with SQL databases. For MongoDB, use serve to look at the data, and AddMongoDB in your app: it reads the fields from the documents.");
        }

        await database.CheckAsync(cancellationToken);
        var generator = await ReadAsync(database, new(space, forEf ? context : null, database.Kind), cancellationToken);
        var result = await GeneratedFiles.WriteAsync(folder, generator.Files(), cancellationToken);

        await output.WriteLineAsync($"{result.Written.Count} files written to {folder}, {result.Same} already up to date.");
        if (result.Kept.Count > 0)
        {
            await output.WriteLineAsync("These files were kept, because you changed or deleted them:");
            foreach (var file in result.Kept)
            {
                await output.WriteLineAsync("  " + file);
            }
        }

        if (generator.Skipped.Count > 0)
        {
            await output.WriteLineAsync("These columns have a type that EF Core cannot map by itself, so they were left out:");
            foreach (var column in generator.Skipped)
            {
                await output.WriteLineAsync("  " + column);
            }
        }

        await output.WriteLineAsync(generator.Program());
    }

    internal static async Task<Generator> ReadAsync(Database database, GeneratorOptions options, CancellationToken cancellationToken)
    {
        await using var services = new ServiceCollection().BuildServiceProvider();
        var panel = await Panel.BuildAsync(database.AddTo(new PanelBuilder("generate"), readOnly: false).AddAllTables(), services, cancellationToken);
        return panel.Resources.Count > 0
            ? new Generator(panel, options)
            : throw new CommandException($"{database.Name} has no tables that this user can read.");
    }

    private static bool IsName(string text) => text.Length > 0 && !char.IsDigit(text[0]) && text.All(letter => char.IsLetterOrDigit(letter) || letter == '_') && !Generator.IsKeyword(text);

    /// <summary>Follows the project above the folder, the same way an editor does for a new file.</summary>
    private static string FindNamespace(string folder)
    {
        for (var parent = new DirectoryInfo(folder); parent is not null; parent = parent.Parent)
        {
            if (parent.Exists && parent.EnumerateFiles("*.csproj").FirstOrDefault() is { } project)
            {
                var parts = Path.GetRelativePath(parent.FullName, folder).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Where(part => part != ".");
                return string.Join('.', parts.Select(Names.Pascal).Prepend(RootNamespace(project)));
            }
        }

        return Names.Pascal(Path.GetFileName(folder));
    }

    private static string RootNamespace(FileInfo project)
    {
        try
        {
            if (XDocument.Load(project.FullName).Descendants().FirstOrDefault(element => element.Name.LocalName == "RootNamespace")?.Value.Trim() is { Length: > 0 } name && !name.Contains('$', StringComparison.Ordinal))
            {
                return name;
            }
        }
        catch (XmlException)
        {
            // The name of the file is good enough.
        }

        return string.Join('.', Path.GetFileNameWithoutExtension(project.Name).Split('.').Select(part => IsName(part) ? part : Names.Pascal(part)));
    }
}
