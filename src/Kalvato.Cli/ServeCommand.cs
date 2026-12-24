using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Kalvato.Cli;

/// <summary>Opens a panel without a project.</summary>
internal static class ServeCommand
{
    private const int DefaultPort = 5252;

    public static async Task RunAsync(Arguments arguments, TextWriter output, CancellationToken cancellationToken)
    {
        var database = Database.From(arguments);
        var canWrite = arguments.Has("write");
        var port = FindPort(arguments.Get("port"));
        await database.CheckAsync(cancellationToken);

        await using var app = Create(database, canWrite, port);
        await app.StartAsync(cancellationToken);
        var address = $"http://localhost:{port.ToString(CultureInfo.InvariantCulture)}/admin";
        await output.WriteLineAsync($"""

            {database.Name} is open at {address}
            {(canWrite ? "Changes are saved to the database." : "Read-only. Add --write to allow changes.")}
            Only this computer can open it. Press Ctrl+C to stop.
            """);
        if (!arguments.Has("no-open") && !Console.IsOutputRedirected)
        {
            Open(address);
        }

        await app.WaitForShutdownAsync(cancellationToken);
    }

    /// <summary>Builds the app without reading settings files or variables of the folder it runs in.</summary>
    internal static WebApplication Create(Database database, bool canWrite, int port)
    {
        var builder = WebApplication.CreateEmptyBuilder(new() { ApplicationName = "Kalvato", ContentRootPath = AppContext.BaseDirectory });
        builder.WebHost.UseKestrel(options =>
        {
            options.AddServerHeader = false;
            options.ListenLocalhost(port);
        });
        builder.Logging.AddSimpleConsole(options => options.SingleLine = true).SetMinimumLevel(LogLevel.Warning);
        builder.Services.AddRouting();

        // A page on the internet must not reach the panel through a name that points to this computer.
        builder.Services.AddHostFiltering(options => options.AllowedHosts = ["localhost", "127.0.0.1", "[::1]"]);
        builder.Services.AddKalvato(panel =>
        {
            panel.BrandName = database.Name;

            // Looking at a database must not add tables to it.
            panel.Storage.Enabled = false;
            database.AddTo(panel, readOnly: !canWrite).AddAllTables();
        });

        // Exports can hold private data. They go to a folder that only this user can open, and it is removed at the end.
        var files = Directory.CreateTempSubdirectory("kalvato-").FullName;
        builder.Services.AddSingleton<Files.IFileStore>(new Files.LocalFileStore(files));
        builder.Services.AddDataProtection().UseEphemeralDataProtectionProvider();

        var app = builder.Build();
        app.Lifetime.ApplicationStopped.Register(() => Remove(files));
        app.UseHostFiltering();
        app.MapGet("/", () => Results.Redirect("/admin"));
        app.MapKalvato("/admin").AllowAnonymous();
        return app;
    }

    private static void Remove(string folder)
    {
        try
        {
            Directory.Delete(folder, recursive: true);
        }
        catch (Exception problem) when (problem is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"This folder could not be removed: {folder}");
        }
    }

    private static int FindPort(string? text)
    {
        if (text is not null)
        {
            return int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var port) && port is > 0 and < 65536
                ? IsFree(port) ? port : throw new CommandException($"Another program uses port {port}.")
                : throw new CommandException($"'{text}' is not a port number.");
        }

        var found = Enumerable.Range(DefaultPort, 50).FirstOrDefault(IsFree);
        return found > 0 ? found : throw new CommandException("No free port was found. Choose one with --port.");
    }

    private static bool IsFree(int port)
    {
        foreach (var address in new[] { IPAddress.Loopback, IPAddress.IPv6Loopback })
        {
            if (address == IPAddress.IPv6Loopback && !Socket.OSSupportsIPv6)
            {
                continue;
            }

            try
            {
                using var listener = new TcpListener(address, port);
                listener.Start();
            }
            catch (SocketException)
            {
                return false;
            }
        }

        return true;
    }

    private static void Open(string address)
    {
        try
        {
            Process.Start(new ProcessStartInfo(address) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception problem) when (problem is Win32Exception or PlatformNotSupportedException or FileNotFoundException)
        {
            // There is no browser here. The address is already on the screen.
        }
    }
}
