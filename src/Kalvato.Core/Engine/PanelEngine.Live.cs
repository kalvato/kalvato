using System.Runtime.CompilerServices;
using Kalvato.History;

namespace Kalvato.Engine;

public sealed partial class PanelEngine
{
    private LiveFeed? _live;

    private LiveFeed Live => _live ?? Interlocked.CompareExchange(ref _live, new LiveFeed(Panel, Store), null) ?? _live;

    /// <summary>
    /// Returns the names of resources whose records changed, as they change. It only names resources that the user may open.
    /// An empty list means that nothing happened for a while.
    /// </summary>
    /// <param name="context">Who is asking.</param>
    /// <param name="scopes">Gives the reading of the history services of its own.</param>
    /// <param name="quiet">How long nothing may happen before an empty list is returned.</param>
    /// <param name="stop">Ends the waiting.</param>
    internal async IAsyncEnumerable<IReadOnlyList<string>> WatchAsync(KalvatoContext context, InScope scopes, TimeSpan quiet, [EnumeratorCancellation] CancellationToken stop = default)
    {
        var names = (await ResourcesAsync(context)).ToLookup(resource => HistoryRow.NameOf(resource.Entity), resource => resource.Name);
        using var listener = Live.Listen(scopes);
        while (true)
        {
            var changes = await listener.NextAsync(quiet, stop);
            var changed = changes.Where(change => IsFor(context, change)).SelectMany(change => names[change.Entity]).Distinct().ToList();
            if (changed.Count > 0 || changes.Count == 0)
            {
                yield return changed;
            }
        }
    }

    /// <summary>A tenant does not hear about the work of another one in the same panel. The host app and other panels do not name the tenant.</summary>
    private bool IsFor(KalvatoContext context, LiveChange change) =>
        !HasTenants || change.Tenant is null || change.Panel != Panel.Name || change.Tenant == context.TenantKey;
}
