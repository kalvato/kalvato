using System.Data.Common;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Kalvato.Data;
using Kalvato.Forms;
using Kalvato.History;
using Kalvato.Languages;
using Kalvato.Resources;
using Kalvato.Storage;

namespace Kalvato.Engine;

/// <summary>A value in the history, with what the browser needs to show it.</summary>
/// <param name="Name">The path.</param>
/// <param name="Label">The label.</param>
/// <param name="Kind">How the value is shown.</param>
/// <param name="Type">A short type name.</param>
/// <param name="Currency">The currency.</param>
/// <param name="Decimals">Digits after the decimal point.</param>
/// <param name="Choices">Labels of the values.</param>
/// <param name="Old">The value before.</param>
/// <param name="New">The value after.</param>
/// <param name="IsHidden">True when the values are not kept.</param>
public sealed record HistoryField(
    string Name, [property: Translated] string Label, DisplayKind Kind, string Type, string? Currency, int? Decimals, IReadOnlyList<Choice>? Choices, object? Old, object? New, bool IsHidden);

/// <summary>A linked record that changed together with its parent.</summary>
public sealed record HistoryItem([property: Translated] string Label, string Title, HistoryKind Kind, IReadOnlyList<HistoryField> Fields);

/// <summary>One change.</summary>
public sealed record HistoryEntry
{
    /// <summary>The identifier. A higher one is newer.</summary>
    public required string Id { get; init; }

    /// <summary>What happened.</summary>
    public required HistoryKind Kind { get; init; }

    /// <summary>Which way the change came in.</summary>
    public required Origin Origin { get; init; }

    /// <summary>The name of the user at that time.</summary>
    public string? User { get; init; }

    /// <summary>When it happened.</summary>
    public required DateTime At { get; init; }

    /// <summary>The key of the record.</summary>
    public required string Key { get; init; }

    /// <summary>The name of the record at that time.</summary>
    public required string Title { get; init; }

    /// <summary>The values that changed.</summary>
    public required IReadOnlyList<HistoryField> Fields { get; init; }

    /// <summary>Linked records that changed with it.</summary>
    public required IReadOnlyList<HistoryItem> Items { get; init; }

    /// <summary>True when this user can bring back this version, or the removed record.</summary>
    public bool CanRestore { get; init; }
}

/// <summary>A page of changes, newest first.</summary>
/// <param name="Entries">The changes.</param>
/// <param name="Next">Pass it on to get older ones. Null at the end.</param>
public sealed record HistoryResult(IReadOnlyList<HistoryEntry> Entries, string? Next);

/// <summary>Which changes to a list are wanted.</summary>
/// <param name="Before">Only changes older than this one.</param>
/// <param name="Kind">Only this kind.</param>
/// <param name="Origin">Only changes that came in this way.</param>
public sealed record HistoryRequest(string? Before = null, HistoryKind? Kind = null, Origin? Origin = null);

/// <summary>What came back.</summary>
/// <param name="Key">The key of the record.</param>
/// <param name="Left">Labels of the values that could not come back.</param>
public sealed record RestoreResult(string Key, IReadOnlyList<string> Left);

public sealed partial class PanelEngine
{
    private const int HistoryPage = 200;

    private const string RowsOfRecord = "((entity = @p0 and record_key = @p1) or (parent_entity = @p0 and parent_key = @p1))";

    private long _cleaned;

    /// <summary>Returns who changed a record, when, and what the values were.</summary>
    /// <param name="context">Who is asking.</param>
    /// <param name="view">The list that the record belongs to.</param>
    /// <param name="key">The record.</param>
    /// <param name="before">Only changes older than this one.</param>
    public async Task<HistoryResult> HistoryAsync(KalvatoContext context, ResourceView view, string key, string? before = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(view);
        var resource = view.Resource;
        await RequireAsync(context, resource, Ability.History);

        // Whoever cannot open the record cannot read about it either.
        var record = await FindAsync(context, view, key, [.. resource.Entity.Key, resource.TitlePath], await CanSeeTrashAsync(context, resource) ? Trash.Both : Trash.Hide);
        if (!await HasHistoryAsync(context, resource))
        {
            return new HistoryResult([], null);
        }

        var (name, id) = (HistoryRow.NameOf(resource.Entity), HistoryRow.KeyOf(key));
        var rows = await ReadHistoryAsync(context, resource, $"{RowsOfRecord} and id < @p2", [name, id, ReadId(before) ?? long.MaxValue], HistoryPage + 1);
        var (changes, next) = Pages(rows);
        var canRestore = Supports(resource, Ability.Update) && await CanAsync(context, resource, Ability.Restore) && await CanAsync(context, resource, Ability.Update);
        var titles = new TitleReader(this, context);
        var entries = new List<HistoryEntry>();
        var opensForm = await OpensFormAsync(context, resource, key);
        var shown = ShownBy(resource, opensForm);
        foreach (var change in changes)
        {
            var main = change.Find(row => row.Entity == name && row.Key == id);
            var items = new List<HistoryItem>();
            foreach (var row in change.Where(row => row != main).Reverse())
            {
                if (await DescribeItemAsync(context, resource, opensForm, row, titles) is { } item)
                {
                    items.Add(item);
                }
            }

            var fields = main is null ? [] : await FieldsAsync(context, resource, shown, main, titles, null);
            if (fields.Count == 0 && items.Count == 0 && main?.Kind is null or HistoryKind.Updated)
            {
                // Everything that changed here is hidden from this user.
                continue;
            }

            var isNewest = before is null && entries.Count == 0;
            entries.Add(await EntryAsync(context, resource, change, main, items, fields, TitleText(record[^1]), canRestore && !isNewest && main?.Kind is not (HistoryKind.Removed or HistoryKind.Deleted)));
        }

        await titles.FillAsync();
        return new HistoryResult(entries.ConvertAll(titles.Apply), next);
    }

    /// <summary>Returns changes to the records of a list, also of records that are gone.</summary>
    /// <param name="context">Who is asking.</param>
    /// <param name="view">The list.</param>
    /// <param name="request">Which changes.</param>
    public async Task<HistoryResult> ListHistoryAsync(KalvatoContext context, ResourceView view, HistoryRequest request)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(view);
        ArgumentNullException.ThrowIfNull(request);
        var resource = view.Resource;
        await RequireAsync(context, resource, Ability.History);
        if (view.Via is not null || !await HasHistoryAsync(context, resource))
        {
            return new HistoryResult([], null);
        }

        var where = "entity = @p0 and parent_entity is null and id < @p1" + (request.Kind is null ? "" : " and kind = @p2") + (request.Origin is null ? "" : " and origin = @p3");
        var rows = await ReadHistoryAsync(
            context, resource, where, [HistoryRow.NameOf(resource.Entity), ReadId(request.Before) ?? long.MaxValue, request.Kind?.ToString() ?? "", request.Origin?.ToString() ?? ""], 51);
        var next = rows.Count > 50 ? rows[49].Id.ToString(CultureInfo.InvariantCulture) : null;
        rows = [.. rows.Take(50)];
        var present = await PresentAsync(context, resource, rows);
        var canAdd = Supports(resource, Ability.Create) && !resource.Entity.IsReadOnly && await CanAsync(context, resource, Ability.Restore) && await CanAsync(context, resource, Ability.Create);
        var titles = new TitleReader(this, context);
        var entries = new List<HistoryEntry>();
        var opensForm = await FormReaderAsync(context, resource, rows);
        var (page, whole) = (ShownBy(resource, false), ShownBy(resource, true));
        foreach (var row in rows)
        {
            var isThere = present.ContainsKey(row.Key);
            if (!isThere && !(row.Kind == HistoryKind.Removed && IsInScope(context, resource, row)))
            {
                continue;
            }

            var fields = await FieldsAsync(context, resource, opensForm(row) ? whole : page, row, titles, null);
            if (fields.Count > 0 || row.Kind != HistoryKind.Updated)
            {
                entries.Add(await EntryAsync(context, resource, [row], row, [], fields, present.GetValueOrDefault(row.Key), row.Kind == HistoryKind.Removed && !isThere && canAdd));
            }
        }

        await titles.FillAsync();
        return new HistoryResult(entries.ConvertAll(titles.Apply), next);
    }

    /// <summary>
    /// Gives a record the values it had right after a change. Every rule of the form applies, and the result is a new change.
    /// </summary>
    /// <param name="context">Who is asking.</param>
    /// <param name="view">The list that the record belongs to.</param>
    /// <param name="key">The record.</param>
    /// <param name="change">The change.</param>
    /// <param name="newest">The newest change that the user has seen. Null skips the check for changes since then.</param>
    public async Task<RestoreResult> RestoreVersionAsync(KalvatoContext context, ResourceView view, string key, string change, string? newest)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(view);
        var resource = view.Resource;
        var entity = resource.Entity;
        await RequireRestoreAsync(context, resource, Ability.Update);
        var target = ReadId(change) ?? throw KalvatoException.NotFound("This change does not exist.");
        return await RunAsync(context, resource, true, async session =>
        {
            await session.LockAsync(entity, ValueCodec.ReadKey(entity, key) ?? throw KalvatoException.NotFound(), context.CancellationToken);
            var state = new FormState(context, resource.Form, FormMode.Edit, await LoadAsync(context, session, view, resource.Form, key, Ability.Update));
            var (name, id) = (HistoryRow.NameOf(entity), HistoryRow.KeyOf(key));
            var rows = await new StoreSession(session.Connection, session.Transaction, context.CancellationToken).ListAsync(
                $"select * from kalvato.history where {RowsOfRecord} and id >= @p2 order by id desc", HistoryRow.Read, name, id, target);
            if (rows.Count == 0 || rows[^1].Id != target)
            {
                throw KalvatoException.NotFound("This change does not exist.");
            }

            if (newest is not null && await IsSeenAsync(context, session, resource, [.. rows.Where(row => row.Id > ReadId(newest))], name, id))
            {
                throw new KalvatoException(FailureReason.Conflict, "Someone changed this record in the meantime. Look at the history again.");
            }

            var left = new SortedSet<string>(StringComparer.Ordinal);
            await GoBackAsync(view, state, name, id, [.. rows.Take(rows.Count - 1)], left);
            var errors = new Dictionary<string, string[]>();
            await ValidateAsync(session, view, resource.Form, state, key, errors, "");
            if (errors.Count > 0)
            {
                var (field, messages) = errors.First();
                var label = resource.Form.Find(field.Split('.')[0])?.Label ?? resource.Label;
                throw KalvatoException.Invalid(Languages.Text.Get("This version cannot come back. {label}: {message}", ("label", Languages.Text.Get(label)), ("message", Languages.Text.Get(messages[0]))));
            }

            if (session is RecordingSession recorder)
            {
                recorder.IsRestore = true;
            }

            await StoreAsync(session, view, state, key, recheck: true);
            return new RestoreResult(key, [.. left.Select(label => Languages.Text.Get(label))]);
        });
    }

    /// <summary>True when the history shows one of these changes to this user. Somebody who cannot see a change cannot look at it either.</summary>
    private async Task<bool> IsSeenAsync(KalvatoContext context, IDataSession session, ResourceDefinition resource, IReadOnlyList<HistoryRow> rows, string name, string id)
    {
        var titles = new TitleReader(this, context);
        var shown = ShownBy(resource, true);
        foreach (var row in rows)
        {
            var isSeen = row.Entity == name && row.Key == id
                ? row.Kind != HistoryKind.Updated || (await FieldsAsync(context, resource, shown, row, titles, null)).Count > 0
                : await DescribeItemAsync(context, resource, true, row, titles, session) is not null;
            if (isSeen)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Adds a removed record again, with the same key and with the linked records that were removed with it.</summary>
    /// <param name="context">Who is asking.</param>
    /// <param name="view">The list.</param>
    /// <param name="change">The change that removed the record.</param>
    public async Task<RestoreResult> RestoreRemovedAsync(KalvatoContext context, ResourceView view, string change)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(view);
        var resource = view.Resource;
        await RequireRestoreAsync(context, resource, Ability.Create);
        var target = ReadId(change);
        return view.Via is not null || resource.Entity.IsReadOnly || target is null ? throw KalvatoException.NotFound("This change does not exist.") : await RunAsync(context, resource, true, async session =>
        {
            var store = new StoreSession(session.Connection, session.Transaction, context.CancellationToken);
            var name = HistoryRow.NameOf(resource.Entity);
            var row = (await store.ListAsync("select * from kalvato.history where id = @p0 and entity = @p1", HistoryRow.Read, target, name)).FirstOrDefault();
            if (row is not { Kind: HistoryKind.Removed } || !IsInScope(context, resource, row))
            {
                throw KalvatoException.NotFound("This change does not exist.");
            }

            if (!row.IsComplete)
            {
                throw KalvatoException.Invalid("This record had too many linked records, so the history does not hold all of them.");
            }

            var rows = await store.ListAsync(
                "select * from kalvato.history where change_id = @p0 and parent_entity = @p1 and parent_key = @p2 and kind = 'Removed' order by id", HistoryRow.Read, row.ChangeId, name, row.Key);
            var left = new SortedSet<string>(StringComparer.Ordinal);
            var links = new List<(EntityModel Entity, IReadOnlyList<object> Key, HistoryRow Row)>();
            var ids = await PutBackAsync(session, resource.Entity, resource, row);
            links.Add((resource.Entity, ids, row));
            var recorder = session as RecordingSession;
            foreach (var item in rows)
            {
                if (EntityOf(resource, item.Entity) is not { } entity)
                {
                    throw KalvatoException.Invalid("The tables have changed since this record was removed, so it cannot come back.");
                }

                if (recorder is not null)
                {
                    recorder.Parent = (resource.Entity, ValueCodec.WriteKey(ids));
                }

                links.Add((entity, await PutBackAsync(session, entity, Panel.Find(entity), item), item));
            }

            if (recorder is not null)
            {
                recorder.Parent = null;
            }

            foreach (var (entity, key, item) in links)
            {
                await LinkAgainAsync(context, session, entity, key, item, left);
            }

            if (await session.CountAsync(
                new EntityQuery(resource.Entity) { Filter = Filter.All(KeyFilter(resource.Entity, ids), Scope(context, resource), RecordCondition(context, resource, Ability.Create)) }, 1, context.CancellationToken) == 0)
            {
                throw KalvatoException.Forbidden("You are not allowed to save these values.");
            }

            return new RestoreResult(ValueCodec.WriteKey(ids), [.. left.Select(label => Languages.Text.Get(label))]);
        });

        async Task<IReadOnlyList<object>> PutBackAsync(IDataSession session, EntityModel entity, ResourceDefinition? owner, HistoryRow row)
        {
            var values = new Dictionary<string, object?>(StringComparer.Ordinal);
            foreach (var path in HistoryRules.Paths(entity))
            {
                var property = DataPath.Resolve(entity, path).Property!;
                if (property.IsReadOnly || !row.Data.Values.TryGetValue(path, out var sides))
                {
                    continue;
                }

                if (sides.Length == 0)
                {
                    // The value was never kept. A column that needs one gets an empty text.
                    if (property is { IsNullable: false } && property.Type == typeof(string))
                    {
                        values[path] = "";
                    }

                    continue;
                }

                values[path] = property == owner?.SoftDelete ? property.Type == typeof(bool) ? false : null
                    : HistoryData.TryRead(sides[0], property, out var value) ? value
                    : throw KalvatoException.Invalid(Languages.Text.Get("The old value of {label} no longer fits.", ("label", Languages.Text.Get(Names.Label(property.Name)))));
            }

            if (entity.Key.Any(name => values.GetValueOrDefault(name) is null))
            {
                throw KalvatoException.Invalid("The tables have changed since this record was removed, so it cannot come back.");
            }

            var key = entity.Key.Select(name => values[name]!).ToList();
            if (await session.CountAsync(new EntityQuery(entity) { Filter = KeyFilter(entity, key) }, 1, context.CancellationToken) > 0)
            {
                throw new KalvatoException(FailureReason.Conflict, "This record is back already.");
            }

            foreach (var navigation in entity.Navigations.Where(navigation => navigation.HoldsForeignKey))
            {
                var link = navigation.LocalKey.Select(name => values.GetValueOrDefault(name)).ToList();
                if (!link.Contains(null) && await session.CountAsync(
                    new EntityQuery(navigation.Target) { Filter = Filter.All(navigation.TargetKey.Zip(link, (name, value) => Filter.Where(name, FilterOperator.Equal, value))) }, 1, context.CancellationToken) == 0)
                {
                    throw KalvatoException.Invalid(Languages.Text.Get(
                        "{label} was removed too. Bring that record back first.", ("label", Languages.Text.Get(owner?.Form.Find(navigation.Name)?.Label ?? Names.Label(navigation.Name)))));
                }
            }

            return await session.InsertAsync(entity, values, true, context.CancellationToken);
        }
    }

    private async Task RequireRestoreAsync(KalvatoContext context, ResourceDefinition resource, Ability ability)
    {
        await RequireAsync(context, resource, Ability.History);
        await RequireAsync(context, resource, ability);
        if (!await CanAsync(context, resource, Ability.Restore))
        {
            throw KalvatoException.Forbidden();
        }

        if (!await HasHistoryAsync(context, resource))
        {
            throw KalvatoException.NotFound("This panel does not keep its own data.");
        }
    }

    private static async Task LinkAgainAsync(KalvatoContext context, IDataSession session, EntityModel entity, IReadOnlyList<object> key, HistoryRow row, SortedSet<string> left)
    {
        foreach (var (name, sides) in row.Data.Links)
        {
            if (entity.FindNavigation(name) is not { Kind: NavigationKind.ManyToMany } navigation)
            {
                left.Add(Names.Label(name));
                continue;
            }

            foreach (var text in sides[0])
            {
                if (ValueCodec.ReadKey(navigation.Target, text) is { } target
                    && await session.CountAsync(new EntityQuery(navigation.Target) { Filter = KeyFilter(navigation.Target, target) }, 1, context.CancellationToken) > 0)
                {
                    await session.LinkAsync(new LinkedFrom(entity, key, navigation), target, context.CancellationToken);
                }
                else
                {
                    left.Add(Names.Label(name));
                }
            }
        }
    }

    /// <summary>Undoes changes one by one, the newest first. It only fills in the form, so nothing is saved yet.</summary>
    private async Task GoBackAsync(ResourceView view, FormState state, string name, string id, IReadOnlyList<HistoryRow> rows, SortedSet<string> left)
    {
        var (resource, form, entity) = (view.Resource, view.Resource.Form, view.Resource.Entity);
        var values = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
        var links = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        var items = new Dictionary<FieldDefinition, Dictionary<string, (bool IsGone, Dictionary<string, JsonElement> Values)>>();
        var shown = ShownBy(resource, true);
        foreach (var row in rows)
        {
            if (row.Entity == name && row.Key == id)
            {
                // What this resource never shows stays as it is, without a word about it.
                foreach (var (path, sides) in row.Data.Values.Where(value => IsKnown(shown, form, value.Key)))
                {
                    if (sides.Length == 2)
                    {
                        values[path] = sides[0];
                    }
                    else
                    {
                        left.Add(LabelOf(resource, path));
                    }
                }

                foreach (var (path, sides) in row.Data.Links)
                {
                    if (form.Find(path) is not { HoldsMany: true, Items: null } field)
                    {
                        if (shown.Links.Contains(path))
                        {
                            left.Add(resource.Relations.Find(relation => relation.Navigation.Name == path)?.Label ?? Names.Label(path));
                        }

                        continue;
                    }

                    var keys = links.TryGetValue(field.Name, out var known) ? known : links[field.Name] = [.. state.Peek(field.Name) as IReadOnlyList<string> ?? []];
                    keys.ExceptWith(sides[1]);
                    keys.UnionWith(sides[0]);
                }

                continue;
            }

            if (form.Fields.Find(field => field.Items is not null && HistoryRow.NameOf(field.Items.Entity) == row.Entity) is not { } repeater)
            {
                if (EntityOf(resource, row.Entity) is { } gone && (Panel.Find(gone) is not null || resource.Relations.Exists(relation => relation.Navigation.Target == gone)))
                {
                    left.Add(Names.Label(row.Entity));
                }

                continue;
            }

            var changed = items.TryGetValue(repeater, out var found) ? found : items[repeater] = [];
            var item = changed.TryGetValue(row.Key, out var last) ? last : (IsGone: false, Values: new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase));
            foreach (var (path, sides) in row.Data.Values.Where(value => value.Value.Length == 2))
            {
                item.Values[path] = sides[0];
            }

            changed[row.Key] = (row.Kind is HistoryKind.Created or HistoryKind.Restored, item.Values);
        }

        foreach (var (path, json) in values)
        {
            if (DataPath.TryResolve(entity, path) is not { Property: { } property } || property.IsKey || property.IsReadOnly || property == resource.SoftDelete
                || property == Panel.Tenants?.OwnKey(entity) || FormDefaults.IsUpdated(property) || FormDefaults.IsCreated(property))
            {
                continue;
            }

            if (!HistoryData.TryRead(json, property, out var value))
            {
                left.Add(LabelOf(resource, path));
            }
            else if (!Equals(value, state.Peek(path)))
            {
                if (await CanGoBackAsync(view, form, state, path))
                {
                    state.Write(path, value);
                }
                else
                {
                    left.Add(LabelOf(resource, path));
                }
            }
        }

        foreach (var (field, keys) in links)
        {
            await WriteAsync(form.Find(field)!, keys.ToList());
        }

        foreach (var (field, changed) in items)
        {
            var list = (state.Peek(field.Name) as IReadOnlyList<RepeaterItem> ?? []).ToList();
            var owner = ItemView(view, field);
            var ownShown = ShownBy(owner.Resource, true);
            foreach (var (key, (isGone, old)) in changed.OrderBy(item => item.Key, StringComparer.Ordinal))
            {
                var index = list.FindIndex(item => item.Key is not null && HistoryRow.KeyOf(item.Key) == key);
                if (isGone)
                {
                    if (index >= 0)
                    {
                        list.RemoveAt(index);
                    }

                    continue;
                }

                var item = new FormState(state.Context, field.Items!, FormMode.Edit, index < 0 ? null : list[index].Values);
                var isBlocked = false;
                foreach (var (path, json) in old)
                {
                    var isKnown = IsKnown(ownShown, field.Items!, path);
                    if (index >= 0 && !isKnown)
                    {
                        continue;
                    }

                    if (field.Items!.Entity.FindProperty(path) is { IsKey: false, IsReadOnly: false } property && HistoryData.TryRead(json, property, out var value) && !Equals(value, item.Peek(path)))
                    {
                        if (await CanGoBackAsync(owner, field.Items, item, path))
                        {
                            item.Write(path, value);
                        }
                        else
                        {
                            isBlocked = true;
                            if (isKnown)
                            {
                                left.Add(LabelOf(owner.Resource, path));
                            }
                        }
                    }
                }

                if (isBlocked && index < 0)
                {
                    // Adding the row without this value would store something that was never there.
                    left.Add(field.Label);
                    continue;
                }

                var whole = new RepeaterItem(index < 0 ? null : key, item.Names.ToDictionary(part => part, item.Peek, StringComparer.OrdinalIgnoreCase));
                if (index < 0)
                {
                    list.Add(whole);
                }
                else
                {
                    list[index] = whole with { Key = list[index].Key };
                }
            }

            await WriteAsync(field, list);
        }

        // A field that shows up only at times is still part of the form, so its value can come back.
        static bool IsKnown(ShownValues shown, FormDefinition fields, string path) => shown.Paths.Contains(path) || (fields.Find(path) ?? fields.FindWriter(path)) is not null;

        // A user can only bring back what the user could also type.
        async Task<bool> CanGoBackAsync(ResourceView at, FormDefinition fields, FormState values, string path)
        {
            var field = fields.Find(path) ?? fields.FindWriter(path);
            return await CanSeeAsync(state.Context, fields.Entity, DataPath.Resolve(fields.Entity, path))
                && (field is null ? await CanEditAsync(state.Context, at.Resource, path) : await IsAllowedAsync(at, field, state.Context) && !await IsLockedAsync(at, field, values));
        }

        async Task WriteAsync(FieldDefinition field, object value)
        {
            if (await IsAllowedAsync(view, field, state.Context) && !await IsLockedAsync(view, field, state))
            {
                state.Write(field.Name, value);
            }
            else
            {
                left.Add(field.Label);
            }
        }
    }

    private static async Task<bool> CanEditAsync(KalvatoContext context, ResourceDefinition resource, string path)
    {
        for (var current = resource; current is not null; current = current.Primary)
        {
            foreach (var rule in current.EditRestrictions.GetValueOrDefault(path) ?? [])
            {
                if (!await context.DecideAsync(rule, () => rule(context)))
                {
                    return false;
                }
            }
        }

        return true;
    }

    private static string LabelOf(ResourceDefinition resource, string path) =>
        (resource.Form.Find(path) ?? resource.Form.FindWriter(path))?.Label
        ?? resource.Entries.Concat(resource.Table.Columns).FirstOrDefault(column => column.Name.Equals(path, StringComparison.OrdinalIgnoreCase))?.Label
        ?? (DataPath.TryResolve(resource.Entity, path) is { } known ? Defaults.Label(known) : Names.Label(path));

    /// <summary>History needs its table. A panel that may not create it works without.</summary>
    private Task<bool> HasHistoryAsync(KalvatoContext context, ResourceDefinition resource) => HasHistoryAsync(context.Services, resource, context.CancellationToken);

    internal async Task<bool> HasHistoryAsync(IServiceProvider services, ResourceDefinition resource, CancellationToken cancellationToken)
    {
        if (!Store.IsEnabled || !Panel.Options.Storage.History)
        {
            return false;
        }

        try
        {
            await Store.PrepareAsync(resource.Provider, services, cancellationToken);
            return true;
        }
        catch (KalvatoConfigurationException)
        {
            // The first page of the panel has already written this to the log.
            return false;
        }
    }

    /// <summary>Removes entries that are older than the host app wants to keep, at most once an hour.</summary>
    private async Task CleanHistoryAsync(KalvatoContext context, ResourceDefinition resource)
    {
        if (Panel.Options.Storage.KeepHistory is not { } time || (_cleaned != 0 && Stopwatch.GetElapsedTime(_cleaned) < TimeSpan.FromHours(1)))
        {
            return;
        }

        _cleaned = Stopwatch.GetTimestamp();
        try
        {
            await resource.Provider.RunAsync(context.Services, false, session => new StoreSession(session.Connection, session.Transaction, context.CancellationToken)
                .ExecuteAsync("delete from kalvato.history where created_at < @p0; delete from kalvato.agent_call where created_at < @p0", UtcNow(context.Services) - time), context.CancellationToken);
        }
        catch (Exception error) when (error is DbException or KalvatoException)
        {
            // The change itself is saved. The next one tries again.
            _cleaned = 0;
        }
    }

    private static Task<List<HistoryRow>> ReadHistoryAsync(KalvatoContext context, ResourceDefinition resource, string where, object?[] values, int count) =>
        resource.Provider.RunAsync(context.Services, false, session =>
        {
            var store = new StoreSession(session.Connection, session.Transaction, context.CancellationToken);
            return store.ListAsync($"select * from kalvato.history where {where} order by id desc" + store.Page(count), HistoryRow.Read, values);
        }, context.CancellationToken);

    private static long? ReadId(string? text) => long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : null;

    /// <summary>Puts the rows of one change together. A change that does not fit on the page moves to the next one.</summary>
    private static (List<List<HistoryRow>> Changes, string? Next) Pages(List<HistoryRow> rows)
    {
        var changes = rows.GroupBy(row => row.ChangeId).Select(group => group.ToList()).ToList();
        if (rows.Count <= HistoryPage)
        {
            return (changes, null);
        }

        if (changes.Count > 1)
        {
            changes.RemoveAt(changes.Count - 1);
        }

        return (changes, changes[^1][^1].Id.ToString(CultureInfo.InvariantCulture));
    }

    /// <summary>The keys and names of the records that are still there and that this user may open.</summary>
    private async Task<Dictionary<string, string?>> PresentAsync(KalvatoContext context, ResourceDefinition resource, IReadOnlyList<HistoryRow> rows)
    {
        var entity = resource.Entity;
        var keys = rows.Select(row => row.Key).Distinct().Select(key => ValueCodec.ReadKey(entity, key)).OfType<IReadOnlyList<object>>().ToList();
        if (keys.Count == 0)
        {
            return [];
        }

        var trash = await CanSeeTrashAsync(context, resource) ? Trash.Both : Trash.Hide;
        var found = await RunAsync(context, resource, false, session => session.ListAsync(new EntityQuery(entity)
        {
            Select = [.. entity.Key, resource.TitlePath],
            Filter = Filter.All(Filter.Any(keys.Select(key => KeyFilter(entity, key))), Scope(context, resource, trash)),
            Take = keys.Count,
        }, context.CancellationToken));
        return found.ToDictionary(row => ValueCodec.WriteKey(row[..^1]), row => TitleText(row[^1]));
    }

    private static string? TitleText(object? value) => ValueCodec.ToJson(value)?.ToString() is { Length: > 0 } text ? text : null;

    /// <summary>A removed record cannot be looked up, so the rules are checked on its last values. When that is not possible, it stays hidden.</summary>
    private bool IsInScope(KalvatoContext context, ResourceDefinition resource, HistoryRow row)
    {
        if (HasTenants && row.Tenant != context.TenantKey && Panel.Tenants!.Filter(resource.Entity, context.TenantKey) is not null)
        {
            return false;
        }

        return RuleScope(context, resource) is not { } scope || Fits(resource, row, scope);
    }

    /// <summary>Checks a condition on the values in the history. When some are missing, the answer is no.</summary>
    private static bool Fits(ResourceDefinition resource, HistoryRow row, Filter condition)
    {
        var values = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        foreach (var (path, sides) in row.Data.Values.Where(item => item.Value.Length == 2))
        {
            if (DataPath.TryResolve(resource.Entity, path)?.Property is { } property && HistoryData.TryRead(sides[row.Kind == HistoryKind.Removed ? 0 : 1], property, out var value))
            {
                values[path] = value;
            }
        }

        try
        {
            return condition.Paths.All(values.ContainsKey) && condition.Matches(path => values[path]);
        }
        catch (NotSupportedException)
        {
            return false;
        }
    }

    private async Task<HistoryEntry> EntryAsync(
        KalvatoContext context, ResourceDefinition resource, List<HistoryRow> change, HistoryRow? main, IReadOnlyList<HistoryItem> items, IReadOnlyList<HistoryField> fields, string? current,
        bool canRestore)
    {
        var first = change[0];
        var key = main?.Key ?? first.ParentKey!;
        return new HistoryEntry
        {
            Id = first.Id.ToString(CultureInfo.InvariantCulture),
            Kind = main?.Kind ?? HistoryKind.Updated,
            Origin = first.Origin,
            User = first.UserName,
            At = first.CreatedAt,
            Key = key,
            Title = main is not null && (TitleOf(resource, main) ?? current) is { } title && await AllVisibleAsync(context, resource.Entity, [resource.TitlePath]) ? title : key,
            Fields = fields,
            Items = items,
            CanRestore = canRestore,
        };
    }

    /// <summary>The name that a record had, read the way this resource names its records. Another panel may have called it by a value that is not shown here.</summary>
    private string? TitleOf(ResourceDefinition resource, HistoryRow row)
    {
        if (row.Panel == Panel.Name && resource.TitlePath == (Panel.Find(resource.Entity)?.TitlePath ?? ResourceDefinition.DefaultTitle(resource.Entity)))
        {
            return row.Title;
        }

        return row.Data.Values.TryGetValue(resource.TitlePath, out var sides) && sides.Length == 2
            && sides[row.Kind == HistoryKind.Removed ? 0 : 1].ToString() is { Length: > 0 } text ? text : null;
    }

    private async Task<HistoryItem?> DescribeItemAsync(
        KalvatoContext context, ResourceDefinition resource, bool opensForm, HistoryRow row, TitleReader titles, IDataSession? session = null)
    {
        if (EntityOf(resource, row.Entity) is not { } entity)
        {
            return null;
        }

        var navigation = resource.Entity.Navigations.FirstOrDefault(navigation => navigation.Target == entity && navigation.Kind == NavigationKind.Collection);
        var field = navigation is null ? null : resource.Form.Find(navigation.Name);
        var known = resource.Relations.Find(relation => relation.Navigation.Target == entity)?.Related ?? Panel.Find(entity);
        var inner = opensForm && field is not null && IsAlwaysShown(field) ? field.Items : null;
        if (known is null && inner is null)
        {
            // No page here shows these records.
            return null;
        }

        var owner = known ?? new ResourceDefinition(entity, resource.Provider, Names.Slug(entity.Name));
        if (!await CanAsync(context, owner, Ability.View) || (RuleScope(context, owner) is not null && !IsInScope(context, owner, row)))
        {
            return null;
        }

        var shown = known is null ? new ShownValues() : ShownBy(known, (await FormReaderAsync(context, known, [row], session))(row));
        if (inner is not null)
        {
            AddForm(shown, inner);
        }

        var fields = await FieldsAsync(context, owner, shown, row, titles, navigation);
        var label = field?.Label ?? resource.Relations.Find(relation => relation.Navigation == navigation)?.Label ?? owner.PluralLabel;
        var title = shown.Paths.Contains(owner.TitlePath) && TitleOf(owner, row) is { } text && await AllVisibleAsync(context, entity, [owner.TitlePath]) ? text : row.Key;
        return fields.Count == 0 && row.Kind == HistoryKind.Updated ? null : new HistoryItem(label, title, row.Kind, fields);
    }

    /// <summary>Finds the entity of a row by following the links of the resource.</summary>
    private EntityModel? EntityOf(ResourceDefinition resource, string name)
    {
        var seen = new HashSet<EntityModel> { resource.Entity };
        var queue = new Queue<EntityModel>(seen);
        while (queue.TryDequeue(out var entity))
        {
            if (HistoryRow.NameOf(entity) == name)
            {
                return entity;
            }

            foreach (var navigation in entity.Navigations.Where(navigation => navigation is { Kind: NavigationKind.Collection, IsOwned: false } && seen.Add(navigation.Target)))
            {
                queue.Enqueue(navigation.Target);
            }
        }

        return null;
    }

    /// <summary>The values that the resource shows and that this user may see.</summary>
    private async Task<IReadOnlyList<HistoryField>> FieldsAsync(KalvatoContext context, ResourceDefinition resource, ShownValues shown, HistoryRow row, TitleReader titles, NavigationModel? parent)
    {
        var entity = resource.Entity;
        var fields = new List<HistoryField>();
        foreach (var (path, sides) in row.Data.Values.Where(item => shown.Paths.Contains(item.Key)).OrderBy(item => Position(resource, item.Key)))
        {
            if (DataPath.TryResolve(entity, path) is not { Property: { } property } known || property.IsKey || parent?.TargetKey.Contains(property.Name) == true
                || (property == resource.SoftDelete && row.Kind != HistoryKind.Updated) || property == Panel.Tenants?.OwnKey(entity) || !await CanSeeAsync(context, entity, known))
            {
                continue;
            }

            if (entity.Navigations.FirstOrDefault(navigation => navigation is { HoldsForeignKey: true, LocalKey.Count: 1 } && navigation.LocalKey[0] == property.Name
                && navigation.TargetKey.SequenceEqual(navigation.Target.Key)) is { } link && sides.Length == 2)
            {
                if (Panel.Find(link.Target) is { } target && !await CanAsync(context, target, Ability.View))
                {
                    continue;
                }

                if (shown.Links.Contains(link.Name))
                {
                    var label = resource.Form.Find(link.Name)?.Label ?? Names.Label(link.Name);
                    fields.Add(new HistoryField(path, label, DisplayKind.Text, "text", null, null, null, titles.Ask(resource, link, Key(sides[0])), titles.Ask(resource, link, Key(sides[1])), false));
                    continue;
                }
            }

            var column = resource.Entries.Concat(resource.Table.Columns).FirstOrDefault(column => column.Name.Equals(path, StringComparison.OrdinalIgnoreCase)) ?? Defaults.Column(resource, known);
            fields.Add(new HistoryField(
                path, LabelOf(resource, path), column.Kind, TypeName(property.Type), column.Currency, column.Decimals, column.Choices ?? resource.Form.Find(path)?.Choices,
                sides.Length == 2 ? sides[0] : null, sides.Length == 2 ? sides[1] : null, sides.Length == 0));
        }

        foreach (var (name, sides) in row.Data.Links.Where(item => shown.Links.Contains(item.Key)))
        {
            if (entity.FindNavigation(name) is { } link && (Panel.Find(link.Target) is not { } target || await CanAsync(context, target, Ability.View)) && sides[0].Count + sides[1].Count > 0)
            {
                var label = resource.Form.Find(name)?.Label ?? resource.Relations.Find(relation => relation.Navigation.Name == name)?.Label ?? Names.Label(name);
                fields.Add(new HistoryField(name, label, DisplayKind.Text, "text", null, null, null,
                    sides[0].Take(50).Select(key => titles.Ask(resource, link, key)).ToList(), sides[1].Take(50).Select(key => titles.Ask(resource, link, key)).ToList(), false));
            }
        }

        return fields;

        static string? Key(JsonElement value) => value.ValueKind == JsonValueKind.Null ? null : ValueCodec.WriteKey([value.ToString()]);
    }

    private static int Position(ResourceDefinition resource, string path)
    {
        var index = resource.Form.Fields.FindIndex(field => field.Name.Equals(path, StringComparison.OrdinalIgnoreCase) || field.Writes.Contains(path, StringComparer.OrdinalIgnoreCase));
        return index < 0 ? int.MaxValue : index;
    }

    /// <summary>A linked record whose name is looked up later, together with the others.</summary>
    private sealed record Wanted(EntityModel Entity, string Key);

    /// <summary>Loads the names of linked records once for a whole page.</summary>
    private sealed class TitleReader(PanelEngine engine, KalvatoContext context)
    {
        private readonly Dictionary<EntityModel, (ResourceDefinition Resource, NavigationModel Navigation, HashSet<string> Keys)> _wanted = [];
        private readonly Dictionary<Wanted, string> _titles = [];

        public object? Ask(ResourceDefinition resource, NavigationModel navigation, string? key)
        {
            if (key is null)
            {
                return null;
            }

            if (!_wanted.TryGetValue(navigation.Target, out var found))
            {
                _wanted[navigation.Target] = found = (resource, navigation, []);
            }

            found.Keys.Add(key);
            return new Wanted(navigation.Target, key);
        }

        public async Task FillAsync()
        {
            foreach (var (entity, (resource, navigation, keys)) in _wanted)
            {
                foreach (var chunk in keys.Chunk(200))
                {
                    foreach (var option in await engine.OptionsAsync(context, resource, navigation, null, chunk))
                    {
                        _titles[new(entity, option.Value)] = option.Label;
                    }
                }
            }
        }

        public HistoryEntry Apply(HistoryEntry entry) => entry with
        {
            Fields = [.. entry.Fields.Select(Apply)],
            Items = [.. entry.Items.Select(item => item with { Fields = [.. item.Fields.Select(Apply)] })],
        };

        private HistoryField Apply(HistoryField field) => field with { Old = Show(field.Old), New = Show(field.New) };

        private object? Show(object? value) => value switch
        {
            Wanted wanted => _titles.GetValueOrDefault(wanted, wanted.Key),
            List<object?> list => list.Select(Show).ToList(),
            _ => value,
        };
    }
}
