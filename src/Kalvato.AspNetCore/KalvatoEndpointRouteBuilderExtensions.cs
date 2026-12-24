using Kalvato;
using Kalvato.AspNetCore;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Microsoft.AspNetCore.Builder;

/// <summary>Maps Kalvato panels.</summary>
public static class KalvatoEndpointRouteBuilderExtensions
{
    /// <summary>
    /// Serves a panel under the given path. Outside the Development environment the panel needs an access rule:
    /// call RequireAuthorization or AllowAnonymous on the returned builder. The rule covers the page, its files and its API.
    /// </summary>
    /// <param name="endpoints">The route builder of the host app.</param>
    /// <param name="path">Where the panel opens, for example "/admin".</param>
    public static IEndpointConventionBuilder MapKalvato(this IEndpointRouteBuilder endpoints, string path = "/admin")
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        path = "/" + path.Trim('/');
        if (path == "/" || path.AsSpan().IndexOfAny("{}*?#") >= 0)
        {
            throw new ArgumentException("The panel needs a fixed path below the site root, for example \"/admin\".", nameof(path));
        }

        var registry = endpoints.ServiceProvider.GetService<PanelRegistry>()
            ?? throw new InvalidOperationException("Call builder.Services.AddKalvato() before app.MapKalvato().");
        registry.RouteBuilders.Add(endpoints);

        var panel = endpoints.MapGroup(path)
            .WithMetadata(new PanelMetadata(path))
            .ExcludeFromDescription();
        panel.AddEndpointFilter(PanelAccess.Guard);

        var api = panel.MapGroup("/api");
        api.MapGet("/meta", (HttpContext context) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            return Results.Json(new { name = "Kalvato", version = KalvatoVersion.Current, status = "Connected" });
        });
        api.Map("/{**rest}", () => Results.Problem(statusCode: StatusCodes.Status404NotFound));

        panel.MapGet("/assets/{**file}", (HttpContext context, string file) => EmbeddedUi.GetAsset(context, file));
        panel.MapGet("/{**page}", (HttpContext context) => EmbeddedUi.GetPage(context, path));

        return panel;
    }
}
