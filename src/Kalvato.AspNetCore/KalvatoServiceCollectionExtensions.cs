using Kalvato;
using Kalvato.AspNetCore;
using Kalvato.Files;
using Kalvato.History;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>Registers Kalvato services.</summary>
public static class KalvatoServiceCollectionExtensions
{
    /// <summary>Adds the first panel.</summary>
    /// <param name="services">The service collection of the host app.</param>
    /// <param name="configure">Sets up the data and resources of the panel.</param>
    public static IServiceCollection AddKalvato(this IServiceCollection services, Action<PanelBuilder>? configure = null) =>
        services.AddKalvatoPanel(PanelRegistry.DefaultName, configure);

    /// <summary>Adds another panel, for example one for customers. Pass the same name to MapKalvato.</summary>
    /// <param name="services">The service collection of the host app.</param>
    /// <param name="name">The name of the panel.</param>
    /// <param name="configure">Sets up the data and resources of the panel.</param>
    public static IServiceCollection AddKalvatoPanel(this IServiceCollection services, string name, Action<PanelBuilder>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        var options = new PanelBuilder(name);
        configure?.Invoke(options);
        services.AddSingleton(options);

        services.AddAuthorization();
        services.AddHttpContextAccessor();
        services.TryAddSingleton<PanelRegistry>();
        services.TryAddSingleton<IPanelSource>(provider => provider.GetRequiredService<PanelRegistry>());
        services.TryAddSingleton<IKalvatoNotifier, PanelNotifier>();
        services.TryAddSingleton<IKalvatoSettings, PanelNotifier>();
        services.TryAddSingleton<Kalvato.Engine.InScope>(provider => async work =>
        {
            await using var scope = provider.CreateAsyncScope();
            await work(scope.ServiceProvider);
        });
        services.TryAddSingleton<JobRunner>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, JobRunner>(provider => provider.GetRequiredService<JobRunner>()));
        services.TryAddScoped<IPolicyEvaluator, PolicyEvaluator>();
        services.AddDataProtection();
        services.TryAddSingleton<IUploadSigner, UploadSigner>();
        services.TryAddSingleton<IHtmlCleaner, HtmlCleaner>();
        services.TryAddSingleton<IFileStore>(provider =>
            new LocalFileStore(Path.Combine(provider.GetRequiredService<IHostEnvironment>().ContentRootPath, "kalvato-files")));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, PanelStartupCheck>());
        return services;
    }
}
