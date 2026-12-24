using System.Collections.Concurrent;
using System.Security.Claims;
using Kalvato.Engine;
using Kalvato.History;
using Kalvato.Languages;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Kalvato.AspNetCore;

/// <summary>Builds each panel once, and remembers where panels were mapped so that their access rules can be checked.</summary>
internal sealed class PanelRegistry(IEnumerable<PanelBuilder> panels, IServiceScopeFactory scopes, IHttpContextAccessor http) : IPanelSource, IDisposable
{
    public const string DefaultName = "default";

    private readonly Dictionary<string, PanelBuilder> _options = panels.GroupBy(panel => panel.Name, StringComparer.OrdinalIgnoreCase)
        .ToDictionary(group => group.Key, group => group.Last(), StringComparer.OrdinalIgnoreCase);

    private readonly ConcurrentDictionary<string, PanelEngine> _engines = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _building = new(1, 1);

    public ConcurrentBag<IEndpointRouteBuilder> RouteBuilders { get; } = [];

    /// <summary>Where agents reach a panel, by panel name.</summary>
    public ConcurrentDictionary<string, string> AgentPaths { get; } = new(StringComparer.OrdinalIgnoreCase);

    public IEnumerable<string> Names => _options.Keys;

    public ClaimsPrincipal? User => http.HttpContext?.User;

    public ValueTask<PanelEngine> FindAsync(string panel, CancellationToken cancellationToken) =>
        Contains(panel) ? GetAsync(panel, cancellationToken) : throw new KalvatoConfigurationException($"There is no panel called '{panel}'.");

    public PanelBuilder Options(string name) => _options[name];

    public bool Contains(string name) => _options.ContainsKey(name);

    /// <summary>Returns the engine of a panel. A failure is not remembered, so a database that comes up later works.</summary>
    public async ValueTask<PanelEngine> GetAsync(string name, CancellationToken cancellationToken)
    {
        if (_engines.TryGetValue(name, out var engine))
        {
            return engine;
        }

        await _building.WaitAsync(cancellationToken);
        try
        {
            if (!_engines.TryGetValue(name, out engine))
            {
                await using var scope = scopes.CreateAsyncScope();
                _engines[name] = engine = new PanelEngine(await Panel.BuildAsync(_options[name], scope.ServiceProvider, cancellationToken));
            }

            return engine;
        }
        finally
        {
            _building.Release();
        }
    }

    public void Dispose() => _building.Dispose();
}

/// <summary>Sends messages from the code of the host app, for example from a background job.</summary>
internal sealed class PanelNotifier(PanelRegistry registry, IServiceScopeFactory scopes) : IKalvatoNotifier, IKalvatoSettings
{
    public Task SendAsync(string userId, Notification notification, string panel = PanelRegistry.DefaultName, CancellationToken cancellationToken = default) =>
        RunAsync(panel, async (engine, services) =>
        {
            await engine.NotifyAsync(services, userId, notification, cancellationToken);
            return true;
        }, cancellationToken);

    public Task SendToEveryoneAsync(Notification notification, string panel = PanelRegistry.DefaultName, CancellationToken cancellationToken = default) =>
        RunAsync(panel, async (engine, services) =>
        {
            await engine.NotifyEveryoneAsync(services, notification, cancellationToken);
            return true;
        }, cancellationToken);

    public Task<T> GetAsync<T>(string? tenant = null, string panel = PanelRegistry.DefaultName, CancellationToken cancellationToken = default) where T : class, new() =>
        RunAsync(panel, (engine, services) => engine.ReadSettingsAsync<T>(services, tenant, cancellationToken), cancellationToken);

    private async Task<T> RunAsync<T>(string panel, Func<PanelEngine, IServiceProvider, Task<T>> work, CancellationToken cancellationToken)
    {
        if (!registry.Contains(panel))
        {
            throw new KalvatoConfigurationException($"There is no panel called '{panel}'.");
        }

        var engine = await registry.GetAsync(panel, cancellationToken);
        await using var scope = scopes.CreateAsyncScope();
        return await work(engine, scope.ServiceProvider);
    }
}

/// <summary>Marks every endpoint that belongs to a panel.</summary>
internal sealed record PanelMetadata(string Path, string Panel)
{
    public const string LanguageCookie = "kalvato-language";

    /// <summary>A path of the site, such as "/logo.svg", also works when the app runs in a folder of the site.</summary>
    [return: System.Diagnostics.CodeAnalysis.NotNullIfNotNull(nameof(address))]
    public static string? OnSite(HttpContext http, string? address) =>
        address is ['/', ..] and not ['/', '/', ..] ? http.Request.PathBase.ToUriComponent() + address : address;

    /// <summary>The tenant in the address of a request.</summary>
    public static string? Tenant(HttpContext http) => http.GetRouteValue("tenant")?.ToString();

    /// <summary>The language that the person picked, then the one of the browser. A language that the panel does not have is skipped.</summary>
    public static PanelLanguage Language(HttpContext http, PanelBuilder options)
    {
        if (options.Languages.Count == 1)
        {
            return options.Languages[0];
        }

        var wanted = new List<string?> { http.Request.Cookies[LanguageCookie], options.DefaultLanguage };
        if (options.DefaultLanguage is null)
        {
            wanted.AddRange(http.Request.GetTypedHeaders().AcceptLanguage.OrderByDescending(item => item.Quality ?? 1).Select(item => item.Value.Value));
        }

        return wanted.OfType<string>().Select(code =>
                options.Languages.Find(language => language.Code.Equals(code, StringComparison.OrdinalIgnoreCase))
                ?? options.Languages.Find(language => language.Code.Split('-')[0].Equals(code.Split('-')[0], StringComparison.OrdinalIgnoreCase)))
            .OfType<PanelLanguage>().FirstOrDefault() ?? options.Languages[0];
    }

    /// <summary>The address of the panel below the path base, with the tenant and a slash at the end.</summary>
    public static string Address(HttpContext http)
    {
        var path = http.GetEndpoint()?.Metadata.GetMetadata<PanelMetadata>()?.Path;
        return Tenant(http) is { } tenant ? $"{path}/~{Uri.EscapeDataString(tenant)}/" : path + "/";
    }
}

/// <summary>Checks policies with the authorization service of the host app.</summary>
internal sealed class PolicyEvaluator(IAuthorizationService authorization) : IPolicyEvaluator
{
    public async Task<bool> IsAllowedAsync(ClaimsPrincipal user, string policy) => (await authorization.AuthorizeAsync(user, null, policy)).Succeeded;
}
