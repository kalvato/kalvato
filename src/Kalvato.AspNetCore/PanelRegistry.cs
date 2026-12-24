using System.Collections.Concurrent;
using System.Security.Claims;
using Kalvato.Engine;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Kalvato.AspNetCore;

/// <summary>Builds each panel once, and remembers where panels were mapped so that their access rules can be checked.</summary>
internal sealed class PanelRegistry(IEnumerable<PanelBuilder> panels, IServiceScopeFactory scopes) : IDisposable
{
    public const string DefaultName = "default";

    private readonly Dictionary<string, PanelBuilder> _options = panels.GroupBy(panel => panel.Name, StringComparer.OrdinalIgnoreCase)
        .ToDictionary(group => group.Key, group => group.Last(), StringComparer.OrdinalIgnoreCase);

    private readonly ConcurrentDictionary<string, PanelEngine> _engines = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _building = new(1, 1);

    public ConcurrentBag<IEndpointRouteBuilder> RouteBuilders { get; } = [];

    public IEnumerable<string> Names => _options.Keys;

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
internal sealed class PanelNotifier(PanelRegistry registry, IServiceScopeFactory scopes) : IKalvatoNotifier
{
    public async Task SendAsync(string userId, Notification notification, string panel = PanelRegistry.DefaultName, CancellationToken cancellationToken = default)
    {
        if (!registry.Contains(panel))
        {
            throw new KalvatoConfigurationException($"There is no panel called '{panel}'.");
        }

        var engine = await registry.GetAsync(panel, cancellationToken);
        await using var scope = scopes.CreateAsyncScope();
        await engine.NotifyAsync(scope.ServiceProvider, userId, notification, cancellationToken);
    }
}

/// <summary>Marks every endpoint that belongs to a panel.</summary>
internal sealed record PanelMetadata(string Path)
{
    /// <summary>The tenant in the address of a request.</summary>
    public static string? Tenant(HttpContext http) => http.GetRouteValue("tenant")?.ToString();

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
