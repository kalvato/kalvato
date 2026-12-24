using Kalvato.AspNetCore;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>Registers Kalvato services.</summary>
public static class KalvatoServiceCollectionExtensions
{
    /// <summary>Adds the services that the Kalvato panel needs.</summary>
    /// <param name="services">The service collection of the host app.</param>
    public static IServiceCollection AddKalvato(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddAuthorization();
        services.TryAddSingleton<PanelRegistry>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, PanelAccessStartupCheck>());
        return services;
    }
}
