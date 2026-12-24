using Kalvato;
using Kalvato.AspNetCore;
using Kalvato.Mcp;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using ModelContextProtocol.AspNetCore;

namespace Microsoft.Extensions.DependencyInjection
{
    /// <summary>Registers access for agents.</summary>
    public static class KalvatoMcpServiceCollectionExtensions
    {
        /// <summary>Lets agents use panels through the Model Context Protocol. Call MapKalvatoMcp on the app as well.</summary>
        /// <param name="services">The service collection of the host app.</param>
        /// <param name="configure">Changes the settings.</param>
        public static IServiceCollection AddKalvatoMcp(this IServiceCollection services, Action<KalvatoMcpOptions>? configure = null)
        {
            ArgumentNullException.ThrowIfNull(services);
            if (configure is not null)
            {
                services.Configure(configure);
            }

            services.AddOptions<KalvatoMcpOptions>();
            services.AddAuthorization();
            services.AddHttpContextAccessor();
            services.TryAddSingleton<AgentTools>();
            services.AddMcpServer().WithHttpTransport();
            services.TryAddEnumerable(ServiceDescriptor.Singleton<IPostConfigureOptions<HttpServerTransportOptions>, AgentServerSetup>());
            return services;
        }
    }
}

namespace Microsoft.AspNetCore.Builder
{
    /// <summary>Maps the address for agents.</summary>
    public static class KalvatoMcpEndpointRouteBuilderExtensions
    {
        /// <summary>
        /// Opens a panel to agents under the given path. An agent acts as a real user: it needs a personal token from the panel, or a token of the host app.
        /// The access rule of the panel holds here too. In a panel with tenants, the tenant follows the path, as in "/admin/mcp/~5".
        /// </summary>
        /// <param name="endpoints">The route builder of the host app.</param>
        /// <param name="path">The address for agents.</param>
        /// <param name="panel">The name of the panel, when the app has more than one.</param>
        public static IEndpointConventionBuilder MapKalvatoMcp(this IEndpointRouteBuilder endpoints, string path = "/admin/mcp", string panel = PanelRegistry.DefaultName)
        {
            ArgumentNullException.ThrowIfNull(endpoints);
            ArgumentException.ThrowIfNullOrWhiteSpace(path);
            path = "/" + path.Trim('/');
            if (path == "/" || path.AsSpan().IndexOfAny("{}*?#") >= 0)
            {
                throw new ArgumentException("Agents need a fixed path below the site root, for example \"/admin/mcp\".", nameof(path));
            }

            if (endpoints.ServiceProvider.GetService<AgentTools>() is null)
            {
                throw new KalvatoConfigurationException("Call builder.Services.AddKalvatoMcp() before app.MapKalvatoMcp().");
            }

            var registry = endpoints.ServiceProvider.GetService<PanelRegistry>();
            if (registry?.Contains(panel) != true)
            {
                throw new KalvatoConfigurationException($"There is no panel called '{panel}'. Call AddKalvato or AddKalvatoPanel first.");
            }

            var options = registry.Options(panel);
            if (!options.Storage.Enabled)
            {
                throw new KalvatoConfigurationException($"Agents need the storage of the panel '{panel}', because every call is recorded. Set Storage.Enabled to true.");
            }

            registry.AgentPaths[panel] = path;
            var mapped = endpoints.MapMcp(options.TenantOptions is null ? path : path + "/~{tenant}");
            mapped.Add(endpoint =>
            {
                // The guard below decides who gets in. A fallback policy of the host app knows nothing about personal tokens.
                endpoint.Metadata.Add(new AgentMetadata(panel));
                endpoint.Metadata.Add(new AllowAnonymousAttribute());
                if (endpoint.RequestDelegate is { } next)
                {
                    endpoint.RequestDelegate = async http =>
                    {
                        if (await AgentAccess.EnterAsync(http, panel))
                        {
                            await next(http);
                        }
                    };
                }
            });
            return mapped;
        }
    }
}
