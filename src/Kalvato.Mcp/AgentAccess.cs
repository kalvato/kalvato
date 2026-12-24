using System.Security.Claims;
using Kalvato.AspNetCore;
using Kalvato.Engine;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;

namespace Kalvato.Mcp;

/// <summary>Marks the addresses for agents.</summary>
internal sealed record AgentMetadata(string Panel);

/// <summary>What the check at the door found out about a request.</summary>
/// <param name="Token">The name of the personal token, or null for a token of the host app.</param>
/// <param name="ReadOnly">True when the token may only read.</param>
internal sealed record AgentCaller(string? Token, bool ReadOnly);

/// <summary>Finds out for whom an agent works, and applies the access rule of the panel to that user.</summary>
internal static class AgentAccess
{
    public static async Task<bool> EnterAsync(HttpContext http, string panel)
    {
        http.Response.Headers.CacheControl = "no-store";

        // Browsers do not send this header by themselves, so another site cannot use the cookies of a visitor here.
        var header = http.Request.Headers.Authorization.ToString();
        if (header.Length == 0)
        {
            return await RefuseAsync(http, StatusCodes.Status401Unauthorized, "Send a personal token of this panel in the Authorization header, as in \"Bearer kvt_...\".");
        }

        var engine = await http.RequestServices.GetRequiredService<PanelRegistry>().GetAsync(panel, http.RequestAborted);
        var secret = header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? header[7..].Trim() : "";
        AgentCaller caller;
        ClaimsPrincipal? user;
        if (secret.StartsWith(PanelEngine.TokenPrefix, StringComparison.Ordinal))
        {
            var token = await engine.UseTokenAsync(http.RequestServices, secret, PanelMetadata.Tenant(http), http.RequestAborted);
            user = token is null || http.RequestServices.GetService<IKalvatoUserSource>() is not { } users ? null : await users.FindAsync(token.UserId, http.RequestAborted);
            caller = new(token?.Name, token?.CanWrite != true);
        }
        else
        {
            var scheme = http.RequestServices.GetRequiredService<IOptions<KalvatoMcpOptions>>().Value.AuthenticationScheme;
            user = scheme is null ? http.User : (await http.AuthenticateAsync(scheme)).Principal;
            caller = new(null, false);
        }

        if (user?.Identity?.IsAuthenticated != true)
        {
            return await RefuseAsync(http, StatusCodes.Status401Unauthorized, "This token does not work. It may have expired or been removed.");
        }

        http.User = user;
        if (!await IsAllowedAsync(http, panel) || (caller.Token is null && http.RequestServices.GetService<IPanelAccount>()?.Check(http) is not null))
        {
            return await RefuseAsync(http, StatusCodes.Status403Forbidden, "This user may not open the panel.");
        }

        http.Items[typeof(AgentCaller)] = caller;
        return true;
    }

    /// <summary>Applies the rules of the panel itself, and those that were added to the address for agents.</summary>
    private static async Task<bool> IsAllowedAsync(HttpContext http, string panel)
    {
        var pages = http.RequestServices.GetRequiredService<EndpointDataSource>().Endpoints
            .Where(endpoint => endpoint.Metadata.GetMetadata<PanelMetadata>()?.Panel.Equals(panel, StringComparison.OrdinalIgnoreCase) == true).ToList();
        if (pages.Count == 0 || (pages.Exists(page => !PanelAccess.HasRule(page.Metadata)) && !http.RequestServices.GetRequiredService<IHostEnvironment>().IsDevelopment()))
        {
            http.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("Kalvato")
                .LogCritical("Agents cannot use the panel '{Panel}', because it is not mapped or has no access rule.", panel);
            return false;
        }

        var rules = pages.Where(page => page.Metadata.GetMetadata<IAllowAnonymous>() is null).Append(http.GetEndpoint()!).ToList();
        var data = rules.SelectMany(page => page.Metadata.GetOrderedMetadata<IAuthorizeData>()).Distinct().ToList();
        var policies = rules.SelectMany(page => page.Metadata.GetOrderedMetadata<AuthorizationPolicy>()).Distinct().ToList();
        var policy = await AuthorizationPolicy.CombineAsync(http.RequestServices.GetRequiredService<IAuthorizationPolicyProvider>(), data, policies);
        return policy is null || (await http.RequestServices.GetRequiredService<IAuthorizationService>().AuthorizeAsync(http.User, http, policy)).Succeeded;
    }

    private static async Task<bool> RefuseAsync(HttpContext http, int status, string title)
    {
        if (status == StatusCodes.Status401Unauthorized)
        {
            http.Response.Headers[HeaderNames.WWWAuthenticate] = "Bearer";
        }

        await Results.Problem(statusCode: status, title: title).ExecuteAsync(http);
        return false;
    }
}
