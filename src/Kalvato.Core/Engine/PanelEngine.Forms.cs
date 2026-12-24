using System.Text.Json;
using Kalvato.Actions;
using Kalvato.Data;
using Kalvato.Forms;
using Kalvato.Languages;
using Kalvato.Resources;

namespace Kalvato.Engine;

public sealed partial class PanelEngine
{
    /// <summary>Returns a form with its values. After a change, it returns the new state of every field.</summary>
    public async Task<FormSchema> FormAsync(KalvatoContext context, ResourceView view, FormRequest request)
    {
        (view, var form, var state) = await OpenFormAsync(context, view, request);
        if (request.Values is not null)
        {
            // Half-typed values are normal here. Saving is what checks them.
            await ReadValuesAsync(view, form, state, request.Values, []);
        }

        if (request.Changed is { } changed && form.Find(changed)?.Changed is { } run)
        {
            await run(state);
        }

        return await DescribeFormAsync(view, form, state);
    }

    /// <summary>Returns records to pick from in a form field.</summary>
    public async Task<IReadOnlyList<OptionResult>> FieldOptionsAsync(KalvatoContext context, ResourceView view, FormRequest request)
    {
        (view, var form, var state) = await OpenFormAsync(context, view, request);
        if (request.Values is not null)
        {
            await ReadValuesAsync(view, form, state, request.Values, []);
        }

        var field = form.Find(request.Field ?? "");
        if (field?.Navigation is not { } navigation || !await IsVisibleAsync(view, field, state))
        {
            throw KalvatoException.NotFound("There is nothing to pick from here.");
        }

        return await OptionsAsync(context, view.Resource, navigation, request.Search, request.Keys, request.Keys is null ? field.OptionsWhere?.Invoke(state) : null);
    }

    /// <summary>Finds an upload field, so that the file can be checked against its rules.</summary>
    public async Task<UploadTarget> UploadFieldAsync(KalvatoContext context, ResourceView view, FormRequest request)
    {
        (view, var form, var state) = await OpenFormAsync(context, view, request);
        var field = form.Find(request.Field ?? "");

        // Whether the field is shown can depend on values that are not saved yet. Saving checks that again.
        return field is { IsUpload: true } && await IsVisibleAsync(view, field, state, always: true) && !field.IsReadOnly
            ? new UploadTarget(field, Extensions(field), $"{form.Entity.Name}.{field.Name}")
            : throw KalvatoException.NotFound("There is no upload field with this name.");
    }

    private async Task<(ResourceView View, FormDefinition Form, FormState State)> OpenFormAsync(KalvatoContext context, ResourceView view, FormRequest request)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(view);
        ArgumentNullException.ThrowIfNull(request);
        var form = view.Resource.Form;
        var mode = request.Key is null ? FormMode.Create : FormMode.Edit;
        IReadOnlyDictionary<string, object?>? original = null;
        if (request.Action is { } name)
        {
            form = (await FindActionAsync(context, view.Resource, name)).Form ?? throw KalvatoException.NotFound("This action has no form.");
            mode = FormMode.Create;
        }
        else
        {
            await RequireAsync(context, view.Resource, mode == FormMode.Create ? Ability.Create : Ability.Update);
            if (request.CopyOf is not null && !view.Resource.CanDuplicate)
            {
                throw KalvatoException.Forbidden();
            }

            if (Panel.Settings.Contains(view.Resource))
            {
                original = SettingsValues(view.Resource, (await StoredSettingsAsync(context.Services, view.Resource.Name, context.TenantKey, context.CancellationToken))?.Data);
                mode = FormMode.Edit;
            }
            else if ((request.Key ?? request.CopyOf) is { } key)
            {
                original = await RunAsync(context, view.Resource, false, session =>
                    LoadAsync(context, session, view, form, key, request.Key is null ? null : Ability.Update));
            }
        }

        if (request.Nested is { } nested)
        {
            // The form of a block is called "field:block".
            var parts = nested.Split(':');
            var field = form.Find(parts[0]);
            if (parts.Length == 2 && field?.Blocks.FirstOrDefault(block => block.Name == parts[1]) is { } block && await IsVisibleAsync(view, field, NewState(context, form, null), always: true))
            {
                return (view, block.Form, NewState(context, block.Form, null));
            }

            if (field?.Items is null || !await IsVisibleAsync(view, field, NewState(context, form, null), always: true))
            {
                throw KalvatoException.NotFound("This form does not exist.");
            }

            return (ItemView(view, field), field.Items, NewState(context, field.Items, null));
        }

        return (view, form, mode == FormMode.Edit ? new FormState(context, form, mode, original) : NewState(context, form, original));
    }

    /// <summary>Starts a new record with the defaults, or with the values of the record that is copied.</summary>
    private static FormState NewState(KalvatoContext context, FormDefinition form, IReadOnlyDictionary<string, object?>? copyOf)
    {
        var state = new FormState(context, form, FormMode.Create, null);
        var sample = Sample(form.Type);
        foreach (var field in form.Fields)
        {
            if (copyOf is not null && !field.IsUnique && field.Property?.IsKey != true && field.Kind != FieldKind.Password)
            {
                var value = copyOf.GetValueOrDefault(field.Name);
                state.Write(field.Name, value is IReadOnlyList<RepeaterItem> items ? items.Select(item => item with { Key = null }).ToList() : value);
            }
            else if (field.Default is not null)
            {
                state.Write(field.Name, field.Default(context) switch
                {
                    { } value when field.Property is not null => ValueCodec.TryRead(value, field.Property, out var read) ? read : value,
                    { } value => value.ToString(),
                    null => null,
                });
            }
            else if (field.Property is { } property && sample is not null && FormDefaults.Member(form, field.Path!) is { } member && field.Path!.Navigations.Count == 0)
            {
                // A class that says "Quantity = 1" already has a default. A plain zero or an empty date says nothing.
                var value = member.GetValue(sample);
                var says = value is not null and not "" && (property.Type == typeof(bool) || property.Type.IsEnum || (!property.Type.IsValueType || !value.Equals(Activator.CreateInstance(property.Type))));
                // A slider always points at a number, so it starts at the lowest one.
                value = says ? value : field is { Kind: FieldKind.Slider, IsRequired: true } && ValueCodec.TryRead(field.Min ?? 0, property, out var lowest) ? lowest : null;
                state.Write(field.Name, value);
            }
            else if (field.Property is { IsNullable: false } flag && flag.Type == typeof(bool))
            {
                state.Write(field.Name, false);
            }
        }

        return state;
    }

    private static object? Sample(Type? type)
    {
        try
        {
            return type is null || type.IsAbstract ? null : Activator.CreateInstance(type, nonPublic: true);
        }
        catch (MissingMethodException)
        {
            return null;
        }
    }

    private async Task<FormSchema> DescribeFormAsync(ResourceView view, FormDefinition form, FormState state)
    {
        var context = state.Context;
        var fields = new List<FieldSchema>();
        var values = new Dictionary<string, object?>();
        var live = form.Fields.Where(field => field.Changed is not null).Select(field => field.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var field in form.Fields)
        {
            if (!await IsVisibleAsync(view, field, state))
            {
                continue;
            }

            var choices = field.ChoicesWhen?.Invoke(state) ?? field.Choices;
            _ = field.OptionsWhere?.Invoke(state);
            var target = field.Navigation is null ? null : Panel.Find(field.Navigation.Target);
            fields.Add(new FieldSchema
            {
                Name = field.Name,
                Label = field.Label,
                Kind = field.Kind,
                Type = field.Property is null ? "key" : TypeName(field.Property.Type),
                Help = field.Help,
                Placeholder = field.Placeholder,
                Prefix = field.Prefix,
                Suffix = field.Suffix,
                Currency = field.Currency,
                Decimals = field.Decimals,
                Choices = choices,
                Required = (field.IsRequired || field.RequiredWhen?.Invoke(state) == true) && !KeepsSecret(field, state),
                ReadOnly = await IsLockedAsync(view, field, state),
                MaxLength = field.Kind == FieldKind.Password || field.HoldsTexts || field.Kind == FieldKind.Blocks ? null : field.MaxLength,
                MinLength = field.MinLength,
                Step = field.Step,
                Mask = field.Mask,
                Suggestions = field.Suggestions.Count > 0 ? field.Suggestions : null,
                Copyable = field.IsCopyable,
                Focus = field.HasFocus,
                Saved = KeepsSecret(field, state),
                Min = field.Min,
                Max = field.Max,
                Span = field.Span,
                Language = field.Language,
                Many = field.HoldsMany || field.HoldsTexts,
                Linked = field.Navigation is not null && field.Kind != FieldKind.Repeater,
                CreatesIn = field.CanCreate && target is not null && Supports(target, Ability.Create) && await CanAsync(context, target, Ability.Create) ? target.Name : null,
                Extensions = field.IsUpload ? Extensions(field) : null,
                MaxBytes = field.IsUpload ? field.MaxBytes : null,
                Component = field.Component,
                Utc = field.Property is { IsUtc: true } || field.Property?.Type == typeof(DateTimeOffset),
                Items = field.Items is null ? null : await DescribeFormAsync(ItemView(view, field), field.Items, NewState(context, field.Items, null)),
                Blocks = field.Kind == FieldKind.Blocks ? await DescribeBlocksAsync(view, field, context) : null,
                Ordered = field.OrderPath is not null,
                MinItems = HasCount(field) ? field.MinItems : null,
                MaxItems = HasCount(field) ? field.MaxItems : null,
            });
            values[field.Name] = await ShowAsync(view, field, state.Peek(field.Name), state);
        }

        live.UnionWith(state.ReadNames.Where(name => form.Find(name) is not null));
        return new FormSchema { Layout = form.Layout.Only(values.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase)), Fields = fields, Values = values, Live = [.. live] };
    }

    private static bool HasCount(FieldDefinition field) => field.Items is not null || field.HoldsTexts || field.Kind == FieldKind.Blocks;

    /// <summary>True for a password that is already stored. The user can leave the field empty to keep it.</summary>
    private static bool KeepsSecret(FieldDefinition field, FormState state) => field.Kind == FieldKind.Password && state.Original(field.Name) is not (null or "");

    private async Task<IReadOnlyList<BlockSchema>> DescribeBlocksAsync(ResourceView view, FieldDefinition field, KalvatoContext context)
    {
        var blocks = new List<BlockSchema>();
        foreach (var block in field.Blocks)
        {
            blocks.Add(new BlockSchema(block.Name, block.Label, block.Icon, await DescribeFormAsync(view, block.Form, NewState(context, block.Form, null))));
        }

        return blocks;
    }

    /// <summary>Prepares a value for the browser. Values in a repeater follow the same rules as any other value.</summary>
    private async Task<object?> ShowAsync(ResourceView view, FieldDefinition field, object? value, FormState state)
    {
        if (value is not IReadOnlyList<RepeaterItem> items)
        {
            return field.Kind == FieldKind.RichText && value is string html ? Html(state.Context, html, false) : FieldCodec.Write(field, value);
        }

        var visible = new List<FieldDefinition>();
        foreach (var child in field.Items!.Fields)
        {
            if (await IsAllowedAsync(ItemView(view, field), child, state.Context))
            {
                visible.Add(child);
            }
        }

        return items.Select(item => new Dictionary<string, object?>
        {
            ["key"] = item.Key,
            ["values"] = visible.ToDictionary(child => child.Name, child => FieldCodec.Write(child, item.Values.GetValueOrDefault(child.Name))),
        }).ToList();
    }

    /// <summary>Returns safe HTML. Without a cleaner, the text is shown as it is written.</summary>
    internal static string Html(KalvatoContext context, string text, bool isMarkdown) =>
        context.Services.GetService(typeof(Files.IHtmlCleaner)) is not Files.IHtmlCleaner cleaner ? System.Net.WebUtility.HtmlEncode(text)
        : isMarkdown ? cleaner.FromMarkdown(text) : cleaner.Clean(text);

    internal static IReadOnlyList<string> Extensions(FieldDefinition field) =>
        field.Extensions.Count > 0 ? field.Extensions : field.Kind == FieldKind.Image ? Files.FileTypes.Images : Files.FileTypes.Documents;

    /// <summary>The records of a repeater are linked records, so the rules of their own resource apply.</summary>
    private ResourceView ItemView(ResourceView parent, FieldDefinition field)
    {
        var navigation = field.Navigation!;
        var resource = parent.Resource.Relations.Find(relation => relation.Navigation.Name == navigation.Name)?.Related ?? Panel.Find(navigation.Target)
            ?? new ResourceDefinition(navigation.Target, parent.Resource.Provider, Names.Slug(navigation.Target.Name));
        return new ResourceView(resource, new LinkedFrom(parent.Resource.Entity, [], navigation));
    }

    private async Task<bool> IsAllowedAsync(ResourceView view, FieldDefinition field, KalvatoContext context)
    {
        if (IsTenantField(view.Resource.Entity, field))
        {
            return false;
        }

        if (field.Navigation is { } navigation)
        {
            // The parent record is already known, so its own field adds nothing.
            if (view.Via is { Navigation.Kind: NavigationKind.Collection } via && navigation.HoldsForeignKey && navigation.LocalKey.SequenceEqual(via.Navigation.TargetKey))
            {
                return false;
            }

            if (Panel.Find(navigation.Target) is { } target && !await CanAsync(context, target, Ability.View))
            {
                return false;
            }
        }

        var entity = view.Resource.Entity;
        return field.Path?.Property is { } property && entity.FindProperty(property.Name) != property && field.Path.Navigations.Count == 0
            || await AllVisibleAsync(context, entity, field.Writes);
    }

    private async Task<bool> IsVisibleAsync(ResourceView view, FieldDefinition field, FormState state, bool always = false) =>
        (always || field.Only is null || field.Only == state.Mode)
        && (IsInput(view, state) || await IsAllowedAsync(view, field, state.Context))
        && (always || field.VisibleWhen?.Invoke(state) != false);

    private async Task<bool> IsLockedAsync(ResourceView view, FieldDefinition field, FormState state)
    {
        if (field.IsReadOnly || field.ReadOnlyWhen?.Invoke(state) == true)
        {
            return true;
        }

        return !IsInput(view, state) && await IsRestrictedAsync(view.Resource, field.Writes.Append(field.Name), state.Context);
    }

    /// <summary>True when a rule keeps this user from changing one of the values.</summary>
    private static async Task<bool> IsRestrictedAsync(ResourceDefinition owner, IEnumerable<string> names, KalvatoContext context)
    {
        string[] all = [.. names];
        for (var resource = owner; resource is not null; resource = resource.Primary)
        {
            foreach (var name in all)
            {
                foreach (var rule in resource.EditRestrictions.GetValueOrDefault(name) ?? [])
                {
                    if (!await context.DecideAsync(rule, () => rule(context)))
                    {
                        return true;
                    }
                }
            }
        }

        return false;
    }

    /// <summary>True for the form of an action. Its values are input, not data of the resource.</summary>
    private static bool IsInput(ResourceView view, FormState state) => state.Form.Entity != view.Resource.Entity;

    /// <summary>Reads values from the browser into the form. Unknown fields are refused, so nobody can set what is not on the form.</summary>
    private async Task ReadValuesAsync(
        ResourceView view, FormDefinition form, FormState state, IReadOnlyDictionary<string, JsonElement> values, Dictionary<string, string[]> errors, string prefix = "")
    {
        foreach (var (name, json) in values)
        {
            var field = form.Find(name);
            if (field is null || !(IsInput(view, state) || await IsAllowedAsync(view, field, state.Context)))
            {
                throw KalvatoException.Invalid(Text.Get("This form has no field called '{name}'.", ("name", name)));
            }

            if (field.Kind == FieldKind.Password && (json.ValueKind != JsonValueKind.String || json.GetString() is ""))
            {
                // An empty password means that it stays as it is.
                continue;
            }

            string? error;
            object? value;
            if (field.Kind == FieldKind.Blocks)
            {
                (error, value) = await ReadBlocksAsync(view, field, json, state, errors, prefix);
            }
            else if (field.Kind == FieldKind.Repeater)
            {
                (error, value) = await ReadItemsAsync(view, field, json, state, errors, prefix);
            }
            else
            {
                error = FieldCodec.Read(field, json, out value);
            }

            if (error is null && field.IsUpload)
            {
                var sent = field.HoldsTexts ? FieldCodec.Texts(value) : value is string one ? [one] : [];
                var files = sent.Select(file => ReadFile(form, field, state, file)).OfType<string>().ToList();
                error = files.Count < sent.Count ? "Upload the file again." : null;
                value = field.HoldsTexts ? FieldCodec.StoreTexts(field, files) : files.FirstOrDefault();
            }

            if (field.Kind == FieldKind.RichText && value is string html)
            {
                value = Html(state.Context, html, false);
            }

            if (error is not null)
            {
                errors[prefix + field.Name] = [error];
            }

            state.Write(field.Name, value);
        }
    }

    /// <summary>The name of a file that was just uploaded, or that the record already had. Any other name is refused.</summary>
    private static string? ReadFile(FormDefinition form, FieldDefinition field, FormState state, string file) =>
        file.StartsWith(FieldCodec.UploadPrefix, StringComparison.Ordinal)
            ? state.Context.Get<Files.IUploadSigner>().Read(file[FieldCodec.UploadPrefix.Length..], $"{form.Entity.Name}.{field.Name}")
            : (state.KnownFiles ?? FieldCodec.Texts(field.HoldsTexts ? state.Original(field.Name) : new[] { state.Original(field.Name) as string ?? "" })).Contains(file) ? file : null;

    /// <summary>Every file that the blocks of a field point to.</summary>
    internal static IReadOnlyList<string> BlockFiles(FieldDefinition field, object? value) =>
        value is not string text ? []
        : [.. FieldCodec.ReadBlocks(text).SelectMany(item => field.Blocks.FirstOrDefault(block => block.Name == BlockName(item))?.Form.Fields.Where(child => child.IsUpload)
            .SelectMany(child => item!["values"]?[child.Name] switch
            {
                System.Text.Json.Nodes.JsonArray list => list.Select(file => file?.ToString() ?? ""),
                { } file => [file.ToString()],
                null => [],
            }) ?? []).Where(file => file.Length > 0)];

    internal static string? BlockName(System.Text.Json.Nodes.JsonNode? item) =>
        item is System.Text.Json.Nodes.JsonObject known && known["type"] is System.Text.Json.Nodes.JsonValue name && name.TryGetValue<string>(out var text) ? text : null;

    /// <summary>Reads each block with the form of its kind, and stores the result as JSON.</summary>
    private async Task<(string? Error, object? Value)> ReadBlocksAsync(
        ResourceView view, FieldDefinition field, JsonElement json, FormState state, Dictionary<string, string[]> errors, string prefix)
    {
        if (json.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return (null, field.Property!.IsNullable ? null : "[]");
        }

        if (json.ValueKind != JsonValueKind.Array || json.GetArrayLength() > 1000)
        {
            return ("This list is not valid.", null);
        }

        var known = BlockFiles(field, state.Original(field.Name));
        var stored = new List<object>();
        foreach (var element in json.EnumerateArray())
        {
            if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty("type", out var type) || field.Blocks.FirstOrDefault(block => block.Name == type.ToString()) is not { } block)
            {
                return ("This list is not valid.", null);
            }

            var child = NewState(state.Context, block.Form, null);
            child.KnownFiles = known;
            if (element.TryGetProperty("values", out var values) && values.ValueKind == JsonValueKind.Object)
            {
                await ReadValuesAsync(view, block.Form, child, values.EnumerateObject().ToDictionary(item => item.Name, item => item.Value), errors, $"{prefix}{field.Name}.{stored.Count}.");
            }

            stored.Add(new { type = block.Name, values = block.Form.Fields.ToDictionary(item => item.Name, item => FieldCodec.Write(item, child.Peek(item.Name))) });
        }

        return (null, stored.Count == 0 && field.Property!.IsNullable ? null : JsonSerializer.Serialize(stored));
    }

    /// <summary>The values of each stored block, to check them.</summary>
    private static IEnumerable<(BlockDefinition Block, FormState State)> BlockStates(FieldDefinition field, FormState state)
    {
        foreach (var item in state.Peek(field.Name) is string text ? FieldCodec.ReadBlocks(text) : [])
        {
            if (field.Blocks.FirstOrDefault(block => block.Name == BlockName(item)) is not { } block)
            {
                continue;
            }

            var child = new FormState(state.Context, block.Form, FormMode.Create, null);
            foreach (var part in block.Form.Fields)
            {
                FieldCodec.Read(part, JsonSerializer.SerializeToElement(item!["values"]?[part.Name]), out var value);
                child.Write(part.Name, value);
            }

            yield return (block, child);
        }
    }

    private async Task<(string? Error, object? Value)> ReadItemsAsync(
        ResourceView view, FieldDefinition field, JsonElement json, FormState state, Dictionary<string, string[]> errors, string prefix)
    {
        if (json.ValueKind != JsonValueKind.Array || json.GetArrayLength() > 1000)
        {
            return ("This list is not valid.", null);
        }

        var stored = (state.Original(field.Name) as IReadOnlyList<RepeaterItem> ?? []).ToDictionary(item => item.Key!, StringComparer.Ordinal);
        var items = new List<RepeaterItem>();
        foreach (var element in json.EnumerateArray())
        {
            var key = element.TryGetProperty("key", out var id) && id.ValueKind == JsonValueKind.String ? id.GetString() : null;
            var old = key is null ? null : stored.GetValueOrDefault(key);
            if (key is not null && old is null)
            {
                // Someone else deleted this row. Adding it again would be a surprise.
                continue;
            }

            var child = old is null ? NewState(state.Context, field.Items!, null) : new FormState(state.Context, field.Items!, FormMode.Edit, old.Values);
            if (element.TryGetProperty("values", out var values) && values.ValueKind == JsonValueKind.Object)
            {
                var sent = values.EnumerateObject().ToDictionary(item => item.Name, item => item.Value);
                var before = field.Items!.Fields.ToDictionary(item => item.Name, item => child.Peek(item.Name));
                var path = $"{prefix}{field.Name}.{items.Count}.";
                await ReadValuesAsync(ItemView(view, field), field.Items, child, sent, errors, path);
                await KeepLockedAsync(ItemView(view, field), field.Items, child, sent.Keys, before, errors, path);
            }

            items.Add(new RepeaterItem(key, field.Items!.Fields.SelectMany(item => item.Writes.Append(item.Name)).Distinct().ToDictionary(name => name, child.Peek)));
        }

        return (null, items);
    }

    private async Task RequireAsync(KalvatoContext context, ResourceDefinition resource, Ability ability)
    {
        if (!Supports(resource, ability) || !await CanAsync(context, resource, ability))
        {
            throw KalvatoException.Forbidden();
        }
    }

    private async Task<ActionDefinition> FindActionAsync(KalvatoContext context, ResourceDefinition resource, string name)
    {
        var action = resource.Actions.Find(item => item.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        return action is not null && await CanRunAsync(context, action) ? action : throw KalvatoException.NotFound("This action does not exist or you cannot use it.");
    }

    internal static async Task<bool> CanRunAsync(KalvatoContext context, ActionDefinition action)
    {
        if (context.ReadOnly || (context.Origin == Origin.Agent && !action.InAgents))
        {
            return false;
        }

        foreach (var rule in action.Rules)
        {
            if (!await context.DecideAsync(rule, () => rule(context)))
            {
                return false;
            }
        }

        return true;
    }
}
