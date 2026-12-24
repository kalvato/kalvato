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
}
