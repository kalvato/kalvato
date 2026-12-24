using System.Security.Claims;

namespace Kalvato;

/// <summary>Which way a request came in.</summary>
public enum Origin
{
    /// <summary>A person using the panel.</summary>
    Panel,

    /// <summary>An agent using the Model Context Protocol.</summary>
    Agent,

    /// <summary>A plain-language question.</summary>
    Question,

    /// <summary>The host app, or a background job.</summary>
    System,
}

/// <summary>Checks the policies of the host app.</summary>
public interface IPolicyEvaluator
{
    /// <summary>Returns true when the user meets the policy.</summary>
    Task<bool> IsAllowedAsync(ClaimsPrincipal user, string policy);
}

/// <summary>Who is asking, from where, and with which services. Every rule receives one.</summary>
/// <param name="user">The signed-in user of the host app.</param>
/// <param name="services">Services of the current scope.</param>
/// <param name="cancellationToken">Ends when the request ends.</param>
public sealed class KalvatoContext(ClaimsPrincipal user, IServiceProvider services, CancellationToken cancellationToken = default)
{
    private readonly Dictionary<object, bool> _decisions = [];

    /// <summary>The signed-in user of the host app.</summary>
    public ClaimsPrincipal User { get; } = user;

    /// <summary>Services of the current scope.</summary>
    public IServiceProvider Services { get; } = services;

    /// <summary>Ends when the request ends.</summary>
    public CancellationToken CancellationToken { get; } = cancellationToken;

    /// <summary>Which way the request came in.</summary>
    public Origin Origin { get; init; }

    /// <summary>True when nothing may be changed, whatever the rules of a resource say.</summary>
    public bool ReadOnly { get; init; }

    /// <summary>The identifier of the user, or null when nobody is signed in.</summary>
    public string? UserId =>
        User.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? User.FindFirst("sub")?.Value ?? User.Identity?.Name;

    /// <summary>A name to show for the user.</summary>
    public string? UserName => User.Identity?.Name ?? User.FindFirst("name")?.Value ?? User.FindFirst(ClaimTypes.Email)?.Value ?? UserId;

    /// <summary>The name of the person who uses the panel as this user, or null when the user is there in person.</summary>
    public string? Actor => Kalvato.Actor.NameOf(User);

    /// <summary>The name for the history. It names both people when one acts as the other.</summary>
    internal string? RecordedName => Actor is { } actor ? Languages.Text.Get("{actor} as {name}", ("actor", actor), ("name", UserName)) : UserName;

    /// <summary>The tenant that the user works in, as text.</summary>
    public string? TenantKey { get; internal set; }

    /// <summary>The same user in another scope, for work that goes on after the request.</summary>
    internal KalvatoContext In(IServiceProvider scope, CancellationToken stop) => new(User, scope, stop) { Origin = Origin, ReadOnly = ReadOnly, TenantKey = TenantKey };

    /// <summary>Returns a service of the host app.</summary>
    /// <typeparam name="T">The service type.</typeparam>
    public T Get<T>() where T : notnull =>
        (T?)Services.GetService(typeof(T)) ?? throw new KalvatoConfigurationException($"The service {typeof(T).Name} is not registered.");

    /// <summary>Checks a policy of the host app.</summary>
    /// <param name="policy">The policy name.</param>
    public Task<bool> IsAllowedAsync(string policy) => DecideAsync(policy, () => new(Get<IPolicyEvaluator>().IsAllowedAsync(User, policy)));

    /// <summary>Runs a check once for each request.</summary>
    internal async Task<bool> DecideAsync(object key, Func<ValueTask<bool>> check)
    {
        if (!_decisions.TryGetValue(key, out var allowed))
        {
            _decisions[key] = allowed = await check();
        }

        return allowed;
    }
}
