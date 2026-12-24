using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Kalvato.AspNetCore;

/// <summary>Keeps a panel closed until the host app has said who may open it.</summary>
internal static class PanelAccess
{
    public static string Message(string path) =>
        $"The Kalvato panel at '{path}' has no access rule, so it stays closed outside the Development environment. " +
        "Add .RequireAuthorization(\"YourPolicy\") after MapKalvato, or .AllowAnonymous() if the panel is meant to be public. " +
        "A fallback policy does not count, because it is easy to change without thinking of the panel.";

    public static bool HasRule(EndpointMetadataCollection metadata) =>
        metadata.GetMetadata<IAllowAnonymous>() is not null
        || metadata.GetMetadata<IAuthorizeData>() is not null
        || metadata.GetMetadata<AuthorizationPolicy>() is not null;

    /// <summary>
    /// Checks every request as well. The startup check cannot see panels that are mapped inside UseEndpoints,
    /// because those are created after hosted services start.
    /// </summary>
    public static async ValueTask<object?> Guard(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        var metadata = http.GetEndpoint()!.Metadata;
        if (HasRule(metadata) || http.RequestServices.GetRequiredService<IHostEnvironment>().IsDevelopment())
        {
            return metadata.GetMetadata<IAllowAnonymous>() is null && http.RequestServices.GetService<IPanelAccount>()?.Check(http) is { } answer ? answer : await next(context);
        }

        http.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("Kalvato")
            .LogCritical("{Message}", Message(metadata.GetRequiredMetadata<PanelMetadata>().Path));
        return Results.Problem(statusCode: StatusCodes.Status403Forbidden, title: "This panel is closed.");
    }
}

/// <summary>Stops the app from starting when a panel is set up wrongly or has no access rule.</summary>
internal sealed class PanelStartupCheck(PanelRegistry registry, IHostEnvironment environment, ILogger<PanelStartupCheck> logger) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        CheckAccess();
        foreach (var name in registry.Names)
        {
            try
            {
                await registry.GetAsync(name, cancellationToken);
            }
            catch (Exception error) when (error is not KalvatoConfigurationException and not OperationCanceledException)
            {
                // The database may start later than the app. The panel tries again on the next request.
                logger.LogWarning(error, "The panel '{Panel}' could not read its database yet.", name);
            }
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    private void CheckAccess()
    {
        if (environment.IsDevelopment())
        {
            return;
        }

        var open = registry.RouteBuilders.Distinct()
            .SelectMany(builder => builder.DataSources)
            .SelectMany(source => source.Endpoints)
            .Where(endpoint => endpoint.Metadata.GetMetadata<PanelMetadata>() is not null && !PanelAccess.HasRule(endpoint.Metadata))
            .Select(endpoint => endpoint.Metadata.GetRequiredMetadata<PanelMetadata>().Path)
            .FirstOrDefault();

        if (open is not null)
        {
            throw new KalvatoConfigurationException(PanelAccess.Message(open));
        }
    }
}
