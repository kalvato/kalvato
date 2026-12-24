using System.Security.Claims;
using Kalvato.Engine;
using Kalvato.History;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Kalvato.Testing;

/// <summary>
/// Uses a panel the way one user would, without a browser. Every call has services of its own, as a request has, and goes through
/// the same rules as the panel. What the user may not do throws a <see cref="KalvatoException"/>.
/// </summary>
/// <example>
/// <code>
/// var panel = new PanelTest(app.Services, PanelTest.User("7", "Sales"));
/// var orders = panel.Resource("orders");
/// var key = await orders.CreateAsync(new { Number = "SO-1", Customer = 3 });
/// </code>
/// </example>
public sealed class PanelTest
{
    private readonly IServiceProvider _services;

    /// <summary>Opens a panel of your app.</summary>
    /// <param name="services">The services of your app, for example <c>app.Services</c> or <c>factory.Services</c>.</param>
    /// <param name="user">Who uses the panel. Null for somebody who did not sign in.</param>
    /// <param name="panel">The name of the panel, when the app has more than one.</param>
    /// <param name="tenant">The key of the tenant to work in, for a panel with tenants.</param>
    public PanelTest(IServiceProvider services, ClaimsPrincipal? user = null, string panel = "default", string? tenant = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        (_services, Principal, Panel, Tenant) = (services, user ?? new ClaimsPrincipal(new ClaimsIdentity()), panel, tenant);
    }

    /// <summary>The user of these calls.</summary>
    public ClaimsPrincipal Principal { get; }

    /// <summary>The name of the panel.</summary>
    public string Panel { get; }

    /// <summary>The key of the tenant.</summary>
    public string? Tenant { get; }

    /// <summary>Creates a signed-in user.</summary>
    /// <param name="id">The id, which is also the name.</param>
    /// <param name="roles">The roles.</param>
    public static ClaimsPrincipal User(string id, params string[] roles)
    {
        ArgumentNullException.ThrowIfNull(roles);
        return new(new ClaimsIdentity([new(ClaimTypes.NameIdentifier, id), new(ClaimTypes.Name, id), .. roles.Select(role => new Claim(ClaimTypes.Role, role))], "test"));
    }

    /// <summary>The same panel for another user.</summary>
    public PanelTest As(ClaimsPrincipal? user) => new(_services, user, Panel, Tenant);

    /// <summary>The same panel and user in another tenant.</summary>
    public PanelTest In(string tenant) => new(_services, Principal, Panel, tenant);

    /// <summary>Returns a resource by its name in the address, for example "orders".</summary>
    public ResourceTest Resource(string name) => new(this, name, null, null);

    /// <summary>The names of the resources that this user can open.</summary>
    public Task<IReadOnlyList<string>> ResourcesAsync(CancellationToken cancellationToken = default) => RunAsync<IReadOnlyList<string>>(
        async (engine, context) => [.. (await engine.ResourcesAsync(context)).Select(resource => resource.Name)], cancellationToken);

    /// <summary>Loads the data of a widget.</summary>
    /// <typeparam name="T">What the widget returns, for example <see cref="NumberResult"/> or <see cref="ChartResult"/>.</typeparam>
    /// <param name="dashboard">The name of the dashboard.</param>
    /// <param name="widget">The name of the widget.</param>
    /// <param name="period">The time that the user picked.</param>
    /// <param name="cancellationToken">Stops the work.</param>
    public Task<T> WidgetAsync<T>(string dashboard, string widget, PeriodRequest? period = null, CancellationToken cancellationToken = default) =>
        RunAsync(async (engine, context) => (T)(await engine.WidgetAsync(context, dashboard, widget, period ?? new()))!, cancellationToken);

    /// <summary>Runs anything else that the engine of the panel can do.</summary>
    /// <typeparam name="T">What comes back.</typeparam>
    /// <param name="work">The work. The context belongs to this one call.</param>
    /// <param name="cancellationToken">Stops the work.</param>
    public async Task<T> RunAsync<T>(Func<PanelEngine, KalvatoContext, Task<T>> work, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(work);
        var source = _services.GetService<IPanelSource>() ?? throw new KalvatoConfigurationException("This app has no panel. Call builder.Services.AddKalvato() first.");
        await using var scope = _services.CreateAsyncScope();

        // Code of the app that asks for the current user, such as a filter of its DbContext, gets this one.
        if (scope.ServiceProvider.GetService<IHttpContextAccessor>() is { } accessor)
        {
            accessor.HttpContext = new DefaultHttpContext { User = Principal, RequestServices = scope.ServiceProvider, RequestAborted = cancellationToken };
        }

        var engine = await source.FindAsync(Panel, cancellationToken);
        var context = new KalvatoContext(Principal, scope.ServiceProvider, cancellationToken);
        if (engine.HasTenants)
        {
            await engine.EnterAsync(context, Tenant ?? throw new KalvatoConfigurationException("This panel has tenants. Pass the key of one to PanelTest."));
        }

        return await work(engine, context);
    }
}
