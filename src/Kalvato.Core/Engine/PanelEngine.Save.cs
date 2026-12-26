using System.ComponentModel.DataAnnotations;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Kalvato.Actions;
using Kalvato.Data;
using Kalvato.Forms;
using Kalvato.History;
using Kalvato.Languages;
using Kalvato.Resources;

namespace Kalvato.Engine;

/// <summary>Which records a request is about, when deleted records are kept.</summary>
internal enum Trash
{
    /// <summary>Only records that are not deleted.</summary>
    Hide,

    /// <summary>Only deleted records.</summary>
    Only,

    /// <summary>Both.</summary>
    Both,
}

public sealed partial class PanelEngine
{
    /// <summary>The most records that one request can change.</summary>
    internal const int BulkLimit = 10_000;

    /// <summary>Adds a record, or changes one, and returns its key.</summary>
    /// <param name="context">Who is asking.</param>
    /// <param name="view">The list that the record belongs to.</param>
    /// <param name="key">The record to change. Null to add one.</param>
    /// <param name="request">The values.</param>
    public async Task<string> SaveAsync(KalvatoContext context, ResourceView view, string? key, SaveRequest request)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(view);
        ArgumentNullException.ThrowIfNull(request);
        var ability = key is null ? Ability.Create : Ability.Update;
        await RequireAsync(context, view.Resource, ability);
        return await RunAsync(context, view.Resource, true, async session =>
        {
            var form = view.Resource.Form;
            FormState state;
            if (key is null)
            {
                state = NewState(context, form, null);
            }
            else
            {
                await session.LockAsync(view.Resource.Entity, ValueCodec.ReadKey(view.Resource.Entity, key) ?? throw KalvatoException.NotFound(), context.CancellationToken);
                state = new FormState(context, form, FormMode.Edit, await LoadAsync(context, session, view, form, key, Ability.Update));
            }

            var errors = new Dictionary<string, string[]>();
            var before = form.Fields.ToDictionary(field => field.Name, field => state.Peek(field.Name));
            await ReadValuesAsync(view, form, state, request.Values, errors);
            await KeepLockedAsync(view, form, state, request.Values.Keys, before, errors);
            if (key is not null && request.Original is { } original)
            {
                await FindConflictsAsync(view, form, state, request.Values.Keys, original);
            }

            await ValidateAsync(session, view, form, state, key, errors, "");
            if (errors.Count > 0)
            {
                throw new KalvatoException(FailureReason.Invalid, "Check the marked fields.", errors);
            }

            if (key is not null && view.Resource.Table.Views.Find(item => item.Kind == ListViewKind.Tree) is { Path: { } above, Parent: { } parent } && state.HasChanged(above)
                && await IsLoopAsync(context, session, view.Resource, above, key, state.Peek(above)))
            {
                throw new KalvatoException(FailureReason.Invalid, "Check the marked fields.", new Dictionary<string, string[]>
                {
                    [(form.Find(parent.Name) ?? form.FindWriter(above))?.Name ?? ""] = ["A record cannot be below itself."],
                });
            }

            if (key is null && view.Resource.Table.OrderPath is { } place && form.Find(place) is null && !state.HasChanged(place))
            {
                state.Write(place, await LastPlaceAsync(context, session, view, place));
            }

            Protect(form, state);
            return await StoreAsync(session, view, state, key, recheck: true);
        });
    }

    /// <summary>Turns new passwords into what is stored. The checks before this saw the text that was typed.</summary>
    private static void Protect(FormDefinition form, FormState state)
    {
        foreach (var field in form.Fields)
        {
            if (field.Protect is { } protect && state.Peek(field.Name) is string { Length: > 0 } text && state.HasChanged(field.Name))
            {
                state.Write(field.Name, protect(text));
            }
        }
    }

    /// <summary>Runs an action, or deletes or restores records.</summary>
    /// <param name="context">Who is asking.</param>
    /// <param name="view">The list.</param>
    /// <param name="ability"><see cref="Ability.Delete"/>, <see cref="Ability.Restore"/> or <see cref="Ability.ForceDelete"/>.</param>
    /// <param name="request">The records.</param>
    public async Task<BulkResult> ChangeAsync(KalvatoContext context, ResourceView view, Ability ability, BulkRequest request)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(view);
        ArgumentNullException.ThrowIfNull(request);
        if (ability is not (Ability.Delete or Ability.Restore or Ability.ForceDelete))
        {
            throw new ArgumentOutOfRangeException(nameof(ability));
        }

        var resource = view.Resource;
        await RequireAsync(context, resource, ability);
        return await RunAsync(context, resource, true, async session =>
        {
            var trash = ability == Ability.Delete ? Trash.Hide : Trash.Only;
            var (keys, skipped) = await SelectAsync(context, session, view, request, RecordCondition(context, resource, ability), trash);
            foreach (var key in keys)
            {
                await RemoveAsync(context, session, view, key, ability, trash);
            }

            return new BulkResult(keys.Count, skipped);
        });
    }

    /// <summary>Runs an action.</summary>
    public async Task<BulkResult> RunActionAsync(KalvatoContext context, ResourceView view, string name, BulkRequest request)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(view);
        ArgumentNullException.ThrowIfNull(request);
        var resource = view.Resource;
        var action = await FindActionAsync(context, resource, name);
        return await RunAsync(context, resource, true, async session =>
        {
            FormState? input = null;
            if (action.Form is { } form)
            {
                input = NewState(context, form, null);
                var errors = new Dictionary<string, string[]>();
                var before = form.Fields.ToDictionary(field => field.Name, field => input.Peek(field.Name));
                var values = request.Values ?? new Dictionary<string, JsonElement>();
                await ReadValuesAsync(view, form, input, values, errors);
                await KeepLockedAsync(view, form, input, values.Keys, before, errors);
                await ValidateAsync(session, view, form, input, null, errors, "");
                if (errors.Count > 0)
                {
                    throw new KalvatoException(FailureReason.Invalid, "Check the marked fields.", errors);
                }
            }

            IReadOnlyList<string> keys = [];
            var skipped = 0;
            if (request.Keys is { Count: > 0 } || request.All is not null)
            {
                (keys, skipped) = await SelectAsync(context, session, view, request, action.Condition?.Invoke(context), Trash.Hide);
            }
            else if (action.NeedsRecord)
            {
                throw KalvatoException.Invalid("Select at least one record.");
            }

            var rows = new List<ActionRow>();
            foreach (var key in keys)
            {
                await session.LockAsync(resource.Entity, ValueCodec.ReadKey(resource.Entity, key)!, context.CancellationToken);
                var state = new FormState(context, resource.Form, FormMode.Edit, await LoadAsync(context, session, view, resource.Form, key, null));
                rows.Add(new ActionRow(
                    key,
                    state,
                    async () =>
                    {
                        // The code of the action decides what is allowed, so only the hooks run here.
                        await StoreAsync(session, view, state, key, recheck: false);
                        state.Accept();
                    },
                    () => RemoveAsync(context, session, view, key, Ability.Delete, Trash.Hide)));
            }

            var result = await action.Run!(new ActionRun(context, session, input, rows));
            return new BulkResult(keys.Count, skipped, result);
        });
    }

    /// <summary>Links records to the parent of a many-to-many list, or removes the links.</summary>
    public async Task<BulkResult> LinkAsync(KalvatoContext context, ResourceView view, IReadOnlyList<string> keys, bool link)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(view);
        ArgumentNullException.ThrowIfNull(keys);
        if (view is not { Via: { Navigation.Kind: NavigationKind.ManyToMany } via, ParentResource: { } parent })
        {
            throw KalvatoException.Invalid("Records can only be attached to a many-to-many list.");
        }

        if (keys.Count is 0 or > 1000)
        {
            throw KalvatoException.Invalid("Select between 1 and 1000 records.");
        }

        await RequireAsync(context, parent, Ability.Update);
        return await RunAsync(context, view.Resource, true, async session =>
        {
            await RequireRecordAsync(context, session, new ResourceView(parent, null), via.Key, Ability.Update);

            // Attached records are looked up on their own, because they are not in this list yet.
            var source = link ? view with { Via = null } : view;
            var (found, skipped) = await SelectAsync(context, session, source, new BulkRequest { Keys = keys }, null, Trash.Hide);
            foreach (var key in found)
            {
                var target = ValueCodec.ReadKey(view.Resource.Entity, key)!;
                await (link ? session.LinkAsync(via, target, context.CancellationToken) : session.UnlinkAsync(via, target, context.CancellationToken));
            }

            return new BulkResult(found.Count, skipped);
        });
    }

    /// <summary>Returns records that can be attached to a many-to-many list.</summary>
    public async Task<IReadOnlyList<OptionResult>> AttachOptionsAsync(KalvatoContext context, ResourceView view, string? search)
    {
        ArgumentNullException.ThrowIfNull(view);
        if (view is not { Via: { Navigation.Kind: NavigationKind.ManyToMany } via, ParentResource: { } parent })
        {
            throw KalvatoException.NotFound("There is nothing to attach here.");
        }

        await RequireAsync(context, parent, Ability.Update);
        return await OptionsAsync(context, parent, via.Navigation, search);
    }

    /// <summary>Checks that a stored file belongs to a value this user can see, and returns its name.</summary>
    /// <param name="context">Who is asking.</param>
    /// <param name="view">The list that the record belongs to.</param>
    /// <param name="key">The record.</param>
    /// <param name="field">The field that holds the file.</param>
    /// <param name="file">Which file, when the field holds several.</param>
    public async Task<string> FileAsync(KalvatoContext context, ResourceView view, string key, string field, string? file = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(view);
        var resource = view.Resource;
        var isSetting = Panel.Settings.Contains(resource);
        var upload = resource.Form.Find(field) is { HoldsFiles: true, Path: not null } found ? found : null;

        // A page can show a file that its own form does not upload, for example when another panel does that.
        var column = resource.Entries.Concat(resource.Table.Columns).FirstOrDefault(column => column.Path is not null && column.Name.Equals(field, StringComparison.OrdinalIgnoreCase)
            && (upload is not null || column.Kind is DisplayKind.File or DisplayKind.Image or DisplayKind.Avatar or DisplayKind.Files or DisplayKind.Images));
        if ((upload?.Path ?? column?.Path) is not { } path || !await CanSeeAsync(context, resource.Entity, path)
            || (column is null && !isSetting && !await OpensFormAsync(context, resource, key)))
        {
            throw KalvatoException.NotFound("This file does not exist.");
        }

        object?[] row = isSetting
            ? [SettingsValues(resource, (await StoredSettingsAsync(context.Services, resource.Name, context.TenantKey, context.CancellationToken))?.Data).GetValueOrDefault(path.Text)]
            : await FindAsync(context, view, key, [path.Text]);
        var hasSeveral = upload is not null ? upload.HoldsTexts : column!.Kind is DisplayKind.Files or DisplayKind.Images;
        var files = upload?.Kind == FieldKind.Blocks ? BlockFiles(upload, row[0]) : hasSeveral ? FieldCodec.Texts(row[0]) : row[0] is string { Length: > 0 } single ? [single] : [];
        return (file is null || (upload?.IsUpload != false && !hasSeveral) ? files.FirstOrDefault() : files.FirstOrDefault(item => item == file)) is { } name ? name : throw KalvatoException.NotFound("This file does not exist.");
    }

    /// <summary>Loads every value that a form, a rule or a hook may ask for.</summary>
    private async Task<IReadOnlyDictionary<string, object?>> LoadAsync(
        KalvatoContext context, IDataSession session, ResourceView view, FormDefinition form, string key, Ability? ability, Trash trash = Trash.Hide)
    {
        var resource = view.Resource;
        var entity = resource.Entity;
        var ids = ValueCodec.ReadKey(entity, key) ?? throw KalvatoException.NotFound();
        string[] paths =
        [
            .. entity.Properties.Where(property => property.Type != typeof(byte[]) || property.IsKey).Select(property => property.Name),
            .. entity.Navigations.Where(navigation => navigation.IsOwned).SelectMany(navigation => navigation.Target.Properties.Select(property => $"{navigation.Name}.{property.Name}")),
        ];
        var rows = await session.ListAsync(
            new EntityQuery(entity) { Select = paths, Filter = Filter.All(KeyFilter(entity, ids), Scope(context, resource, trash)), Via = view.Via, Take = 1 }, context.CancellationToken);
        if (rows.Count == 0)
        {
            throw KalvatoException.NotFound();
        }

        if (ability is { } needed)
        {
            await RequireRecordAsync(context, session, view, ids, needed, trash);
        }

        var values = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        for (var index = 0; index < paths.Length; index++)
        {
            values[paths[index]] = rows[0][index];
        }

        foreach (var field in form.Fields.Where(field => field.Navigation is not null))
        {
            values[field.Name] = await LoadLinkAsync(context, session, view, field, ids, values);
        }

        return values;
    }

    private async Task<object?> LoadLinkAsync(
        KalvatoContext context, IDataSession session, ResourceView view, FieldDefinition field, IReadOnlyList<object> ids, IReadOnlyDictionary<string, object?> values)
    {
        var navigation = field.Navigation!;
        if (navigation.Kind == NavigationKind.Reference)
        {
            var key = navigation.LocalKey.Select(name => values[name]).ToList();
            return key.Contains(null) ? null : ValueCodec.WriteKey(key);
        }

        var target = navigation.Target;
        var via = new LinkedFrom(view.Resource.Entity, ids, navigation);
        if (field.Kind != FieldKind.Repeater)
        {
            // Links to records that this user cannot see are left alone when the form is saved.
            var scope = ScopeOf(context, target);
            var linked = await session.ListAsync(
                new EntityQuery(target) { Select = target.Key, Filter = scope, Via = via, Sort = [.. target.Key.Select(name => new Sort(name))], Take = 1000 }, context.CancellationToken);
            return linked.Select(row => ValueCodec.WriteKey(row)).ToList();
        }

        string[] names = [.. field.Items!.Fields.SelectMany(item => item.Writes).Concat(field.OrderPath is { } order ? [order] : []).Distinct(StringComparer.OrdinalIgnoreCase)];
        var rows = await session.ListAsync(
            new EntityQuery(target)
            {
                Select = [.. target.Key, .. names],
                Filter = Scope(context, ItemView(view, field).Resource),
                Via = via,
                Sort = [.. field.OrderPath is null ? [] : new[] { new Sort(field.OrderPath) }, .. target.Key.Select(name => new Sort(name))],
                Take = 1000,
            },
            context.CancellationToken);
        return rows.Select(row =>
        {
            var item = new FormState(context, field.Items, FormMode.Edit, null);
            for (var index = 0; index < names.Length; index++)
            {
                item.Write(names[index], row[target.Key.Count + index]);
            }

            return new RepeaterItem(ValueCodec.WriteKey(row[..target.Key.Count]), ItemValues(field, item));
        }).ToList();
    }

    private static Dictionary<string, object?> ItemValues(FieldDefinition field, FormState item) =>
        field.Items!.Fields.SelectMany(child => child.Writes.Append(child.Name)).Concat(field.OrderPath is { } order ? [order] : []).Distinct(StringComparer.OrdinalIgnoreCase)
            .ToDictionary(name => name, item.Peek, StringComparer.OrdinalIgnoreCase);

    /// <summary>The database checks the rules, because a rule can also be about linked records.</summary>
    private async Task RequireRecordAsync(
        KalvatoContext context, IDataSession session, ResourceView view, IReadOnlyList<object> key, Ability ability, Trash trash = Trash.Hide)
    {
        var entity = view.Resource.Entity;
        if (RecordCondition(context, view.Resource, ability) is { } condition && await session.CountAsync(
            new EntityQuery(entity) { Filter = Filter.All(KeyFilter(entity, key), Scope(context, view.Resource, trash), condition), Via = view.Via }, 1, context.CancellationToken) == 0)
        {
            throw KalvatoException.Forbidden();
        }
    }

    /// <summary>Returns the keys that the user may change this way, and how many of the wanted records are left out.</summary>
    private async Task<(IReadOnlyList<string> Keys, int Skipped)> SelectAsync(
        KalvatoContext context, IDataSession session, ResourceView view, BulkRequest request, Filter? condition, Trash trash)
    {
        var entity = view.Resource.Entity;
        EntityQuery query;
        int wanted;
        if (request.All is { } list)
        {
            var columns = await VisibleAsync(context, view.Resource, view.Resource.Table.Columns);
            query = await QueryAsync(context, view, list with { GroupBy = null, Trashed = trash == Trash.Only }, columns);
            wanted = await session.CountAsync(query with { Sort = [] }, BulkLimit + 1, context.CancellationToken);
        }
        else
        {
            var keys = (request.Keys ?? []).Distinct(StringComparer.Ordinal).Select(key => ValueCodec.ReadKey(entity, key)).OfType<IReadOnlyList<object>>().ToList();
            if (keys.Count is 0 or > 1000)
            {
                throw KalvatoException.Invalid("Select between 1 and 1000 records.");
            }

            wanted = keys.Count;
            var isOne = entity.Key.Count == 1;
            query = new EntityQuery(entity)
            {
                Filter = Filter.All(
                    isOne ? Filter.Where(entity.Key[0], FilterOperator.In, keys.Select(key => key[0]).ToList()) : Filter.Any(keys.Select(key => KeyFilter(entity, key))),
                    Scope(context, view.Resource, trash)),
                Via = view.Via,
            };
        }

        if (wanted > BulkLimit)
        {
            throw KalvatoException.Invalid(Text.Get("This would change more than {count} records. Use a filter to select fewer.", ("count", BulkLimit)));
        }

        var rows = await session.ListAsync(
            query with { Select = entity.Key, Filter = Filter.All(query.Filter, condition), Sort = [.. entity.Key.Select(name => new Sort(name))], Take = BulkLimit }, context.CancellationToken);
        return rows.Count == 0 && wanted > 0
            ? throw (request.Keys is { Count: 1 } ? KalvatoException.NotFound("This record does not exist or you cannot change it.") : KalvatoException.Forbidden("You cannot change any of these records this way."))
            : (rows.Select(row => ValueCodec.WriteKey(row)).ToList(), Math.Max(0, wanted - rows.Count));
    }

    /// <summary>A field that is locked or hidden keeps its value, whatever was sent.</summary>
    private async Task KeepLockedAsync(
        ResourceView view, FormDefinition form, FormState state, IEnumerable<string> sent, IReadOnlyDictionary<string, object?> before, Dictionary<string, string[]> errors, string prefix = "")
    {
        foreach (var name in sent)
        {
            var field = form.Find(name)!;
            var old = before[field.Name];
            if (!await IsVisibleAsync(view, field, state))
            {
                state.Write(field.Name, old);
                errors.Remove(prefix + field.Name);
            }
            else if (await IsLockedAsync(view, field, state) && FieldCodec.Text(field, state.Peek(field.Name)) != FieldCodec.Text(field, old))
            {
                errors[prefix + field.Name] = ["You cannot change this value."];
            }
        }
    }

    /// <summary>Finds fields that this user changed and that someone else changed since the form was opened.</summary>
    private async Task FindConflictsAsync(
        ResourceView view, FormDefinition form, FormState state, IEnumerable<string> sent, IReadOnlyDictionary<string, JsonElement> original)
    {
        var opened = new Dictionary<string, JsonElement>(original, StringComparer.OrdinalIgnoreCase);
        var conflicts = new Dictionary<string, object?>();
        foreach (var name in sent)
        {
            var field = form.Find(name)!;
            if (!opened.TryGetValue(field.Name, out var seen))
            {
                continue;
            }

            var stored = await ShowAsync(view, field, state.Original(field.Name), state);
            var current = Node(stored);
            var mine = Node(await ShowAsync(view, field, state.Peek(field.Name), state));
            if (!JsonNode.DeepEquals(current, JsonNode.Parse(seen.ValueKind == JsonValueKind.Undefined ? "null" : seen.GetRawText())) && !JsonNode.DeepEquals(current, mine))
            {
                conflicts[field.Name] = stored;
            }
        }

        if (conflicts.Count > 0)
        {
            throw new KalvatoException(FailureReason.Conflict, "Someone else changed this record while you were editing it.") { Details = new { fields = conflicts } };
        }

        static JsonNode? Node(object? value) => JsonNode.Parse(JsonSerializer.Serialize(value));
    }

    private async Task ValidateAsync(
        IDataSession session, ResourceView view, FormDefinition form, FormState state, string? key, Dictionary<string, string[]> errors, string prefix)
    {
        var record = new Lazy<object?>(() => Materialize(form, state));
        foreach (var field in form.Fields)
        {
            var name = prefix + field.Name;
            if (errors.ContainsKey(name) || !await IsVisibleAsync(view, field, state))
            {
                continue;
            }

            var isLocked = await IsLockedAsync(view, field, state);
            if (!isLocked && await CheckAsync(session, view, form, field, state, key, record) is { } message)
            {
                errors[name] = [message];
                continue;
            }

            if (field.Kind == FieldKind.Blocks && !isLocked)
            {
                var index = 0;
                foreach (var (block, item) in BlockStates(field, state))
                {
                    await ValidateAsync(session, view, block.Form, item, null, errors, $"{name}.{index++}.");
                }
            }

            if (field.Kind == FieldKind.Repeater && !isLocked)
            {
                var items = view.Resource.Entity == form.Entity ? ItemView(view, field) : view;
                var index = 0;
                foreach (var (itemKey, item) in ItemStates(field, state))
                {
                    await ValidateAsync(session, items, field.Items!, item, itemKey, errors, $"{name}.{index++}.");
                }
            }
        }

        if (errors.Count > 0)
        {
            return;
        }

        if (record.Value is IValidatableObject validatable)
        {
            foreach (var result in validatable.Validate(new ValidationContext(validatable, state.Context.Services, null)).Where(result => result != ValidationResult.Success))
            {
                Add(result.MemberNames.FirstOrDefault() ?? "", [result.ErrorMessage ?? "This value is not valid."]);
            }
        }

        if (!IsInput(view, state))
        {
            foreach (var validator in view.Resource.Validators)
            {
                foreach (var (name, messages) in await validator(record.Value!, state.Context) ?? new Dictionary<string, string[]>())
                {
                    Add(name, messages);
                }
            }
        }

        void Add(string property, string[] messages)
        {
            // A message about a foreign key belongs to the field that sets it.
            var name = prefix + (form.Find(property) ?? form.FindWriter(property))?.Name;
            errors[name] = [.. errors.GetValueOrDefault(name) ?? [], .. messages];
        }
    }

    /// <summary>Checks one field and returns the first thing that is wrong.</summary>
    private async Task<string?> CheckAsync(
        IDataSession session, ResourceView view, FormDefinition form, FieldDefinition field, FormState state, string? key, Lazy<object?> record)
    {
        var context = state.Context;
        var value = state.Peek(field.Name);
        var isEmpty = value is null or "" || (value is System.Collections.ICollection { Count: 0 });
        var hasChanged = state.IsNew || FieldCodec.Text(field, value) != FieldCodec.Text(field, state.Original(field.Name));
        if (isEmpty && (field.IsRequired || field.RequiredWhen?.Invoke(state) == true) && field.Kind != FieldKind.Repeater)
        {
            return "This field is required.";
        }

        if (field.Kind == FieldKind.Repeater)
        {
            var count = (value as IReadOnlyList<RepeaterItem>)?.Count ?? 0;
            return count < Math.Max(field.MinItems, field.IsRequired ? 1 : 0) ? Text.Get("Add at least {count}.", ("count", Math.Max(field.MinItems, 1)))
                : count > field.MaxItems ? Text.Get("There can be at most {count}.", ("count", field.MaxItems)) : await RunChecksAsync();
        }

        if (isEmpty || !hasChanged)
        {
            return await RunChecksAsync();
        }

        if (value is string text)
        {
            // What is stored for a password has its own length.
            if (field.MaxLength is { } length && text.Length > length && field.Protect is null)
            {
                return field.HoldsTexts || field.Kind == FieldKind.Blocks ? "This is too much to save." : Text.Get("Use at most {count} characters.", ("count", length));
            }

            if (text.Length < field.MinLength)
            {
                return Text.Get("Use at least {count} characters.", ("count", field.MinLength));
            }

            if (CheckText(field, text) is { } wrong)
            {
                return wrong;
            }
        }

        if (field.HoldsTexts || field.Kind == FieldKind.Blocks)
        {
            var count = field.Kind == FieldKind.Blocks ? FieldCodec.ReadBlocks((string)value!).Count : FieldCodec.Texts(value).Count;
            if (count < field.MinItems || count > field.MaxItems)
            {
                return count < field.MinItems ? Text.Get("Add at least {count}.", ("count", field.MinItems)) : Text.Get("There can be at most {count}.", ("count", field.MaxItems));
            }
        }

        if (value is IConvertible and not string and not bool and not DateTime and not Enum)
        {
            var number = value is double or float ? (decimal)Math.Clamp(Convert.ToDouble(value, System.Globalization.CultureInfo.InvariantCulture), -7.9e27, 7.9e27)
                : Convert.ToDecimal(value, System.Globalization.CultureInfo.InvariantCulture);
            if (number < field.Min)
            {
                return Text.Get("Enter {count} or more.", ("count", field.Min));
            }

            if (number > field.Max)
            {
                return Text.Get("Enter {count} or less.", ("count", field.Max));
            }

            if (field.Step is { } step && (number - (field.Min ?? 0)) % step != 0)
            {
                return Text.Get("Use steps of {count}.", ("count", step));
            }
        }

        if (field.HasChoices && field.Navigation is null
            && (field.ChoicesWhen?.Invoke(state) ?? field.Choices) is { } choices)
        {
            var picked = field.HoldsTexts ? FieldCodec.Texts(value).Except(FieldCodec.Texts(state.Original(field.Name))) : [ValueCodec.ToJson(value)?.ToString() ?? ""];
            if (!picked.All(item => choices.Any(choice => ValueCodec.ToJson(choice.Value)?.ToString() == item)))
            {
                return "Pick from the list.";
            }
        }

        if (field.Navigation is { } navigation)
        {
            var old = (field.HoldsMany ? state.Original(field.Name) as IReadOnlyList<string> : null) ?? [];
            var added = (value as IReadOnlyList<string> ?? [(string)value!]).Except(old).Select(item => ValueCodec.ReadKey(navigation.Target, item)!).ToList();
            var scope = Filter.All(ScopeOf(context, navigation.Target), field.OptionsWhere?.Invoke(state));
            foreach (var chunk in added.Chunk(200))
            {
                var found = await session.CountAsync(
                    new EntityQuery(navigation.Target) { Filter = Filter.All(Filter.Any(chunk.Select(item => KeyFilter(navigation.Target, item))), scope) }, chunk.Length, context.CancellationToken);
                if (found < chunk.Length)
                {
                    return "Pick from the list.";
                }
            }
        }

        if (field is { IsUnique: true, Path.Navigations.Count: 0 } && !IsInput(view, state))
        {
            var entity = form.Entity;
            var other = key is null ? null : new FilterNot(KeyFilter(entity, ValueCodec.ReadKey(entity, key)!));
            if (await session.CountAsync(
                new EntityQuery(entity) { Filter = Filter.All(Filter.Where(field.Name, FilterOperator.Equal, value), other) }, 1, context.CancellationToken) > 0)
            {
                return "Another record already has this value.";
            }
        }

        if (field.Path is not null && FormDefaults.Member(form, field.Path) is { } member)
        {
            var validation = new ValidationContext(record.Value ?? new object(), context.Services, null) { MemberName = member.Name, DisplayName = field.Label };
            foreach (var attribute in member.GetCustomAttributes<ValidationAttribute>().Where(attribute => attribute is not (RequiredAttribute or RangeAttribute or MaxLengthAttribute)))
            {
                if (attribute.GetValidationResult(value, validation) is { } result)
                {
                    return result.ErrorMessage ?? "This value is not valid.";
                }
            }
        }

        return await RunChecksAsync();

        async Task<string?> RunChecksAsync()
        {
            foreach (var check in field.Checks)
            {
                if (await check(state) is { } message)
                {
                    return message;
                }
            }

            return null;
        }
    }

    /// <summary>Checks the shape of a text.</summary>
    private static string? CheckText(FieldDefinition field, string text)
    {
        if (field.Mask is { } mask && (text.Length != mask.Length || !text.Zip(mask).All(pair => pair.Second switch
        {
            '9' => char.IsAsciiDigit(pair.First),
            'a' => char.IsLetter(pair.First),
            '*' => char.IsLetterOrDigit(pair.First),
            var fixedPart => pair.First == fixedPart,
        })))
        {
            return Text.Get("Use the format {value}.", ("value", mask));
        }

        return field.Kind switch
        {
            FieldKind.Email when !System.Net.Mail.MailAddress.TryCreate(text, out var mail) || mail.Address != text => "Enter an email address.",
            FieldKind.Url when !Uri.TryCreate(text, UriKind.Absolute, out var address) || address.Scheme is not ("http" or "https") => "Enter an address that starts with https://.",
            FieldKind.Phone when text.Count(char.IsDigit) < 3 || !text.All(letter => char.IsDigit(letter) || " +-().,/#*x".Contains(letter)) => "Enter a phone number.",
            _ => null,
        };
    }

    /// <summary>The state of each record in a repeater, compared with what is stored.</summary>
    private static IEnumerable<(string? Key, FormState State)> ItemStates(FieldDefinition field, FormState state)
    {
        var stored = (state.Original(field.Name) as IReadOnlyList<RepeaterItem> ?? []).ToDictionary(item => item.Key!, StringComparer.Ordinal);
        foreach (var item in state.Peek(field.Name) as IReadOnlyList<RepeaterItem> ?? [])
        {
            var old = item.Key is null ? null : stored.GetValueOrDefault(item.Key);
            var child = new FormState(state.Context, field.Items!, old is null ? FormMode.Create : FormMode.Edit, old?.Values);
            foreach (var (name, value) in item.Values)
            {
                child.Write(name, value);
            }

            yield return (old is null ? null : item.Key, child);
        }
    }

    /// <summary>Builds an object of the developer's own class, for checks that need the whole record.</summary>
    private static object? Materialize(FormDefinition form, FormState state)
    {
        if (Sample(form.Type) is not { } record)
        {
            return null;
        }

        var paths = form.Entity.Properties.Select(property => property.Name)
            .Concat(form.Entity.Navigations.Where(navigation => navigation.IsOwned).SelectMany(navigation => navigation.Target.Properties.Select(property => $"{navigation.Name}.{property.Name}")));
        foreach (var path in paths)
        {
            if (state.Peek(path) is not { } value)
            {
                continue;
            }

            object? target = record;
            var parts = path.Split('.');
            foreach (var part in parts[..^1])
            {
                var step = target!.GetType().GetProperty(part);
                var next = step?.GetValue(target);
                if (next is null && step is { CanWrite: true })
                {
                    step.SetValue(target, next = Sample(step.PropertyType));
                }

                target = next;
                if (target is null)
                {
                    break;
                }
            }

            var property = target?.GetType().GetProperty(parts[^1]);
            if (property is { CanWrite: true } && (Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType).IsInstanceOfType(value))
            {
                property.SetValue(target, value);
            }
        }

        return record;
    }

    /// <summary>Writes a record with its links and inner records. Hooks run in the same transaction.</summary>
    private async Task<string> StoreAsync(IDataSession session, ResourceView view, FormState state, string? key, bool recheck)
    {
        var context = state.Context;
        var resource = view.Resource;
        var entity = resource.Entity;
        var isNew = key is null;
        if (isNew && view.Via is { Navigation.Kind: NavigationKind.Collection } parent)
        {
            var values = await ParentKeyAsync(context, session, parent);
            for (var index = 0; index < values.Count; index++)
            {
                state.Write(parent.Navigation.TargetKey[index], values[index]);
            }
        }

        if (isNew && Panel.Tenants is { } tenants && tenants.OwnKey(entity) is { } owner)
        {
            state.Write(owner.Name, ValueCodec.ReadKey(tenants.Entity, context.TenantKey ?? throw KalvatoException.Forbidden())![0]);
        }

        foreach (var hook in resource.BeforeSave)
        {
            await hook(state, session, key);
        }

        if (resource.Writer is { } writer && entity.IsReadOnly)
        {
            if (isNew)
            {
                key = ValueCodec.WriteKey([await writer.Create!(state, session, null)]);
            }
            else
            {
                await writer.Update!(state, session, key);
            }

            (session as RecordingSession)?.Note(
                entity, key!, isNew ? HistoryKind.Created : HistoryKind.Updated,
                state.Names.Where(name => entity.FindProperty(name) is not null).Select(name => (name, state.Original(name), state.Peek(name))),
                ValueCodec.ToJson(state.Peek(resource.TitlePath))?.ToString());
        }
        else
        {
            var changes = Changes(entity, state);
            Stamp(context, entity, state, changes);
            if (isNew)
            {
                key = ValueCodec.WriteKey(await session.InsertAsync(entity, changes, false, context.CancellationToken));
            }
            else if (changes.Count > 0 && !await session.UpdateAsync(entity, ValueCodec.ReadKey(entity, key!)!, changes, context.CancellationToken))
            {
                throw KalvatoException.NotFound();
            }
        }

        var ids = ValueCodec.ReadKey(entity, key!)!;
        if (isNew && view.Via is { Navigation.Kind: NavigationKind.ManyToMany } via)
        {
            await session.LinkAsync(via, ids, context.CancellationToken);
        }

        foreach (var field in resource.Form.Fields.Where(field => field.HoldsMany))
        {
            var from = new LinkedFrom(entity, ids, field.Navigation!);
            await (field.Kind == FieldKind.Repeater ? StoreItemsAsync(session, view, field, state, from) : StoreLinksAsync(session, field, state, from));
        }

        foreach (var hook in resource.AfterSave)
        {
            await hook(state, session, key);
        }

        // A user who only sees their own records must not hand one to somebody else, or add one they cannot see.
        if (recheck && await session.CountAsync(
            new EntityQuery(entity) { Filter = Filter.All(KeyFilter(entity, ids), Scope(context, resource), isNew ? RecordCondition(context, resource, Ability.Create) : null) },
            1, context.CancellationToken) == 0)
        {
            throw KalvatoException.Forbidden("You are not allowed to save these values.");
        }

        return key!;
    }

    private static async Task StoreLinksAsync(IDataSession session, FieldDefinition field, FormState state, LinkedFrom from)
    {
        var old = state.Original(field.Name) as IReadOnlyList<string> ?? [];
        var now = state.Peek(field.Name) as IReadOnlyList<string> ?? [];
        foreach (var key in old.Except(now))
        {
            await session.UnlinkAsync(from, ValueCodec.ReadKey(from.Navigation.Target, key)!, state.Context.CancellationToken);
        }

        foreach (var key in now.Except(old))
        {
            await session.LinkAsync(from, ValueCodec.ReadKey(from.Navigation.Target, key)!, state.Context.CancellationToken);
        }
    }

    private async Task StoreItemsAsync(IDataSession session, ResourceView view, FieldDefinition field, FormState state, LinkedFrom from)
    {
        var context = state.Context;
        var items = ItemView(view, field) with { Via = from };
        var states = ItemStates(field, state).ToList();
        var recorder = session as RecordingSession;
        var outer = recorder?.Parent;
        if (recorder is not null)
        {
            recorder.Parent = outer ?? (from.Parent, ValueCodec.WriteKey(from.Key));
        }

        var kept = states.Select(item => item.Key).OfType<string>().ToHashSet(StringComparer.Ordinal);
        foreach (var old in (state.Original(field.Name) as IReadOnlyList<RepeaterItem> ?? []).Where(item => !kept.Contains(item.Key!)))
        {
            await RequireAsync(context, items.Resource, Ability.Delete);
            await RequireRecordAsync(context, session, items, ValueCodec.ReadKey(items.Resource.Entity, old.Key!)!, Ability.Delete);
            await RemoveAsync(context, session, items, old.Key!, Ability.Delete, Trash.Hide);
        }

        var position = 0;
        foreach (var (key, item) in states)
        {
            position++;
            if (field.OrderPath is { } order)
            {
                item.Write(order, ValueCodec.TryRead(position, field.Navigation!.Target.FindProperty(order)!, out var place) ? place : position);
            }

            if (key is not null && (field.OrderPath is null || !item.HasChanged(field.OrderPath)) && field.Items!.Fields.TrueForAll(child => FieldCodec.Text(child, item.Peek(child.Name)) == FieldCodec.Text(child, item.Original(child.Name))))
            {
                continue;
            }

            await RequireAsync(context, items.Resource, key is null ? Ability.Create : Ability.Update);
            var whole = item;
            if (key is not null)
            {
                // Hooks of the inner record may ask for values that are not in the repeater.
                whole = new FormState(context, field.Items!, FormMode.Edit, await LoadAsync(context, session, items, field.Items!, key, Ability.Update));
                foreach (var child in field.Items!.Fields)
                {
                    whole.Write(child.Name, item.Peek(child.Name));
                }
            }

            if (field.OrderPath is not null)
            {
                whole.Write(field.OrderPath, item.Peek(field.OrderPath));
            }


            await StoreAsync(session, items, whole, key, recheck: true);
        }

        if (recorder is not null)
        {
            recorder.Parent = outer;
        }
    }

    private static async Task<IReadOnlyList<object?>> ParentKeyAsync(KalvatoContext context, IDataSession session, LinkedFrom via)
    {
        if (via.Navigation.LocalKey.SequenceEqual(via.Parent.Key))
        {
            return via.Key;
        }

        var rows = await session.ListAsync(
            new EntityQuery(via.Parent) { Select = via.Navigation.LocalKey, Filter = KeyFilter(via.Parent, via.Key), Take = 1 }, context.CancellationToken);
        return rows.Count == 1 ? rows[0] : throw KalvatoException.NotFound();
    }

    /// <summary>The values to write: everything that is set for a new record, and only what changed for an existing one.</summary>
    private static Dictionary<string, object?> Changes(EntityModel entity, FormState state)
    {
        var changes = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var name in state.Names)
        {
            if (entity.FindNavigation(name) is not null || DataPath.TryResolve(entity, name) is not { Property: { IsReadOnly: false } property } path || path.Navigations.Any(step => !step.IsOwned))
            {
                continue;
            }

            var value = state.Peek(name);
            if (state.IsNew ? value is not null || (property.IsNullable && !property.IsGenerated) : state.HasChanged(name) && !property.IsKey)
            {
                // An empty text is not the same as no text for a column that must have a value.
                changes[path.Text] = value ?? (property is { IsNullable: false } && property.Type == typeof(string) ? "" : null);
            }
        }

        // A new object in C# starts with values such as zero. A new row does the same, whichever provider writes it.
        if (state.IsNew)
        {
            var sample = Sample(state.Form.Type);
            foreach (var property in entity.Properties.Where(property => property is { IsNullable: false, IsGenerated: false, IsReadOnly: false, IsKey: false }))
            {
                var isLink = entity.Navigations.Any(navigation => navigation.HoldsForeignKey && navigation.LocalKey.Contains(property.Name));
                if (!changes.ContainsKey(property.Name) && !isLink
                    && (DatabaseValue.Read(sample?.GetType().GetProperty(property.Name)?.GetValue(sample), property.Type) ?? (Defaults.IsNumber(property.Type) || property.Type == typeof(bool) ? Activator.CreateInstance(property.Type) : null)) is { } value
                    && property.Type.IsInstanceOfType(value) && !Defaults.IsDate(property.Type))
                {
                    changes[property.Name] = value;
                }
            }
        }

        return changes;
    }

    /// <summary>Fills in when a record was added or changed, unless something else already did.</summary>
    private static void Stamp(KalvatoContext context, EntityModel entity, FormState state, Dictionary<string, object?> changes)
    {
        if (!state.IsNew && changes.Count == 0)
        {
            return;
        }

        foreach (var property in entity.Properties.Where(property => !property.IsReadOnly && !changes.ContainsKey(property.Name)))
        {
            if (state.IsNew && property is { IsKey: true, IsGenerated: false } && property.Type == typeof(Guid))
            {
                changes[property.Name] = Guid.NewGuid();
                state.Write(property.Name, changes[property.Name]);
                continue;
            }

            if (state.IsNew ? !property.IsGenerated && (FormDefaults.IsCreated(property) || (FormDefaults.IsUpdated(property) && !property.IsNullable)) : FormDefaults.IsUpdated(property))
            {
                changes[property.Name] = Now(context, property);
                state.Write(property.Name, changes[property.Name]);
            }
        }
    }

    private static object? Now(KalvatoContext context, PropertyModel property)
    {
        var now = (context.Services.GetService(typeof(TimeProvider)) as TimeProvider ?? TimeProvider.System).GetUtcNow();

        // PostgreSQL keeps microseconds. Rounding here keeps a value the same after it is read back.
        now = now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMillisecond));
        object value = property.Type == typeof(DateTimeOffset) ? now : property.Type == typeof(DateOnly) ? DateOnly.FromDateTime(now.UtcDateTime) : now.UtcDateTime;
        return ValueCodec.TryRead(value, property, out var read) ? read : value;
    }

    /// <summary>Deletes or restores one record. The caller has already checked that the user may do so.</summary>
    private async Task RemoveAsync(KalvatoContext context, IDataSession session, ResourceView view, string key, Ability ability, Trash trash)
    {
        var resource = view.Resource;
        var entity = resource.Entity;
        var ids = ValueCodec.ReadKey(entity, key)!;
        await session.LockAsync(entity, ids, context.CancellationToken);
        var state = new FormState(context, resource.Form, FormMode.Edit, await LoadAsync(context, session, view, resource.Form, key, null, trash));
        if (ability == Ability.Restore)
        {
            await session.UpdateAsync(entity, ids, new Dictionary<string, object?> { [resource.SoftDelete!.Name] = resource.SoftDelete.Type == typeof(bool) ? false : null }, context.CancellationToken);
            return;
        }

        foreach (var hook in resource.BeforeDelete)
        {
            await hook(state, session, key);
        }

        if (resource.Writer is { } writer && entity.IsReadOnly)
        {
            await writer.Delete!(state, session, key);
            (session as RecordingSession)?.Note(
                entity, key, HistoryKind.Removed, state.Names.Where(name => entity.FindProperty(name) is not null).Select(name => (name, state.Original(name), (object?)null)),
                ValueCodec.ToJson(state.Peek(resource.TitlePath))?.ToString());
        }
        else if (ability == Ability.Delete && resource.SoftDelete is { } mark)
        {
            await session.UpdateAsync(entity, ids, new Dictionary<string, object?> { [mark.Name] = mark.Type == typeof(bool) ? true : Now(context, mark) }, context.CancellationToken);
        }
        else
        {
            await session.DeleteAsync(entity, ids, context.CancellationToken);
        }
    }

    private static Filter? TrashFilter(ResourceDefinition resource, Trash trash) => (resource.SoftDelete, trash) switch
    {
        (null, Trash.Only) => Filter.Never,
        (null, _) or (_, Trash.Both) => null,
        ({ } mark, _) when mark.Type == typeof(bool) => Filter.Where(mark.Name, trash == Trash.Only ? FilterOperator.Equal : FilterOperator.NotEqual, true),
        ({ } mark, _) => Filter.Where(mark.Name, trash == Trash.Only ? FilterOperator.IsNotNull : FilterOperator.IsNull),
    };
}
