using Kalvato.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Kalvato;

/// <summary>Connects a panel to EF Core.</summary>
public static class KalvatoEntityFrameworkExtensions
{
    /// <summary>
    /// Uses a DbContext of the host app. Reads and writes go through it, so your query filters, interceptors and value converters keep working.
    /// </summary>
    /// <typeparam name="TContext">A context registered with AddDbContext or AddDbContextFactory.</typeparam>
    /// <param name="panel">The panel.</param>
    public static PanelBuilder AddEntityFramework<TContext>(this PanelBuilder panel) where TContext : DbContext
    {
        ArgumentNullException.ThrowIfNull(panel);
        panel.Providers.Add(new EfDataProvider<TContext>());
        return panel;
    }

    /// <summary>
    /// Also records what your own code changes with SaveChanges, for records that the panel shows. SQL statements, ExecuteUpdate and ExecuteDelete are not recorded.
    /// </summary>
    /// <example><c>services.AddDbContext&lt;ShopDb>((services, options) => options.UseNpgsql(connection).UseKalvatoHistory(services))</c></example>
    /// <param name="options">The options of the context.</param>
    /// <param name="services">The services that AddDbContext passes on.</param>
    /// <param name="panel">The panel whose rules decide what is recorded.</param>
    public static DbContextOptionsBuilder UseKalvatoHistory(this DbContextOptionsBuilder options, IServiceProvider services, string panel = "default")
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(services);
        return options.AddInterceptors(new HistoryInterceptor(services, panel));
    }
}
