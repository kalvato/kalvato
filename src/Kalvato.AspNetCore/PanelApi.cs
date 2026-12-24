using System.Text.Json;
using System.Text.Json.Serialization;
using Kalvato.Engine;
using Kalvato.Resources;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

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
            resources = (await request.Engine.ResourcesAsync(request.Context)).Where(resource => resource.InMenu)
                .Select(resource => new { resource.Name, Label = resource.PluralLabel, resource.Icon, resource.Group }),
        });

        Map(api, "POST", "/markdown", panel, async request =>
            new { html = request.Http.RequestServices.GetRequiredService<Files.IHtmlCleaner>().FromMarkdown((await request.ReadAsync<MarkdownRequest>()).Text ?? "") });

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
            var result = await handler(new PanelRequest(http, engine, new KalvatoContext(http.User, http.RequestServices, http.RequestAborted)));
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

    private sealed record MarkdownRequest(string? Text);

    private sealed record OptionsRequest(string? Search, IReadOnlyList<string>? Keys);
}

/// <summary>One request to the API of a panel.</summary>
internal sealed record PanelRequest(HttpContext Http, PanelEngine Engine, KalvatoContext Context)
{
    public string Route(string name) => OptionalRoute(name) ?? throw new BadHttpRequestException(name);

    public string? OptionalRoute(string name) => Http.GetRouteValue(name)?.ToString();

    public async Task<T> ReadAsync<T>() =>
        await Http.Request.ReadFromJsonAsync<T>(PanelApi.Json, Http.RequestAborted) ?? throw new JsonException();
}
