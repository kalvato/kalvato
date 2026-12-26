using System.Data.Common;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Kalvato.Engine;
using Kalvato.History;
using Kalvato.Languages;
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
        TypeInfoResolver = new DefaultJsonTypeInfoResolver { Modifiers = { Translate } },
    };

    /// <summary>Labels of the setup leave the server in the language of the user.</summary>
    private static void Translate(JsonTypeInfo type)
    {
        foreach (var property in type.Properties.Where(property => property.Get is not null && property.AttributeProvider?.IsDefined(typeof(TranslatedAttribute), true) == true))
        {
            var get = property.Get!;
            property.Get = item => get(item) is string text ? Text.Get(text) : null;
        }
    }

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
            account = request.Context.User.Identity?.IsAuthenticated == true ? request.Http.RequestServices.GetService<IPanelAccount>()?.Links(request.Http) : null,
            logo = PanelMetadata.OnSite(request.Http, request.Engine.Panel.Options.LogoUrl),
            darkLogo = PanelMetadata.OnSite(request.Http, request.Engine.Panel.Options.DarkLogoUrl),
            tenant = request.Tenant,
            tenantLabel = request.Engine.Panel.Tenants is { } tenants ? Text.Get(tenants.Label) : null,
            language = Text.Language.Code,
            languages = request.Engine.Panel.Options.Languages.Select(language => new { language.Code, language.Name }),
            hasOtherTenants = request.Tenant is not null && (await request.Engine.TenantsAsync(request.Context)).Count > 1,
            compact = request.Engine.Panel.Options.Compact,
            isLive = request.Engine.Panel.Options.LiveUpdates,
            menu = (await request.Engine.MenuAsync(request.Context)).Select(item => item with { Name = PanelMetadata.OnSite(request.Http, item.Name) }),
            userMenu = (await request.Engine.UserMenuAsync(request.Context)).Select(item => item with { Name = PanelMetadata.OnSite(request.Http, item.Name) }),
            groups = request.Engine.Panel.Options.MenuItems.Groups,
            pageGroups = request.Engine.Panel.Options.MenuItems.PageGroups,
            home = (await request.Engine.DashboardsAsync(request.Context)).Select(dashboard => dashboard.Name).FirstOrDefault(),
            hasBadges = request.Engine.Panel.Resources.Any(resource => resource.Badge is not null),
            keepsData = await KeepsDataAsync(request),
            hasAgents = await HasAgentsAsync(request, panel),
            hasQuestions = await QuestionApi.IsOnAsync(request),
            canAnnounce = await request.Engine.CanAnnounceAsync(request.Context),
            hasBanner = request.Engine.Panel.Options.Banner is not null,
            canShareViews = await request.Engine.CanShareViewsAsync(request.Context),
            resources = (await request.Engine.ResourcesAsync(request.Context)).Where(resource => resource.InMenu)
                .Select(resource => new { resource.Name, Label = Text.Get(resource.PluralLabel), resource.Icon, resource.Group }),
        });

        Map(api, "GET", "/tenants", panel, async request => await request.Engine.TenantsAsync(request.Context, request.Http.Request.Query["search"]));

        Map(api, "POST", "/markdown", panel, async request =>
            new { html = request.Http.RequestServices.GetRequiredService<Files.IHtmlCleaner>().FromMarkdown((await request.ReadAsync<MarkdownRequest>()).Text ?? "") });

        Map(api, "POST", "/search", panel, async request => await request.Engine.SearchAsync(request.Context, (await request.ReadAsync<OptionsRequest>()).Search));
        Map(api, "GET", "/commands", panel, async request => await request.Engine.CommandsAsync(request.Context));
        Map(api, "GET", "/badges", panel, async request => await request.Engine.BadgesAsync(request.Context));
        Map(api, "GET", "/dashboards/{name}", panel, async request => await request.Engine.DashboardAsync(request.Context, request.Route("name")));
        Map(api, "POST", "/dashboards/{name}/widgets/{widget}", panel, async request =>
            new { data = await request.Engine.WidgetAsync(request.Context, request.Route("name"), request.Route("widget"), await request.ReadAsync<PeriodRequest>()) });
        Map(api, "GET", "/pages/{name}", panel, async request =>
        {
            var (page, data) = await request.Engine.PageAsync(request.Context, request.Route("name"));
            return new { Title = Text.Get(page.Title), page.Component, data };
        });

        Map(api, "GET", "/inbox", panel, async request => await request.Engine.InboxAsync(request.Context));
        Map(api, "POST", "/inbox", panel, async request =>
        {
            var change = await request.ReadAsync<InboxRequest>();
            await request.Engine.ChangeInboxAsync(request.Context, change.Id, change.Remove);
            return await request.Engine.InboxAsync(request.Context);
        });

        Map(api, "POST", "/inbox/everyone", panel, async request =>
        {
            await request.Engine.AnnounceAsync(request.Context, await request.ReadAsync<AnnounceRequest>());
            return await request.Engine.InboxAsync(request.Context);
        });
        Map(api, "GET", "/banner", panel, async request => new { banner = await request.Engine.BannerAsync(request.Context) });

        const string settings = "/settings/{resource}";
        MapSettings(api, "GET", settings, panel, async (request, view) => await request.Engine.SettingsAsync(request.Context, view));
        MapSettings(api, "PUT", settings, panel, async (request, view) =>
        {
            await request.Engine.SaveSettingsAsync(request.Context, view, await request.ReadAsync<SaveRequest>());
            return new { };
        });
        MapSettings(api, "POST", settings + "/form", panel, async (request, view) => await request.Engine.FormAsync(request.Context, view, await request.ReadAsync<FormRequest>()));
        MapSettings(api, "POST", settings + "/form/options", panel, async (request, view) => await request.Engine.FieldOptionsAsync(request.Context, view, await request.ReadAsync<FormRequest>()));
        MapSettings(api, "POST", settings + "/uploads", panel, FileApi.UploadAsync);
        MapSettings(api, "GET", settings + "/records/{key}/files/{field}", panel, FileApi.DownloadAsync);

        Map(api, "GET", "/changes", panel, LiveApi.OpenAsync);

        Map(api, "GET", "/ask", panel, QuestionApi.OpenAsync);
        Map(api, "POST", "/ask", panel, QuestionApi.AskAsync);
        Map(api, "POST", "/ask/answer", panel, QuestionApi.AnswerAsync);
        Map(api, "GET", "/ask/fields/{resource}", panel, QuestionApi.FieldsAsync);
        Map(api, "GET", "/ask/saved", panel, QuestionApi.SavedAsync);
        Map(api, "POST", "/ask/saved", panel, QuestionApi.SaveAsync);
        Map(api, "DELETE", "/ask/saved/{id:guid}", panel, QuestionApi.RemoveAsync);

        Map(api, "GET", "/agents", panel, async request => new
        {
            address = AgentAddress(request, panel) ?? throw new KalvatoException(FailureReason.NotFound, "Agents cannot use this panel."),
            canMakeTokens = request.Http.RequestServices.GetService<IKalvatoUserSource>() is not null,
            longest = (int)request.Engine.Panel.Options.Storage.MaxTokenLifetime.TotalDays,
            tokens = await request.Engine.TokensAsync(request.Context),
        });
        Map(api, "GET", "/agents/calls", panel, async request => await request.Engine.AgentCallsAsync(request.Context, request.Query("before")));
        Map(api, "POST", "/agents/tokens", panel, async request => AgentAddress(request, panel) is not null && request.Http.RequestServices.GetService<IKalvatoUserSource>() is not null
            ? await request.Engine.CreateTokenAsync(request.Context, await request.ReadAsync<TokenRequest>())
            : throw new KalvatoException(FailureReason.NotFound, "Agents cannot use this panel."));
        Map(api, "DELETE", "/agents/tokens/{id:guid}", panel, async request =>
        {
            await request.Engine.RemoveTokenAsync(request.Context, Guid.Parse(request.Route("id")));
            return null;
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

        MapResource(api, "GET", "/history", panel, async (request, view) => await request.Engine.ListHistoryAsync(request.Context, view, new HistoryRequest(
            request.Query("before"),
            Enum.TryParse<HistoryKind>(request.Query("kind"), true, out var kind) ? kind : null,
            Enum.TryParse<Origin>(request.Query("origin"), true, out var origin) ? origin : null)));
        MapResource(api, "POST", "/history/{id}/restore", panel, async (request, view) =>
            await request.Engine.RestoreRemovedAsync(request.Context, view, request.Route("id")));

        // The same requests work on a resource and on the linked records of one record.
        foreach (var prefix in new[] { "/resources/{resource}", "/resources/{resource}/records/{parent}/relations/{relation}" })
        {
            MapView(api, "GET", prefix, panel, async (request, view) => await request.Engine.DescribeAsync(request.Context, view));
            MapView(api, "POST", prefix + "/list", panel, async (request, view) =>
                await request.Engine.ListAsync(request.Context, view, await request.ReadAsync<ListRequest>()));
            MapView(api, "GET", prefix + "/tabs", panel, async (request, view) => await request.Engine.TabsAsync(request.Context, view));
            MapView(api, "POST", prefix + "/order", panel, async (request, view) =>
            {
                await request.Engine.OrderAsync(request.Context, view, await request.ReadAsync<OrderRequest>());
                return new { };
            });
            MapView(api, "GET", prefix + "/records/{key}", panel, async (request, view) =>
                await request.Engine.GetAsync(request.Context, view, request.Route("key")));
            MapView(api, "GET", prefix + "/records/{key}/history", panel, async (request, view) =>
                await request.Engine.HistoryAsync(request.Context, view, request.Route("key"), request.Query("before")));
            MapView(api, "POST", prefix + "/records/{key}/history/{id}/restore", panel, async (request, view) =>
                await request.Engine.RestoreVersionAsync(request.Context, view, request.Route("key"), request.Route("id"), (await request.ReadAsync<RestoreRequest>()).Newest));
            MapView(api, "GET", prefix + "/records/{key}/comments", panel, async (request, view) =>
                await request.Engine.CommentsAsync(request.Context, view, request.Route("key"), request.Query("before")));
            MapView(api, "POST", prefix + "/records/{key}/comments", panel, async (request, view) =>
            {
                await request.Engine.AddCommentAsync(request.Context, view, request.Route("key"), await request.ReadAsync<CommentRequest>());
                return new { };
            });
            MapView(api, "PUT", prefix + "/records/{key}/comments/{id}", panel, async (request, view) =>
            {
                await request.Engine.ChangeCommentAsync(request.Context, view, request.Route("key"), request.Route("id"), await request.ReadAsync<CommentRequest>());
                return new { };
            });
            MapView(api, "DELETE", prefix + "/records/{key}/comments/{id}", panel, async (request, view) =>
            {
                await request.Engine.RemoveCommentAsync(request.Context, view, request.Route("key"), request.Route("id"));
                return null;
            });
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

    private static async Task<bool> HasAgentsAsync(PanelRequest request, string panel) => AgentAddress(request, panel) is not null && await KeepsDataAsync(request);

    /// <summary>The full address that an agent uses for this panel and tenant.</summary>
    private static string? AgentAddress(PanelRequest request, string panel)
    {
        var http = request.Http.Request;
        return request.Http.RequestServices.GetRequiredService<PanelRegistry>().AgentPaths.TryGetValue(panel, out var path)
            ? $"{http.Scheme}://{http.Host.ToUriComponent()}{http.PathBase.ToUriComponent()}{path}{(request.Tenant is { } tenant ? "/~" + Uri.EscapeDataString(tenant.Key) : "")}" : null;
    }

    /// <summary>A panel without its own tables still works. It only has no saved views, no inbox and no history.</summary>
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
            request.Http.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("Kalvato").LogWarning(error, "Saved views, the inbox and the history are off.");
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
        : throw new KalvatoException(FailureReason.Forbidden, Text.Get("You do not belong to any {name} yet.", ("name", Text.Inside(engine.Panel.Tenants!.Label))));

    private static void MapResource(RouteGroupBuilder api, string method, string pattern, string panel, ViewHandler handler) =>
        MapView(api, method, "/resources/{resource}" + pattern, panel, handler);

    private static void MapView(RouteGroupBuilder api, string method, string pattern, string panel, ViewHandler handler) => Map(api, method, pattern, panel, async request =>
        await handler(request, await request.Engine.OpenAsync(request.Context, request.Route("resource"), request.OptionalRoute("parent"), request.OptionalRoute("relation"))));

    private static void MapSettings(RouteGroupBuilder api, string method, string pattern, string panel, ViewHandler handler) => Map(api, method, pattern, panel, async request =>
        await handler(request, await request.Engine.OpenSettingsAsync(request.Context, request.Route("resource"))));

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
            var registry = http.RequestServices.GetRequiredService<PanelRegistry>();
            Text.Language = PanelMetadata.Language(http, registry.Options(panel));
            var engine = await registry.GetAsync(panel, http.RequestAborted);
            var context = new KalvatoContext(http.User, http.RequestServices, http.RequestAborted);
            var tenant = engine.HasTenants ? await EnterAsync(http, engine, context) : null;
            var result = await handler(new PanelRequest(http, engine, context) { Tenant = tenant });

            // The language belongs to this method, so the labels are written before it ends.
            return result as IResult ?? (result is null ? Results.NoContent() : Results.Bytes(JsonSerializer.SerializeToUtf8Bytes(result, Json), "application/json; charset=utf-8"));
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
                title: Text.Get(error.Message),
                extensions: new Dictionary<string, object?> { ["errors"] = error.Errors?.ToDictionary(item => item.Key, item => item.Value.Select(text => Text.Get(text))), ["details"] = error.Details });
        }
        catch (Exception error) when (http.RequestAborted.IsCancellationRequested && error is OperationCanceledException or DbException)
        {
            // The browser left the page, so nobody reads this answer and nothing is wrong.
            return Results.StatusCode(StatusCodes.Status499ClientClosedRequest);
        }
        catch (Exception error) when (error is JsonException or BadHttpRequestException)
        {
            return Results.Problem(statusCode: StatusCodes.Status400BadRequest, title: Text.Get("The request could not be read."));
        }
    });

    private sealed record InboxRequest(Guid? Id, bool Remove);

    private sealed record RestoreRequest(string? Newest);

    private sealed record MarkdownRequest(string? Text);

    private sealed record OptionsRequest(string? Search, IReadOnlyList<string>? Keys);
}

/// <summary>One request to the API of a panel.</summary>
internal sealed record PanelRequest(HttpContext Http, PanelEngine Engine, KalvatoContext Context)
{
    /// <summary>The tenant in the address, after the check that the user belongs to it.</summary>
    public TenantResult? Tenant { get; init; }

    public string Route(string name) => OptionalRoute(name) ?? throw new BadHttpRequestException(name);

    public string? Query(string name) => Http.Request.Query[name];

    public string? OptionalRoute(string name) => Http.GetRouteValue(name)?.ToString();

    public async Task<T> ReadAsync<T>() =>
        await Http.Request.ReadFromJsonAsync<T>(PanelApi.Json, Http.RequestAborted) ?? throw new JsonException();
}
