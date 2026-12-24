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
    /// <param name="panel">The name of the panel, when the app has more than one.</param>
    public static IEndpointConventionBuilder MapKalvato(this IEndpointRouteBuilder endpoints, string path = "/admin", string panel = PanelRegistry.DefaultName)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        path = "/" + path.Trim('/');
        if (path == "/" || path.AsSpan().IndexOfAny("{}*?#") >= 0)
        {
            throw new ArgumentException("The panel needs a fixed path below the site root, for example \"/admin\".", nameof(path));
        }

        var registry = endpoints.ServiceProvider.GetService<PanelRegistry>()
            ?? throw new KalvatoConfigurationException("Call builder.Services.AddKalvato() before app.MapKalvato().");
        if (!registry.Contains(panel))
        {
            throw new KalvatoConfigurationException($"There is no panel called '{panel}'. Call builder.Services.AddKalvatoPanel(\"{panel}\", ...) first.");
        }

        registry.RouteBuilders.Add(endpoints);

        var group = endpoints.MapGroup(path).WithMetadata(new PanelMetadata(path, panel)).ExcludeFromDescription();
        group.AddEndpointFilter(PanelAccess.Guard);
        var options = registry.Options(panel);
        Map(group, panel, options);
        if (options.TenantOptions is not null)
        {
            // The tenant is part of the address, so two tabs can show two tenants and a link always opens the right one.
            Map(group.MapGroup("/~{tenant}"), panel, options);
        }

        return group;
    }

    private static void Map(RouteGroupBuilder group, string panel, PanelBuilder options)
    {
        PanelApi.Map(group.MapGroup("/api"), panel);
        group.MapGet("/assets/{**file}", (HttpContext context, string file) => EmbeddedUi.GetAsset(context, file));
        group.MapGet("/icons/{name}.svg", (HttpContext context, string name) => EmbeddedUi.GetIcon(context, name));
        group.MapGet("/scripts/{index:int}-{tag}.js", (HttpContext context, int index, string tag) => EmbeddedUi.GetScript(context, options, index, tag));
        group.MapGet("/{**page}", async (HttpContext context, string? page) =>
            options.TenantOptions is not null && PanelMetadata.Tenant(context) is null && await PanelApi.FirstTenantAsync(context, panel) is { } tenant
                ? Results.LocalRedirect($"~{PanelMetadata.Address(context)}~{Uri.EscapeDataString(tenant)}/{Uri.EscapeDataString(page ?? "").Replace("%2F", "/", StringComparison.Ordinal)}{context.Request.QueryString}")
                : EmbeddedUi.GetPage(context, options));
    }
}
