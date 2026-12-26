using System.Data.Common;
using System.Text.Json;
using Kalvato.Data;
using Kalvato.Engine;
using Kalvato.Resources;
using Kalvato.Storage;

namespace Kalvato.History;

/// <summary>
/// Passes everything on to the database and notes what changes. The notes are written in the same transaction, so a change
/// and its history are saved together or not at all.
/// </summary>
internal sealed class RecordingSession(IDataSession inner, KalvatoContext context, Panel panel) : IDataSession, Storage.IStoreSource
{
    /// <summary>The most linked records that are kept with a removed record.</summary>
    internal const int Most = 5000;

    private readonly Guid _change = Guid.NewGuid();
    private readonly DateTime _now = PanelEngine.UtcNow(context.Services);
    private readonly List<HistoryRow> _rows = [];
    private readonly Dictionary<(string Entity, string Key), HistoryRow> _byRecord = [];

    /// <summary>True while an earlier version of a record comes back.</summary>
    public bool IsRestore { get; set; }

    /// <summary>The record whose form is being saved. Changes to its inner records are shown with it.</summary>
    public (EntityModel Entity, string Key)? Parent { get; set; }

    public IDataSession Inner => inner;

    public DbConnection Connection => inner.Connection;

    public DbTransaction? Transaction => inner.Transaction;

    public Storage.StoreSession OpenStore(CancellationToken cancellationToken) => Storage.StoreSession.Of(inner, cancellationToken);

    public Task<IReadOnlyList<object?[]>> ListAsync(EntityQuery query, CancellationToken cancellationToken) => inner.ListAsync(query, cancellationToken);

    public IAsyncEnumerable<object?[]> StreamAsync(EntityQuery query, CancellationToken cancellationToken) => inner.StreamAsync(query, cancellationToken);

    public Task<int> CountAsync(EntityQuery query, int limit, CancellationToken cancellationToken) => inner.CountAsync(query, limit, cancellationToken);

    public Task<long?> EstimateAsync(EntityModel entity, CancellationToken cancellationToken) => inner.EstimateAsync(entity, cancellationToken);

    public Task<IReadOnlyList<object?[]>> AggregateAsync(EntityQuery query, IReadOnlyList<Grouping> groups, IReadOnlyList<Aggregate> aggregates, CancellationToken cancellationToken) =>
        inner.AggregateAsync(query, groups, aggregates, cancellationToken);

    public Task LockAsync(EntityModel entity, IReadOnlyList<object> key, CancellationToken cancellationToken) => inner.LockAsync(entity, key, cancellationToken);

    public async Task<IReadOnlyList<object>> InsertAsync(EntityModel entity, IReadOnlyDictionary<string, object?> values, bool keepKey, CancellationToken cancellationToken)
    {
        var key = await inner.InsertAsync(entity, values, keepKey, cancellationToken);
        if (Keeps(entity))
        {
            var row = Open(entity, ValueCodec.WriteKey(key), keepKey && Parent is null ? HistoryKind.Restored : HistoryKind.Created);
            foreach (var (path, value) in values.Where(item => item.Value is not null))
            {
                Note(row, entity, path, null, value);
            }

            foreach (var (name, value) in entity.Key.Zip(key))
            {
                Note(row, entity, name, null, value);
            }

            row.Title = Title(entity, path => values.GetValueOrDefault(path)) ?? row.Title;
        }

        return key;
    }

    public async Task<bool> UpdateAsync(EntityModel entity, IReadOnlyList<object> key, IReadOnlyDictionary<string, object?> values, CancellationToken cancellationToken)
    {
        if (!Keeps(entity) || values.Count == 0)
        {
            return await inner.UpdateAsync(entity, key, values, cancellationToken);
        }

        var before = await ReadAsync(entity, key, cancellationToken);
        if (!await inner.UpdateAsync(entity, key, values, cancellationToken))
        {
            return false;
        }

        var kind = HistoryKind.Updated;
        if (panel.Find(entity)?.SoftDelete is { } mark && values.TryGetValue(mark.Name, out var marked))
        {
            kind = MarkKind(marked);
        }

        var row = Open(entity, ValueCodec.WriteKey(key), kind == HistoryKind.Updated && IsRestore && Parent is null ? HistoryKind.Restored : kind);
        foreach (var (path, value) in values)
        {
            var old = before?.GetValueOrDefault(path);

            // The same amount can come back from the database with other zeros at the end.
            if (!Equals(old, value))
            {
                Note(row, entity, path, old, value);
            }
        }

        row.Title = Title(entity, path => values.TryGetValue(path, out var value) ? value : before?.GetValueOrDefault(path)) ?? row.Title;
        return true;
    }

    public async Task<bool> DeleteAsync(EntityModel entity, IReadOnlyList<object> key, CancellationToken cancellationToken)
    {
        if (!Keeps(entity))
        {
            return await inner.DeleteAsync(entity, key, cancellationToken);
        }

        // The database removes linked records by itself, so they are read before that happens.
        var removal = await CollectAsync(entity, key, cancellationToken);
        if (!await inner.DeleteAsync(entity, key, cancellationToken))
        {
            return false;
        }

        Note(removal);
        return true;
    }

    public async Task LinkAsync(LinkedFrom from, IReadOnlyList<object> target, CancellationToken cancellationToken)
    {
        await inner.LinkAsync(from, target, cancellationToken);
        NoteLink(from, target, true);
    }

    public async Task UnlinkAsync(LinkedFrom from, IReadOnlyList<object> target, CancellationToken cancellationToken)
    {
        await inner.UnlinkAsync(from, target, cancellationToken);
        NoteLink(from, target, false);
    }

    /// <summary>Reads a record and everything that the database removes with it.</summary>
    public async Task<Removal> CollectAsync(EntityModel entity, IReadOnlyList<object> key, CancellationToken cancellationToken)
    {
        var rows = new List<HistoryRow>();
        return new Removal(rows, await CollectAsync(entity, key, null, rows, [], cancellationToken));
    }

    /// <summary>Notes that a record is gone.</summary>
    public void Note(Removal removal)
    {
        foreach (var row in removal.Rows)
        {
            row.IsComplete = removal.IsComplete;
            if (_byRecord.Remove((row.Entity, row.Key), out var earlier))
            {
                _rows.Remove(earlier);
                if (earlier.Kind == HistoryKind.Created)
                {
                    // It was added and removed in one go, so nobody ever saw it.
                    continue;
                }

                // The entry shows the values from before this whole change.
                foreach (var (path, values) in earlier.Data.Values.Where(item => item.Value.Length == 2))
                {
                    row.Data.Values[path] = [values[0], JsonSerializer.SerializeToElement<object?>(null)];
                }
            }

            _rows.Add(row);
        }
    }

    /// <summary>Notes a change by comparing the whole record. Without old values, the record is new.</summary>
    public void Note(EntityModel entity, IReadOnlyList<object> key, IReadOnlyDictionary<string, object?>? before, IReadOnlyDictionary<string, object?>? after)
    {
        if (after is null)
        {
            return;
        }

        var kind = before is null ? HistoryKind.Created : HistoryKind.Updated;
        if (before is not null && panel.Find(entity)?.SoftDelete is { } mark && !Equals(before.GetValueOrDefault(mark.Name), after.GetValueOrDefault(mark.Name)))
        {
            kind = MarkKind(after.GetValueOrDefault(mark.Name));
        }

        Note(entity, ValueCodec.WriteKey(key), kind, after.Select(item => (item.Key, before?.GetValueOrDefault(item.Key), item.Value)), Title(entity, path => after.GetValueOrDefault(path)));
    }

    /// <summary>Notes which of the values that are not kept have changed.</summary>
    public void NoteHidden(EntityModel entity, string key, IEnumerable<string> paths)
    {
        foreach (var path in paths.Where(path => entity.FindProperty(path) is not null && HistoryRules.IsHidden(entity, panel.Find(entity), path)))
        {
            Open(entity, key, HistoryKind.Updated).Data.Hide(path);
        }
    }

    private static HistoryKind MarkKind(object? mark) => mark is null or false ? HistoryKind.Restored : HistoryKind.Deleted;

    /// <summary>Notes a change that the developer's own statements made.</summary>
    public void Note(EntityModel entity, string key, HistoryKind kind, IEnumerable<(string Path, object? Old, object? New)> changes, string? title)
    {
        if (!Keeps(entity))
        {
            return;
        }

        var row = Open(entity, key, kind);
        row.Title = title is { Length: > 300 } ? title[..300] : title;
        foreach (var (path, old, now) in changes)
        {
            if (!Equals(old, now))
            {
                Note(row, entity, path, old, now);
            }
        }
    }

    /// <summary>Writes the notes. This is the last step before the transaction ends.</summary>
    public async Task FinishAsync(CancellationToken cancellationToken)
    {
        var store = StoreSession.Of(inner, cancellationToken);
        foreach (var chunk in _rows.Where(row => !row.Data.IsEmpty || row.Kind != HistoryKind.Updated).Chunk(store.Dialect.TakesMany ? 50 : 1))
        {
            var values = new List<object?>();
            var lines = chunk.Select(row =>
            {
                object?[] cells =
                [
                    _change, panel.Name, context.TenantKey, row.Entity, row.Key, row.ParentEntity, row.ParentKey, row.Title, row.Kind.ToString(), context.Origin.ToString(),
                    context.UserId, context.RecordedName is { Length: > 300 } name ? name[..300] : context.RecordedName, JsonSerializer.Serialize(row.Data, HistoryData.Json), row.IsComplete, _now,
                ];
                values.AddRange(cells);
                return $"({string.Join(", ", Enumerable.Range(values.Count - cells.Length, cells.Length).Select(index => "@p" + index))})";
            }).ToList();
            await store.ExecuteAsync(
                "insert into kalvato.history (change_id, panel, tenant, entity, record_key, parent_entity, parent_key, title, kind, origin, user_id, user_name, data, is_complete, created_at) values "
                + string.Join(", ", lines),
                [.. values]);
        }

        _rows.Clear();
        _byRecord.Clear();
    }

    private bool Keeps(EntityModel entity) => panel.Find(entity)?.KeepsHistory != false;

    /// <summary>Notes that a many-to-many link was added or removed.</summary>
    public void NoteLink(LinkedFrom from, IReadOnlyList<object> target, bool isAdded)
    {
        if (Keeps(from.Parent))
        {
            Open(from.Parent, ValueCodec.WriteKey(from.Key), IsRestore ? HistoryKind.Restored : HistoryKind.Updated).Data.Link(from.Navigation.Name, ValueCodec.WriteKey(target), isAdded);
        }
    }

    /// <summary>Several steps on one record are one entry.</summary>
    private HistoryRow Open(EntityModel entity, string key, HistoryKind kind)
    {
        var id = (HistoryRow.NameOf(entity), HistoryRow.KeyOf(key));
        if (!_byRecord.TryGetValue(id, out var row))
        {
            _byRecord[id] = row = Start(entity, key, kind);
            _rows.Add(row);
        }
        else if (row.Kind == HistoryKind.Updated)
        {
            row.Kind = kind;
        }

        return row;
    }

    private HistoryRow Start(EntityModel entity, string key, HistoryKind kind)
    {
        var isInner = Parent is { } parent && (parent.Entity != entity || parent.Key != key);
        return new HistoryRow
        {
            Entity = HistoryRow.NameOf(entity),
            Key = HistoryRow.KeyOf(key),
            Kind = kind,
            ParentEntity = isInner ? HistoryRow.NameOf(Parent!.Value.Entity) : null,
            ParentKey = isInner ? HistoryRow.KeyOf(Parent!.Value.Key) : null,
        };
    }

    private void Note(HistoryRow row, EntityModel entity, string path, object? before, object? after)
    {
        if (HistoryRules.IsHidden(entity, panel.Find(entity), path))
        {
            row.Data.Hide(path);
        }
        else if (DataPath.TryResolve(entity, path)?.Property is { } property && (!property.IsConcurrencyToken || property.IsKey))
        {
            row.Data.Set(path, before, after);
        }
    }

    private string? Title(EntityModel entity, Func<string, object?> read)
    {
        var path = panel.Find(entity)?.TitlePath ?? ResourceDefinition.DefaultTitle(entity);
        return HistoryRules.IsHidden(entity, panel.Find(entity), path) ? null
            : ValueCodec.ToJson(read(path))?.ToString() is { Length: > 0 } text ? text[..Math.Min(text.Length, 300)] : null;
    }

    /// <summary>Reads the values of a record that belong in its history.</summary>
    public async Task<Dictionary<string, object?>?> ReadAsync(EntityModel entity, IReadOnlyList<object> key, CancellationToken cancellationToken)
    {
        var paths = HistoryRules.Paths(entity).Where(path => !HistoryRules.IsHidden(entity, panel.Find(entity), path)).ToList();
        var rows = await inner.ListAsync(new EntityQuery(entity) { Select = paths, Filter = PanelEngine.KeyFilter(entity, key), Take = 1 }, cancellationToken);
        return rows.Count == 0 ? null : paths.Zip(rows[0]).ToDictionary(item => item.First, item => item.Second, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Notes a record and everything that goes with it. Returns false when that is too much.</summary>
    private async Task<bool> CollectAsync(
        EntityModel entity, IReadOnlyList<object> key, HistoryRow? root, List<HistoryRow> rows, HashSet<(string, string)> seen, CancellationToken cancellationToken)
    {
        var text = ValueCodec.WriteKey(key);
        if (!seen.Add((HistoryRow.NameOf(entity), text)) || await ReadAsync(entity, key, cancellationToken) is not { } values)
        {
            return true;
        }

        var row = Start(entity, text, HistoryKind.Removed);
        if (root is not null)
        {
            (row.ParentEntity, row.ParentKey) = (root.Entity, root.Key);
        }

        rows.Add(row);
        row.Title = Title(entity, path => values.GetValueOrDefault(path));
        foreach (var path in HistoryRules.Paths(entity))
        {
            if (values.TryGetValue(path, out var value))
            {
                row.Data.Set(path, value, null);
            }
            else
            {
                row.Data.Hide(path);
            }
        }

        foreach (var navigation in entity.Navigations.Where(navigation => !navigation.IsOwned && (navigation.Kind == NavigationKind.ManyToMany || (navigation.Kind == NavigationKind.Collection && navigation.CascadesDelete))))
        {
            var room = Most - rows.Count;
            if (room <= 0)
            {
                return false;
            }

            var target = navigation.Target;
            var linked = target.Key.Count == 0 ? [] : await inner.ListAsync(
                new EntityQuery(target) { Select = target.Key, Via = new LinkedFrom(entity, key, navigation), Sort = [.. target.Key.Select(name => new Sort(name))], Take = room + 1 }, cancellationToken);
            if (linked.Count > room)
            {
                return false;
            }

            foreach (var item in linked)
            {
                if (navigation.Kind == NavigationKind.ManyToMany)
                {
                    row.Data.Link(navigation.Name, ValueCodec.WriteKey(item), false);
                }
                else if (Keeps(target) && !await CollectAsync(target, [.. item.Select(part => part!)], root ?? row, rows, seen, cancellationToken))
                {
                    return false;
                }
            }
        }

        return true;
    }
}

/// <summary>A record that is about to go, followed by the linked records that go with it.</summary>
internal sealed record Removal(List<HistoryRow> Rows, bool IsComplete);
