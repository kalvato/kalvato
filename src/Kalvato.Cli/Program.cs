using System.Reflection;

var version = Assembly.GetExecutingAssembly()
    .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "unknown";

switch (args)
{
    case ["--version"]:
        Console.WriteLine(version);
        return 0;
    case [] or ["--help"] or ["-h"]:
        Console.WriteLine($"""
            Kalvato {version}

            Usage: dotnet kalvato [--version] [--help]

            Commands are not available yet.
            """);
        return 0;
    default:
        Console.Error.WriteLine($"Unknown argument '{args[0]}'. Run 'dotnet kalvato --help'.");
        return 1;
}
