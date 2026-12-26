using System.Data.Common;
using System.Diagnostics;
using System.Threading.Channels;
using Kalvato.Data;
using Kalvato.Storage;

namespace Kalvato.Engine;

/// <summary>Runs work with services of its own, apart from any request.</summary>
internal delegate Task InScope(Func<IServiceProvider, Task> work);

/// <summary>Something in a table changed. It says which table, and never what the change was.</summary>
internal readonly record struct LiveChange(string Entity, string? Panel, string? Tenant);

/// <summary>
/// Tells open pages that data changed. A change made on this server arrives at once. Changes from other servers and from the code of the
/// host app are read from the history, and only while somebody is watching.
/// </summary>
internal sealed class LiveFeed(Panel panel, PanelStore store)
{
    internal static readonly TimeSpan Interval = TimeSpan.FromSeconds(1.5);

    // An entry gets its number before its transaction ends, so a lower number can appear after a higher one.
    private static readonly TimeSpan Overlap = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan AfterFailure = TimeSpan.FromSeconds(15);

    private readonly object _lock = new();
    private readonly HashSet<Listener> _listeners = [];
    private readonly Channel<bool> _wake = Signal();
    private CancellationTokenSource? _reading;

    /// <summary>Reads the history now, because this server has just added something to it.</summary>
    public void Wake() => _wake.Writer.TryWrite(true);

    /// <summary>Passes on a change that is not in the history.</summary>
    public void Publish(LiveChange change)
    {
        lock (_lock)
        {
            foreach (var listener in _listeners)
            {
                listener.Add(change);
            }
        }
    }

    public Listener Listen(InScope scopes)
    {
        var listener = new Listener(this);
        lock (_lock)
        {
            _listeners.Add(listener);
            if (_reading is null && store.IsEnabled && panel.Options.Storage.History)
            {
                _reading = new();
                var stop = _reading.Token;

                // The work outlives this request, so it must not see the request of the person who happened to come first.
                using var _ = ExecutionContext.SuppressFlow();
                Task.Run(() => ReadAsync(scopes, stop), CancellationToken.None);
            }
        }

        return listener;
    }

    private void Leave(Listener listener)
    {
        lock (_lock)
        {
            if (_listeners.Remove(listener) && _listeners.Count == 0)
            {
                _reading?.Cancel();
                _reading = null;
            }
        }
    }

    private async Task ReadAsync(InScope scopes, CancellationToken stop)
    {
        var readers = panel.Resources.Select(resource => resource.Provider).Distinct().Select(provider => new Reader(provider)).ToList();
        try
        {
            while (!stop.IsCancellationRequested)
            {
                var wait = Interval;
                try
                {
                    await scopes(async services =>
                    {
                        foreach (var reader in readers)
                        {
                            await store.PrepareAsync(reader.Provider, services, stop);
                            foreach (var change in await reader.ReadAsync(services, stop))
                            {
                                Publish(change);
                            }
                        }
                    });
                }
                catch (Exception error) when (error is DbException or KalvatoException or KalvatoConfigurationException or InvalidOperationException or TimeoutException)
                {
                    // Pages still work without this. The next try may find the database again.
                    wait = AfterFailure;
                }

                using var timer = CancellationTokenSource.CreateLinkedTokenSource(stop);
                timer.CancelAfter(wait);
                try
                {
                    await _wake.Reader.ReadAsync(timer.Token);
                }
                catch (OperationCanceledException) when (!stop.IsCancellationRequested)
                {
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private static Channel<bool> Signal() => Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });

    /// <summary>Finds new entries in the history of one database.</summary>
    private sealed class Reader(IDataProvider provider)
    {
        private Dictionary<LiveChange, (long Last, long Count)> _known = [];
        private long _from = -1;
        private long _next;
        private long _moved;

        public IDataProvider Provider => provider;

        public Task<List<LiveChange>> ReadAsync(IServiceProvider services, CancellationToken stop) => provider.RunAsync(services, false, async session =>
        {
            var database = new StoreSession(session.Connection, session.Transaction, stop);
            if (_from < 0)
            {
                _from = _next = Convert.ToInt64(await database.ScalarAsync("select coalesce(max(id), 0) from kalvato.history" + Hint(database)), System.Globalization.CultureInfo.InvariantCulture);
                _moved = Stopwatch.GetTimestamp();
                return [];
            }

            var moves = Stopwatch.GetElapsedTime(_moved) >= Overlap;
            var later = moves ? _next : _from;
            var rows = await database.ListAsync(
                $"""
                select entity, parent_entity, panel, tenant, max(id) as last, count(*) as total, sum(case when id > @p1 then 1 else 0 end) as later
                from kalvato.history{Hint(database)} where id > @p0 group by entity, parent_entity, panel, tenant
                """,
                row => (Entity: row.Text("entity"), Parent: row["parent_entity"] as string, Panel: row.Text("panel"), Tenant: row["tenant"] as string,
                    Last: Number(row["last"]), Total: Number(row["total"]), Later: Number(row["later"])),
                _from, later);

            var (changes, known) = (new List<LiveChange>(), new Dictionary<LiveChange, (long, long)>());
            foreach (var group in rows)
            {
                // The names of both tables together tell the groups apart.
                var id = new LiveChange($"{group.Entity}\n{group.Parent}", group.Panel, group.Tenant);
                if (!_known.TryGetValue(id, out var before) || group.Last > before.Last || group.Total > before.Count)
                {
                    changes.Add(new(group.Entity, group.Panel, group.Tenant));
                    if (group.Parent is not null)
                    {
                        changes.Add(new(group.Parent, group.Panel, group.Tenant));
                    }
                }

                if (group.Later > 0)
                {
                    known[id] = (group.Last, group.Later);
                }
            }

            _known = known;
            if (moves)
            {
                (_from, _next, _moved) = (_next, rows.Select(row => row.Last).Append(_next).Max(), Stopwatch.GetTimestamp());
            }

            return changes;
        }, stop);

        /// <summary>A change that is still being saved must not hold up the reader. It is found later.</summary>
        private static string Hint(StoreSession session) => session.Dialect == Dialect.SqlServer ? " with (readpast)" : "";

        private static long Number(object? value) => Convert.ToInt64(value, System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>One open page.</summary>
    internal sealed class Listener(LiveFeed feed) : IDisposable
    {
        private readonly HashSet<LiveChange> _changes = [];
        private readonly Channel<bool> _signal = Signal();

        public void Add(LiveChange change)
        {
            lock (_changes)
            {
                _changes.Add(change);
            }

            _signal.Writer.TryWrite(true);
        }

        /// <summary>Waits for changes. Returns nothing when the time is over.</summary>
        public async Task<IReadOnlyList<LiveChange>> NextAsync(TimeSpan time, CancellationToken stop)
        {
            using var timer = CancellationTokenSource.CreateLinkedTokenSource(stop);
            timer.CancelAfter(time);
            try
            {
                await _signal.Reader.ReadAsync(timer.Token);
            }
            catch (OperationCanceledException) when (!stop.IsCancellationRequested)
            {
                return [];
            }

            lock (_changes)
            {
                LiveChange[] changes = [.. _changes];
                _changes.Clear();
                return changes;
            }
        }

        public void Dispose() => feed.Leave(this);
    }
}
