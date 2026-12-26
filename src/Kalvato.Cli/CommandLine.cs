using System.Data.Common;
using System.Reflection;

namespace Kalvato.Cli;

/// <summary>A mistake in the command. The message is all the user needs.</summary>
internal sealed class CommandException(string message) : Exception(message);

/// <summary>Finds the command and runs it.</summary>
internal static class CommandLine
{
    private const string Help = """

        Usage: dotnet kalvato <command> [connection string] [options]

        Commands:
          serve      Opens a panel on a database.
          generate   Writes C# resource files for the same database.

        Databases:
          PostgreSQL, SQL Server, MySQL, MariaDB, Oracle, SQLite and MongoDB.

        Connection:
          Set KALVATO_CONNECTION, or name another variable with --env. You can also pass the
          connection string as the first argument, but your shell keeps that in its history.

          --env <name>            The environment variable that holds the connection string.
          --provider <name>       postgres, sqlserver, mysql, oracle or sqlite. Only needed when it is not clear.
          --schema <name>         Reads only this schema. Can be repeated.

        Options of serve:
          --write                 Allows changes. Without it the panel is read-only.
          --port <number>         The port on localhost. The default is 5252, or the next free one.
          --no-open               Does not open the browser.

        Options of generate:
          --for <sql|ef>          Uses SQL directly (default), or EF Core with a DbContext.
          --output <folder>       Where the files go. The default is Admin.
          --namespace <name>      The namespace. By default it follows from the folder.
          --context <name>        The name of the DbContext. The default is AppDbContext.

          --version, --help
        """;

    public static string Version { get; } = typeof(CommandLine).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "unknown";

    public static async Task<int> RunAsync(string[] args, TextWriter output, TextWriter error, CancellationToken cancellationToken = default)
    {
        try
        {
            switch (args)
            {
                case ["--version"]:
                    await output.WriteLineAsync(Version);
                    return 0;
                case [] or ["--help" or "-h" or "help"] or [_, "--help" or "-h"]:
                    await output.WriteLineAsync($"Kalvato {Version}\n{Help}");
                    return 0;
                case ["serve", ..]:
                    await ServeCommand.RunAsync(new Arguments(args[1..], ["env", "provider", "schema", "port"], ["write", "no-open"]), output, cancellationToken);
                    return 0;
                case ["generate", ..]:
                    await GenerateCommand.RunAsync(new Arguments(args[1..], ["env", "provider", "schema", "for", "output", "namespace", "context"], []), output, cancellationToken);
                    return 0;
                default:
                    throw new CommandException($"There is no command '{args[0]}'. Run 'dotnet kalvato --help'.");
            }
        }
        catch (Exception problem) when (problem is CommandException or KalvatoConfigurationException)
        {
            await error.WriteLineAsync(problem.Message);
            return 1;
        }
        catch (DbException problem)
        {
            await error.WriteLineAsync($"The database refused: {problem.Message}");
            return 1;
        }
    }
}

/// <summary>The words after the command.</summary>
internal sealed class Arguments
{
    private readonly List<(string Name, string Value)> _options = [];

    public Arguments(string[] args, string[] options, string[] switches)
    {
        for (var index = 0; index < args.Length; index++)
        {
            var text = args[index];
            if (!text.StartsWith("--", StringComparison.Ordinal))
            {
                Connection = Connection is null ? text : throw new CommandException("There is more than one connection string. Put quotes around it.");
                continue;
            }

            var equals = text.IndexOf('=', StringComparison.Ordinal);
            var name = equals < 0 ? text[2..] : text[2..equals];
            if (switches.Contains(name) && equals < 0)
            {
                _options.Add((name, ""));
            }
            else if (!options.Contains(name))
            {
                throw new CommandException($"There is no option '--{name}' here. Run 'dotnet kalvato --help'.");
            }
            else if (equals < 0 && ++index == args.Length)
            {
                throw new CommandException($"--{name} needs a value.");
            }
            else
            {
                _options.Add((name, equals < 0 ? args[index] : text[(equals + 1)..]));
            }
        }
    }

    public string? Connection { get; }

    public bool Has(string name) => _options.Exists(option => option.Name == name);

    public string? Get(string name) => _options.FindLast(option => option.Name == name).Value;

    public IEnumerable<string> All(string name) => _options.Where(option => option.Name == name).Select(option => option.Value);
}
