using System.Text.Json;
using System.Text.Json.Serialization;
using Kalvato.Engine;
using Kalvato.Resources;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Kalvato.AspNetCore;

/// <summary>The requests that the user interface sends. Every one of them goes through the engine.</summary>
internal static class PanelApi
{
    private const string Header = "X-Kalvato";

    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false) },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        MaxDepth = 32,
    };

    private delegate Task<object?> Handler(PanelRequest request);

    private delegate Task<object?> ViewHandler(PanelRequest request, ResourceView view);

    public static void Map(RouteGroupBuilder api, string panel)
    {
        Map(api, "GET", "/meta", panel, async request => new
        {
            name = request.Engine.Panel.Options.BrandName,
            version = KalvatoVersion.Current,
            status = "Connected",
            user = request.Context.UserName,
            logo = request.Engine.Panel.Options.LogoUrl,
            darkLogo = request.Engine.Panel.Options.DarkLogoUrl,
            tenant = request.Tenant,
            tenantLabel = request.Engine.Panel.Tenants?.Label,
            hasOtherTenants = request.Tenant is not null && (await request.Engine.TenantsAsync(request.Context)).Count > 1,
            compact = request.Engine.Panel.Options.Compact,
            menu = await request.Engine.MenuAsync(request.Context),
            userMenu = await request.Engine.UserMenuAsync(request.Context),
            groups = request.Engine.Panel.Options.MenuItems.Groups,
            pageGroups = request.Engine.Panel.Options.MenuItems.PageGroups,
            home = (await request.Engine.DashboardsAsync(request.Context)).Select(dashboard => dashboard.Name).FirstOrDefault(),
            hasBadges = request.Engine.Panel.Resources.Any(resource => resource.Badge is not null),
            keepsData = await KeepsDataAsync(request),
            canShareViews = await request.Engine.CanShareViewsAsync(request.Context),
            resources = (await request.Engine.ResourcesAsync(request.Context)).Where(resource => resource.InMenu)
                .Select(resource => new { resource.Name, Label = resource.PluralLabel, resource.Icon, resource.Group }),
        });

        Map(api, "GET", "/tenants", panel, async request => await request.Engine.TenantsAsync(request.Context, request.Http.Request.Query["search"]));

        Map(api, "POST", "/markdown", panel, async request =>
            new { html = request.Http.RequestServices.GetRequiredService<Files.IHtmlCleaner>().FromMarkdown((await request.ReadAsync<MarkdownRequest>()).Text ?? "") });

        Map(api, "GET", "/badges", panel, async request => await request.Engine.BadgesAsync(request.Context));
        Map(api, "GET", "/dashboards/{name}", panel, async request => await request.Engine.DashboardAsync(request.Context, request.Route("name")));
        Map(api, "POST", "/dashboards/{name}/widgets/{widget}", panel, async request =>
            new { data = await request.Engine.WidgetAsync(request.Context, request.Route("name"), request.Route("widget"), await request.ReadAsync<PeriodRequest>()) });
        Map(api, "GET", "/pages/{name}", panel, async request =>
        {
            var (page, data) = await request.Engine.PageAsync(request.Context, request.Route("name"));
            return new { page.Title, page.Component, data };
        });

        Map(api, "GET", "/inbox", panel, async request => await request.Engine.InboxAsync(request.Context));
        Map(api, "POST", "/inbox", panel, async request =>
        {
            var change = await request.ReadAsync<InboxRequest>();
            await request.Engine.ChangeInboxAsync(request.Context, change.Id, change.Remove);
            return await request.Engine.InboxAsync(request.Context);
        });

        Map(api, "GET", "/jobs/{id:guid}", panel, TransferApi.JobAsync);
        Map(api, "DELETE", "/jobs/{id:guid}", panel, TransferApi.StopAsync);
        Map(api, "GET", "/jobs/{id:guid}/file", panel, TransferApi.FileAsync);

        MapResource(api, "GET", "/views", panel, async (request, view) => await request.Engine.ViewsAsync(request.Context, view.Resource));
        MapResource(api, "POST", "/views", panel, async (request, view) =>
            await request.Engine.SaveViewAsync(request.Context, view.Resource, await request.ReadAsync<SaveViewRequest>()));
        MapResource(api, "DELETE", "/views/{id:guid}", panel, async (request, _) =>
        {
            await request.Engine.RemoveViewAsync(request.Context, Guid.Parse(request.Route("id")));
            return null;
        });

        // The same requests work on a resource and on the linked records of one record.
        foreach (var prefix in new[] { "/resources/{resource}", "/resources/{resource}/records/{parent}/relations/{relation}" })
        {
            MapView(api, "GET", prefix, panel, async (request, view) => await request.Engine.DescribeAsync(request.Context, view));
            MapView(api, "POST", prefix + "/list", panel, async (request, view) =>
                await request.Engine.ListAsync(request.Context, view, await request.ReadAsync<ListRequest>()));
            MapView(api, "GET", prefix + "/records/{key}", panel, async (request, view) =>
                await request.Engine.GetAsync(request.Context, view, request.Route("key")));
            MapView(api, "POST", prefix + "/form", panel, async (request, view) =>
                await request.Engine.FormAsync(request.Context, view, await request.ReadAsync<FormRequest>()));
            MapView(api, "POST", prefix + "/form/options", panel, async (request, view) =>
                await request.Engine.FieldOptionsAsync(request.Context, view, await request.ReadAsync<FormRequest>()));
            MapView(api, "POST", prefix + "/uploads", panel, FileApi.UploadAsync);
            MapView(api, "GET", prefix + "/records/{key}/files/{field}", panel, FileApi.DownloadAsync);
            MapView(api, "POST", prefix + "/records", panel, async (request, view) =>
                new { key = await request.Engine.SaveAsync(request.Context, view, null, await request.ReadAsync<SaveRequest>()) });
            MapView(api, "PUT", prefix + "/records/{key}", panel, async (request, view) =>
                new { key = await request.Engine.SaveAsync(request.Context, view, request.Route("key"), await request.ReadAsync<SaveRequest>()) });
            foreach (var ability in new[] { Ability.Delete, Ability.Restore, Ability.ForceDelete })
            {
                MapView(api, "POST", $"{prefix}/{JsonNamingPolicy.CamelCase.ConvertName(ability.ToString())}", panel, async (request, view) =>
                    await request.Engine.ChangeAsync(request.Context, view, ability, await request.ReadAsync<BulkRequest>()));
            }

            MapView(api, "POST", prefix + "/export", panel, TransferApi.ExportAsync);
            MapView(api, "POST", prefix + "/import/plan", panel, TransferApi.PlanAsync);
            MapView(api, "POST", prefix + "/import", panel, TransferApi.ImportAsync);
            MapView(api, "POST", prefix + "/actions/{action}", panel, async (request, view) =>
                await request.Engine.RunActionAsync(request.Context, view, request.Route("action"), await request.ReadAsync<BulkRequest>()));
            MapView(api, "POST", prefix + "/attach", panel, async (request, view) =>
                await request.Engine.LinkAsync(request.Context, view, (await request.ReadAsync<BulkRequest>()).Keys ?? [], link: true));
            MapView(api, "POST", prefix + "/detach", panel, async (request, view) =>
                await request.Engine.LinkAsync(request.Context, view, (await request.ReadAsync<BulkRequest>()).Keys ?? [], link: false));
            MapView(api, "POST", prefix + "/attach/options", panel, async (request, view) =>
                await request.Engine.AttachOptionsAsync(request.Context, view, (await request.ReadAsync<OptionsRequest>()).Search));
            MapView(api, "POST", prefix + "/options/{navigation}", panel, async (request, view) =>
            {
                var body = await request.ReadAsync<OptionsRequest>();
                var filter = view.Resource.Table.Filters.Find(filter => filter.Navigation?.Name == request.Route("navigation"));
                return filter is null
                    ? throw new KalvatoException(FailureReason.NotFound, "There is nothing to pick from here.")
                    : await request.Engine.OptionsAsync(request.Context, view.Resource, filter.Navigation!, body.Search, body.Keys);
            });
        }

        api.Map("/{**rest}", () => Results.Problem(statusCode: StatusCodes.Status404NotFound));
    }

    /// <summary>A panel without its own tables still works. It only has no saved views and no inbox.</summary>
    private static async Task<bool> KeepsDataAsync(PanelRequest request)
    {
        if (!request.Engine.KeepsData(request.Context))
        {
            return false;
        }

        try
        {
            await request.Engine.PrepareStorageAsync(request.Context);
            return true;
        }
        catch (KalvatoConfigurationException error)
        {
            request.Http.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("Kalvato").LogWarning(error, "Saved views and the inbox are off.");
            return false;
        }
    }

    /// <summary>The tenant whose panel opens when the address does not name one.</summary>
    public static async Task<string?> FirstTenantAsync(HttpContext http, string panel)
    {
        var engine = await http.RequestServices.GetRequiredService<PanelRegistry>().GetAsync(panel, http.RequestAborted);
        return (await engine.TenantsAsync(new KalvatoContext(http.User, http.RequestServices, http.RequestAborted))).FirstOrDefault()?.Key;
    }

    /// <summary>Checks on every request that the user still belongs to the tenant in the address.</summary>
    private static async Task<TenantResult> EnterAsync(HttpContext http, PanelEngine engine, KalvatoContext context) =>
        PanelMetadata.Tenant(http) is { } key ? await engine.EnterAsync(context, key)
        : throw new KalvatoException(FailureReason.Forbidden, $"You do not belong to any {engine.Panel.Tenants!.Label.ToLowerInvariant()} yet.");

    private static void MapResource(RouteGroupBuilder api, string method, string pattern, string panel, ViewHandler handler) =>
        MapView(api, method, "/resources/{resource}" + pattern, panel, handler);

    private static void MapView(RouteGroupBuilder api, string method, string pattern, string panel, ViewHandler handler) => Map(api, method, pattern, panel, async request =>
        await handler(request, await request.Engine.OpenAsync(request.Context, request.Route("resource"), request.OptionalRoute("parent"), request.OptionalRoute("relation"))));

    private static void Map(RouteGroupBuilder api, string method, string pattern, string panel, Handler handler) => api.MapMethods(pattern, [method], async (HttpContext http) =>
    {
        http.Response.Headers.CacheControl = "no-store";
        http.Response.Headers.XContentTypeOptions = "nosniff";

        // Another site cannot send this header with the user's cookies, because the browser asks for permission first.
        if (!HttpMethods.IsGet(method) && !http.Request.Headers.ContainsKey(Header))
        {
            return Results.Problem(statusCode: StatusCodes.Status400BadRequest, title: $"The {Header} header is missing.");
        }

        try
        {
            var engine = await http.RequestServices.GetRequiredService<PanelRegistry>().GetAsync(panel, http.RequestAborted);
            var context = new KalvatoContext(http.User, http.RequestServices, http.RequestAborted);
            var tenant = engine.HasTenants ? await EnterAsync(http, engine, context) : null;
            var result = await handler(new PanelRequest(http, engine, context) { Tenant = tenant });
            return result as IResult ?? (result is null ? Results.NoContent() : Results.Json(result, Json));
        }
        catch (KalvatoException error)
        {
            return Results.Problem(
                statusCode: error.Reason switch
                {
                    FailureReason.Forbidden => StatusCodes.Status403Forbidden,
                    FailureReason.NotFound => StatusCodes.Status404NotFound,
                    FailureReason.Conflict => StatusCodes.Status409Conflict,
                    _ => error.Errors is null ? StatusCodes.Status400BadRequest : StatusCodes.Status422UnprocessableEntity,
                },
                title: error.Message,
                extensions: new Dictionary<string, object?> { ["errors"] = error.Errors, ["details"] = error.Details });
        }
        catch (Exception error) when (error is JsonException or BadHttpRequestException)
        {
            return Results.Problem(statusCode: StatusCodes.Status400BadRequest, title: "The request could not be read.");
        }
    });

    private sealed record InboxRequest(Guid? Id, bool Remove);

    private sealed record MarkdownRequest(string? Text);

    private sealed record OptionsRequest(string? Search, IReadOnlyList<string>? Keys);
}

/// <summary>One request to the API of a panel.</summary>
internal sealed record PanelRequest(HttpContext Http, PanelEngine Engine, KalvatoContext Context)
{
    /// <summary>The tenant in the address, after the check that the user belongs to it.</summary>
    public TenantResult? Tenant { get; init; }

    public string Route(string name) => OptionalRoute(name) ?? throw new BadHttpRequestException(name);

    public string? OptionalRoute(string name) => Http.GetRouteValue(name)?.ToString();

    public async Task<T> ReadAsync<T>() =>
        await Http.Request.ReadFromJsonAsync<T>(PanelApi.Json, Http.RequestAborted) ?? throw new JsonException();
}
