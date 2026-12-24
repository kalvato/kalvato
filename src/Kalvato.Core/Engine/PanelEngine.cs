using System.Collections;
using System.Globalization;
using System.Text.Json;
using Kalvato.Data;
using Kalvato.History;
using Kalvato.Languages;
using Kalvato.Resources;
using Kalvato.Storage;

namespace Kalvato.Engine;

/// <summary>
/// Runs every request of a panel. The user interface, plain-language questions and agents all come through here,
/// so none of them can skip a rule.
/// </summary>
/// <param name="panel">The panel.</param>
public sealed partial class PanelEngine(Panel panel)
{
    /// <summary>Counting stops here, because counting a large table is slow.</summary>
    internal const int CountLimit = 100_000;

    /// <summary>The panel.</summary>
    public Panel Panel { get; } = panel;

    internal PanelStore Store { get; } = new(panel.Options);

    /// <summary>Returns the resources that a user may open.</summary>
    public async Task<IReadOnlyList<ResourceDefinition>> ResourcesAsync(KalvatoContext context)
    {
        var allowed = new List<ResourceDefinition>();
        foreach (var resource in Panel.Resources)
        {
            if (await CanAsync(context, resource, Ability.View))
            {
                allowed.Add(resource);
            }
        }

        return allowed;
    }

    /// <summary>Checks the rules of a resource that do not depend on a record.</summary>
    public async Task<bool> CanAsync(KalvatoContext context, ResourceDefinition resource, Ability ability)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(resource);
        if (HasTenants && (context.TenantKey is null || IsTenantItself(resource, ability)))
        {
            return false;
        }

        if ((context.ReadOnly && ability != Ability.View) || (context.Origin == Origin.Agent && !IsForAgents(resource, ability))
            || (context.Origin == Origin.Question && !(resource.Primary ?? resource).InQuestions))
        {
            return false;
        }

        foreach (var (limited, rule) in resource.Rules)
        {
            if ((limited is null || limited == ability) && !await context.DecideAsync(rule, () => rule(context)))
            {
                return false;
            }
        }

        // Whoever cannot open a resource cannot do anything else with it.
        return (ability == Ability.View || await CanAsync(context, resource, Ability.View))
            && (ability != Ability.Import || await CanAsync(context, resource, Ability.Create))
            && (resource.Primary is null || await CanAsync(context, resource.Primary, ability));
    }

    /// <summary>Agents read by default. Everything else is allowed for each resource, and what is not named here is never possible.</summary>
    private static bool IsForAgents(ResourceDefinition resource, Ability ability) =>
        ability == Ability.View ? resource.InAgents : resource.InAgents && (resource.Primary ?? resource).AgentAbilities.Contains(ability);

    /// <summary>Checks whether a user may see the value at a path.</summary>
    public async Task<bool> CanSeeAsync(KalvatoContext context, EntityModel entity, DataPath path)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(path);
        if (path.Property is null)
        {
            return true;
        }

        foreach (var rule in Panel.RestrictionsOf(path.Owner(entity), path.Property.Name))
        {
            if (!await context.DecideAsync(rule, () => rule(context)))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Finds a list by address: a resource, or linked records of one record.</summary>
    /// <param name="context">Who is asking.</param>
    /// <param name="name">The name of the resource.</param>
    /// <param name="parentKey">The key of the record whose linked records are wanted.</param>
    /// <param name="relation">The name of the link.</param>
    public async Task<ResourceView> OpenAsync(KalvatoContext context, string name, string? parentKey = null, string? relation = null)
    {
        var resource = Panel.Find(name);
        if (resource is null || !await CanAsync(context, resource, Ability.View))
        {
            throw KalvatoException.NotFound("This page does not exist or you cannot open it.");
        }

        if (parentKey is null || relation is null)
        {
            return new ResourceView(resource, null);
        }

        var found = resource.Relations.Find(item => item.Name.Equals(relation, StringComparison.OrdinalIgnoreCase));
        if (found is null || !await CanAsync(context, found.Related, Ability.View))
        {
            throw KalvatoException.NotFound("This page does not exist or you cannot open it.");
        }

        var key = ValueCodec.ReadKey(resource.Entity, parentKey) ?? throw KalvatoException.NotFound();
        var exists = await RunAsync(context, resource, false, session => session.CountAsync(
            new EntityQuery(resource.Entity) { Filter = Filter.All(KeyFilter(resource.Entity, key), Scope(context, resource)) }, 1, context.CancellationToken));
        return exists == 1
            ? new ResourceView(found.Related, new LinkedFrom(resource.Entity, key, found.Navigation)) { Relation = found, ParentResource = resource }
            : throw KalvatoException.NotFound();
    }

    /// <summary>Returns one page of a list.</summary>
    public async Task<ListResult> ListAsync(KalvatoContext context, ResourceView view, ListRequest request)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(view);
        ArgumentNullException.ThrowIfNull(request);

        var resource = view.Resource;
        var columns = await VisibleAsync(context, resource, resource.Table.Columns);
        var query = await QueryAsync(context, view, request, columns);
        var size = Math.Clamp(request.PageSize ?? resource.Table.PageSize, 1, 200);
        var page = Math.Clamp(request.Page, 1, int.MaxValue / 200);
        var way = request.Part is { } part ? resource.Table.Views.Find(item => item.Kind == part.Kind) : null;
        var reader = await ReaderAsync(context, resource, columns, request.GroupBy is null ? null : query.Sort[0].Path, way);
        query = query with { Select = reader.Paths, Skip = (page - 1) * size, Take = size + 1 };

        return await RunAsync(context, resource, false, async session =>
        {
            var rows = await session.ListAsync(query, context.CancellationToken);
            var records = await reader.ReadAsync(rows.Take(size));
            var hasMore = rows.Count > size;
            if (way is { Kind: ListViewKind.Tree, Path: { } above } && records.Count > 0)
            {
                records = await CountChildrenAsync(context, session, resource, above, records);
            }

            TotalCount total;
            if (!hasMore && (rows.Count > 0 || page == 1))
            {
                total = new(query.Skip + rows.Count, true);
            }
            else
            {
                var counted = await session.CountAsync(query with { Select = [], Sort = [], Skip = 0, Take = null }, CountLimit + 1, context.CancellationToken);
                var estimate = counted > CountLimit && query.Filter is null && query.Via is null
                    ? await session.EstimateAsync(resource.Entity, context.CancellationToken) : null;
                total = counted > CountLimit ? new(Math.Max(estimate ?? 0, CountLimit), false) : new(counted, true);
            }

            return new ListResult(records, total, hasMore, await TotalsAsync(context, session, query, columns));
        });
    }

    /// <summary>Returns one record with the values of its page.</summary>
    public async Task<RecordResult> GetAsync(KalvatoContext context, ResourceView view, string key)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(view);
        var resource = view.Resource;
        var columns = await VisibleAsync(context, resource, resource.Entries);
        var reader = await ReaderAsync(context, resource, columns);
        var row = await FindAsync(context, view, key, reader.Paths, await CanSeeTrashAsync(context, resource) ? Trash.Both : Trash.Hide);
        return (await reader.ReadAsync([row]))[0];
    }

    /// <summary>Returns records to pick from, for a filter or a form field.</summary>
    /// <param name="context">Who is asking.</param>
    /// <param name="resource">The resource that has the filter or field.</param>
    /// <param name="navigation">The link that is being set.</param>
    /// <param name="search">Text to look for.</param>
    /// <param name="keys">Returns only these records, to show the names of picked values.</param>
    /// <param name="where">A further condition on the records.</param>
    public async Task<IReadOnlyList<OptionResult>> OptionsAsync(
        KalvatoContext context, ResourceDefinition resource, NavigationModel navigation, string? search, IReadOnlyList<string>? keys = null, Filter? where = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(resource);
        ArgumentNullException.ThrowIfNull(navigation);

        var entity = navigation.Target;
        var target = Panel.Find(entity);
        if (target is not null && !await CanAsync(context, target, Ability.View))
        {
            return [];
        }

        var title = DataPath.Resolve(entity, target?.TitlePath ?? ResourceDefinition.DefaultTitle(entity));
        if (!await CanSeeAsync(context, entity, title))
        {
            title = DataPath.Resolve(entity, entity.Key[0]);
        }

        // A picked record that was deleted since then still needs its name.
        var filter = Filter.All(ScopeOf(context, entity, keys is null ? Trash.Hide : Trash.Both), where);
        if (keys is not null)
        {
            var wanted = keys.Take(1000).Select(key => ValueCodec.ReadKey(entity, key)).OfType<IReadOnlyList<object>>().Select(key => KeyFilter(entity, key)).ToList();
            filter = Filter.All(filter, wanted.Count == 0 ? Filter.Never : Filter.Any(wanted));
        }
        else if (!string.IsNullOrWhiteSpace(search))
        {
            var searched = new List<DataPath> { title };
            foreach (var column in target?.Table.Columns.Where(column => column.IsSearchable && column.Path!.Text != title.Text) ?? [])
            {
                if (await CanSeeAsync(context, entity, column.Path!))
                {
                    searched.Add(column.Path!);
                }
            }

            filter = Filter.All(filter, Search(search, searched, target));
        }

        var query = new EntityQuery(entity)
        {
            Select = [.. entity.Key, title.Text],
            Filter = filter,
            Sort = [new(title.Text), .. entity.Key.Select(key => new Sort(key))],
            Take = Math.Min(keys?.Count ?? 50, 1000),
        };
        var rows = await RunAsync(context, target ?? resource, false, session => session.ListAsync(query, context.CancellationToken));
        return [.. rows.Select(row => new OptionResult(ValueCodec.WriteKey(row[..^1]), Title(row[^1], row[..^1])))];
    }

    internal static Filter KeyFilter(EntityModel entity, IReadOnlyList<object> key) =>
        Filter.All(entity.Key.Zip(key, (name, value) => Filter.Where(name, FilterOperator.Equal, value)))!;

    /// <summary>The conditions that hide records from this user, wherever they are read.</summary>
    internal Filter? Scope(KalvatoContext context, ResourceDefinition resource, Trash trash = Trash.Hide) =>
        Filter.All(TrashFilter(resource, trash), Panel.Tenants?.Filter(resource.Entity, context.TenantKey), RuleScope(context, resource));

    private static Filter? RuleScope(KalvatoContext context, ResourceDefinition resource) => Filter.All(
    [
        .. resource.Scopes.Select(rule => rule(context)),
        .. resource.RecordRules.Where(rule => rule.Ability == Ability.View).Select(rule => rule.Rule(context)),
        resource.Primary is null ? null : RuleScope(context, resource.Primary),
    ]);

    /// <summary>Whoever can restore records or delete them for good can also see the deleted ones.</summary>
    private async Task<bool> CanSeeTrashAsync(KalvatoContext context, ResourceDefinition resource) =>
        (Supports(resource, Ability.Restore) && await CanAsync(context, resource, Ability.Restore))
        || (Supports(resource, Ability.ForceDelete) && await CanAsync(context, resource, Ability.ForceDelete));

    /// <summary>Runs work on the database of a resource. Inside a transaction, every change goes into the history.</summary>
    private async Task<T> RunAsync<T>(KalvatoContext context, ResourceDefinition resource, bool transaction, Func<IDataSession, Task<T>> work)
    {
        if (!transaction)
        {
            return await resource.Provider.RunAsync(context.Services, false, work, context.CancellationToken);
        }

        if (!await HasHistoryAsync(context, resource))
        {
            var done = await resource.Provider.RunAsync(context.Services, true, work, context.CancellationToken);
            Live.Publish(new(HistoryRow.NameOf(resource.Entity), Panel.Name, context.TenantKey));
            return done;
        }

        var result = await resource.Provider.RunAsync(context.Services, true, async session =>
        {
            var recorder = new RecordingSession(session, context, Panel);
            var made = await work(recorder);
            await recorder.FinishAsync(context.CancellationToken);
            return made;
        }, context.CancellationToken);
        Live.Wake();
        await CleanHistoryAsync(context, resource);
        return result;
    }

    private async Task<object?[]> FindAsync(KalvatoContext context, ResourceView view, string key, IReadOnlyList<string> paths, Trash trash = Trash.Hide)
    {
        var entity = view.Resource.Entity;
        var values = ValueCodec.ReadKey(entity, key) ?? throw KalvatoException.NotFound();
        var query = new EntityQuery(entity)
        {
            Select = paths,
            Filter = Filter.All(KeyFilter(entity, values), Scope(context, view.Resource, trash)),
            Via = view.Via,
            Take = 1,
        };
        var rows = await RunAsync(context, view.Resource, false, session => session.ListAsync(query, context.CancellationToken));
        return rows.Count == 1 ? rows[0] : throw KalvatoException.NotFound();
    }

    /// <summary>Drops the columns that show, or are calculated from, values this user may not see.</summary>
    internal async Task<IReadOnlyList<ColumnDefinition>> VisibleAsync(KalvatoContext context, ResourceDefinition resource, IEnumerable<ColumnDefinition> columns)
    {
        var visible = new List<ColumnDefinition>();
        foreach (var column in columns)
        {
            string[] needs = [.. column.Path is null ? [] : new[] { column.Path.Text }, .. column.Needs, .. column.LinkNeeds];
            if (await AllVisibleAsync(context, resource.Entity, needs))
            {
                visible.Add(column.DescriptionPath is null || await AllVisibleAsync(context, resource.Entity, [column.DescriptionPath])
                    ? column : column.WithoutDescription());
            }
        }

        return visible;
    }

    private async Task<bool> AllVisibleAsync(KalvatoContext context, EntityModel entity, IEnumerable<string> paths)
    {
        foreach (var path in paths)
        {
            if (!await CanSeeAsync(context, entity, DataPath.Resolve(entity, path)))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>A filter on something the user cannot see would reveal it.</summary>
    private async Task<bool> CanUseAsync(KalvatoContext context, ResourceDefinition resource, FilterDefinition filter) =>
        filter.Path is not null ? await CanSeeAsync(context, resource.Entity, filter.Path)
        : filter.Navigation is null || Panel.Find(filter.Navigation.Target) is not { } target || await CanAsync(context, target, Ability.View);

    private async Task<EntityQuery> QueryAsync(KalvatoContext context, ResourceView view, ListRequest request, IReadOnlyList<ColumnDefinition> columns)
    {
        var resource = view.Resource;
        if (request.Trashed && !await CanSeeTrashAsync(context, resource))
        {
            throw KalvatoException.Forbidden();
        }

        var filters = new List<Filter?> { Scope(context, resource, request.Trashed ? Trash.Only : Trash.Hide) };

        if (!string.IsNullOrWhiteSpace(request.Search))
        {
            filters.Add(Search(request.Search, [.. columns.Where(column => column.IsSearchable).Select(column => column.Path!)], resource));
        }

        foreach (var (name, value) in request.Filters ?? new Dictionary<string, JsonElement>())
        {
            var filter = resource.Table.Filters.Find(item => item.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                ?? throw KalvatoException.Invalid(Text.Get("There is no filter called '{name}'.", ("name", name)));
            if (!await CanUseAsync(context, resource, filter))
            {
                throw KalvatoException.Invalid(Text.Get("There is no filter called '{name}'.", ("name", name)));
            }

            filters.Add(Condition(context, filter, value));
        }

        if (request.Tab is { } wanted)
        {
            var tab = resource.Table.Tabs.Find(item => item.Name.Equals(wanted, StringComparison.OrdinalIgnoreCase))
                ?? throw KalvatoException.Invalid(Text.Get("There is no tab called '{name}'.", ("name", wanted)));
            filters.Add(tab.Condition?.Invoke(context));
        }

        if (request.Part is { } part)
        {
            filters.Add(await PartAsync(context, resource, part));
        }

        if (request.Where is not null)
        {
            if (Conditions(request.Where) > 200)
            {
                throw KalvatoException.Invalid("The filter has too many conditions.");
            }

            filters.Add(await ConditionAsync(context, resource, columns, request.Where, 0));
        }

        var sort = new List<Sort>();
        if (request.GroupBy is { } group)
        {
            var path = resource.Table.Groups.Find(item => item.Equals(group, StringComparison.OrdinalIgnoreCase));
            if (path is null || !await AllVisibleAsync(context, resource.Entity, [path]))
            {
                throw KalvatoException.Invalid(Text.Get("This list cannot be grouped by '{name}'.", ("name", group)));
            }

            sort.Add(new(path));
        }

        foreach (var item in request.Sort ?? [])
        {
            var column = columns.FirstOrDefault(column => column.IsSortable && column.Name.Equals(item.Path, StringComparison.OrdinalIgnoreCase))
                ?? throw KalvatoException.Invalid(Text.Get("This list cannot be sorted by '{name}'.", ("name", item.Path)));
            sort.Add(new(column.Path!.Text, item.Descending));
        }

        if (request.Sort is not { Count: > 0 })
        {
            foreach (var item in resource.Table.DefaultSort)
            {
                if (await AllVisibleAsync(context, resource.Entity, [item.Path]))
                {
                    sort.Add(item);
                }
            }
        }

        // Pages overlap when rows have no fixed order, so the key always decides last.
        sort.AddRange(resource.Entity.Key.Where(key => !sort.Exists(item => item.Path == key)).Select(key => new Sort(key, sort is [.., { Descending: true }])));
        return new EntityQuery(resource.Entity) { Filter = Filter.All(filters), Sort = [.. sort.DistinctBy(item => item.Path)], Via = view.Via };
    }

    private static Filter? Search(string text, IReadOnlyList<DataPath> paths, ResourceDefinition? resource)
    {
        // An index can find the start of a text. For anything else, the database has to read every row.
        var starts = paths.Where(path => resource?.Table.Columns.Any(column => column.SearchesStart && column.Name == path.Text) == true).ToList();
        if (starts.Count > 0)
        {
            var others = paths.Except(starts).ToList();
            return Filter.Any(starts.Select(path => Filter.Where(path.Text, FilterOperator.StartsWith, text.Trim())).Append(others.Count == 0 ? null : Search(text, others, null)));
        }

        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Take(8);
        return Filter.All(words.Select(word => Filter.Any(paths.Select(path =>
            path.Type == typeof(string) ? Filter.Where(path.Text, FilterOperator.Contains, word)
            : ValueCodec.TryRead(word, path.Property!, out var number) && number is not null ? Filter.Where(path.Text, FilterOperator.Equal, number)
            : null)) ?? Filter.Never));
    }

    private static Filter? Condition(KalvatoContext context, FilterDefinition filter, JsonElement value)
    {
        if (value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return null;
        }

        switch (filter.Kind)
        {
            case FilterKind.Toggle:
                return value.ValueKind == JsonValueKind.True ? filter.Condition!(context) : null;

            case FilterKind.Select when filter.Navigation is { } navigation:
                return Filter.Any(Items(value).Select(item =>
                {
                    var key = ValueCodec.ReadKey(navigation.Target, item.ToString())
                        ?? throw KalvatoException.Invalid(Text.Get("'{value}' is not a valid value for {label}.", ("value", item), ("label", Text.Get(filter.Label))));
                    return navigation.HoldsForeignKey
                        ? Filter.All(navigation.LocalKey.Zip(key, (name, part) => Filter.Where(name, FilterOperator.Equal, part)))
                        : new FilterLinked(navigation.Name, KeyFilter(navigation.Target, key));
                }));

            case FilterKind.DateRange or FilterKind.NumberRange:
                if (value.ValueKind != JsonValueKind.Object)
                {
                    throw KalvatoException.Invalid(Text.Get("{label} needs a start, an end or both.", ("label", Text.Get(filter.Label))));
                }

                var from = value.TryGetProperty("from", out var start) ? Read(filter, start) : null;
                var to = value.TryGetProperty("to", out var end) ? Read(filter, end) : null;
                var wholeDay = to is DateTime or DateTimeOffset && end.ToString().Length == 10;
                if (wholeDay)
                {
                    // The cast matters: without it, C# turns the DateTime into a DateTimeOffset.
                    to = to is DateTime day ? (object)day.AddDays(1) : ((DateTimeOffset)to!).AddDays(1);
                }

                return Filter.All(
                    from is null ? null : Filter.Where(filter.Path!.Text, FilterOperator.GreaterOrEqual, from),
                    to is null ? null : Filter.Where(filter.Path!.Text, wholeDay ? FilterOperator.Less : FilterOperator.LessOrEqual, to));

            case FilterKind.Text:
                return value.ToString() is { Length: > 0 } text ? Filter.Where(filter.Path!.Text, FilterOperator.Contains, text) : null;

            default:
                var values = Items(value).Select(item => Read(filter, item)).Where(item => item is not null).ToList();
                return values.Count switch
                {
                    0 => null,
                    1 => Filter.Where(filter.Path!.Text, FilterOperator.Equal, values[0]),
                    _ => Filter.Where(filter.Path!.Text, FilterOperator.In, values),
                };
        }

        static IEnumerable<JsonElement> Items(JsonElement value) => value.ValueKind == JsonValueKind.Array ? value.EnumerateArray() : [value];

        static object? Read(FilterDefinition filter, JsonElement value) => ValueCodec.TryRead(value, filter.Path!.Property!, out var result)
            ? result
            : throw KalvatoException.Invalid(Text.Get("'{value}' is not a valid value for {label}.", ("value", value), ("label", Text.Get(filter.Label))));
    }

    private static int Conditions(ConditionRequest request) => 1 + (request.Items?.Sum(Conditions) ?? 0);

    private async Task<Filter?> ConditionAsync(
        KalvatoContext context, ResourceDefinition resource, IReadOnlyList<ColumnDefinition> columns, ConditionRequest request, int depth)
    {
        if (depth > 5)
        {
            throw KalvatoException.Invalid("The filter has too many levels.");
        }

        if (request.Items is not null)
        {
            if (request.Items.Count > 50)
            {
                throw KalvatoException.Invalid("The filter has too many conditions.");
            }

            var items = new List<Filter?>();
            foreach (var item in request.Items)
            {
                items.Add(await ConditionAsync(context, resource, columns, item, depth + 1));
            }

            return request.Any ? Filter.Any(items) : Filter.All(items);
        }

        // Only values that the user can already see can be used, otherwise a filter would reveal the hidden ones.
        var path = columns.Select(column => column.Path)
            .Concat(resource.Table.Filters.Select(filter => filter.Path))
            .FirstOrDefault(path => path is not null && path.Text.Equals(request.Path, StringComparison.OrdinalIgnoreCase));
        if (path is null || !await CanSeeAsync(context, resource.Entity, path))
        {
            throw KalvatoException.Invalid(Text.Get("This list cannot be filtered by '{name}'.", ("name", request.Path)));
        }

        var isText = path.Type == typeof(string);
        if (request.Operator is FilterOperator.IsNull or FilterOperator.IsNotNull)
        {
            return Filter.Where(path.Text, request.Operator);
        }

        if (!isText && request.Operator is FilterOperator.Contains or FilterOperator.StartsWith or FilterOperator.EndsWith)
        {
            throw KalvatoException.Invalid(Text.Get("'{name}' is not text.", ("name", path.Text)));
        }

        var property = path.Property ?? new PropertyModel { Name = path.Text, Type = typeof(int) };
        var values = request.Value is { ValueKind: JsonValueKind.Array } list ? list.EnumerateArray().Take(1000).ToList() : [request.Value ?? default];
        var read = values.Select(value => ValueCodec.TryRead(value, property, out var result) && result is not null
            ? result
            : throw KalvatoException.Invalid(Text.Get("'{value}' is not a valid value for '{name}'.", ("value", value), ("name", path.Text)))).ToList();
        return request.Operator == FilterOperator.In
            ? Filter.Where(path.Text, FilterOperator.In, read)
            : Filter.Where(path.Text, request.Operator, read.Count == 1 ? read[0] : throw KalvatoException.Invalid(Text.Get("'{name}' needs one value.", ("name", path.Text))));
    }

    private static async Task<IReadOnlyDictionary<string, IReadOnlyDictionary<string, object?>>> TotalsAsync(
        KalvatoContext context, IDataSession session, EntityQuery query, IReadOnlyList<ColumnDefinition> columns)
    {
        var wanted = columns.SelectMany(column => column.Totals.Select(function => (column, function))).ToList();
        if (wanted.Count == 0)
        {
            return new Dictionary<string, IReadOnlyDictionary<string, object?>>();
        }

        var rows = await session.AggregateAsync(
            query with { Select = [], Sort = [], Skip = 0, Take = null },
            [],
            [.. wanted.Select(item => new Aggregate(item.function, item.column.Path!.Text))],
            context.CancellationToken);
        return wanted.Select((item, index) => (item.column.Name, item.function, Value: ValueCodec.ToJson(rows[0][index])))
            .GroupBy(item => item.Name)
            .ToDictionary(group => group.Key, group => (IReadOnlyDictionary<string, object?>)group.ToDictionary(item => JsonNamingPolicy.CamelCase.ConvertName(item.function.ToString()), item => item.Value));
    }

    private static string Title(object? value, IEnumerable<object?> key) =>
        ValueCodec.ToJson(value)?.ToString() is { Length: > 0 } text ? text : string.Join(", ", key.Select(ValueCodec.ToJson));

    private async Task<RecordReader> ReaderAsync(KalvatoContext context, ResourceDefinition resource, IReadOnlyList<ColumnDefinition> columns, string? group = null, ListViewDefinition? way = null)
    {
        var showsTitle = await AllVisibleAsync(context, resource.Entity, [resource.TitlePath]);
        var abilities = new List<(string Name, Filter? Condition)>();
        foreach (var ability in new[] { Ability.Update, Ability.Delete, Ability.Restore, Ability.ForceDelete })
        {
            if (Supports(resource, ability) && await CanAsync(context, resource, ability))
            {
                var trash = ability is Ability.Restore or Ability.ForceDelete ? Trash.Only : Trash.Hide;
                abilities.Add((JsonNamingPolicy.CamelCase.ConvertName(ability.ToString()), Filter.All(TrashFilter(resource, trash), RecordCondition(context, resource, ability))));
            }
        }

        foreach (var action in resource.Actions.Where(action => action.NeedsRecord))
        {
            if (await CanRunAsync(context, action))
            {
                abilities.Add(("action:" + action.Name, Filter.All(TrashFilter(resource, Trash.Hide), action.Condition?.Invoke(context))));
            }
        }

        return new RecordReader(context, resource, columns, showsTitle, abilities, group, way?.Kind == ListViewKind.Calendar ? way : null);
    }

    /// <summary>The condition a record must meet for an ability.</summary>
    internal static Filter? RecordCondition(KalvatoContext context, ResourceDefinition resource, Ability ability) => Filter.All(
    [
        .. resource.RecordRules.Where(rule => rule.Ability == ability).Select(rule => rule.Rule(context)),
        resource.Primary is null ? null : RecordCondition(context, resource.Primary, ability),
    ]);

    /// <summary>Knows which values to load for a set of columns, and turns rows into records.</summary>
    private sealed class RecordReader
    {
        private readonly KalvatoContext _context;
        private readonly ResourceDefinition _resource;
        private readonly IReadOnlyList<ColumnDefinition> _columns;
        private readonly bool _showsTitle;
        private readonly IReadOnlyList<(string Name, Filter? Condition)> _abilities;
        private readonly string? _group;
        private readonly ListViewDefinition? _calendar;

        public RecordReader(
            KalvatoContext context, ResourceDefinition resource, IReadOnlyList<ColumnDefinition> columns, bool showsTitle, IReadOnlyList<(string Name, Filter? Condition)> abilities, string? group,
            ListViewDefinition? calendar = null)
        {
            (_context, _calendar) = (context, calendar);
            (_resource, _columns, _showsTitle, _abilities, _group) = (resource, columns, showsTitle, abilities, group);
            var paths = new List<string>(resource.Entity.Key) { resource.TitlePath };
            paths.AddRange(new[] { group, calendar?.Path, calendar?.EndPath }.OfType<string>());
            foreach (var column in columns)
            {
                paths.AddRange(column.Path is null ? column.Needs : [column.Path.Text]);
                paths.AddRange(column.LinkNeeds);
                paths.AddRange(ForeignKey(column));
                paths.AddRange(column.DescriptionPath is null ? [] : [column.DescriptionPath]);
            }

            if (showsTitle)
            {
                paths.AddRange(resource.Table.RowNeeds);
            }

            paths.AddRange(abilities.SelectMany(ability => ability.Condition?.Paths ?? []));
            Paths = [.. paths.Distinct(StringComparer.Ordinal)];
        }

        public IReadOnlyList<string> Paths { get; }

        /// <summary>A stored address such as "javascript:..." would run code in the browser of whoever clicks it.</summary>
        private static bool IsSafe(string link) =>
            !Uri.TryCreate(link, UriKind.Absolute, out var address) ? !link.Contains(':', StringComparison.Ordinal) || link.StartsWith('/')
            : address.Scheme is "http" or "https" or "mailto" or "tel" || (address.Scheme == "file" && link.StartsWith('/'));

        /// <summary>The key of the linked record that a column shows.</summary>
        private static IReadOnlyList<string> ForeignKey(ColumnDefinition column) =>
            column.Path is { Navigations: [{ HoldsForeignKey: true } navigation] } && navigation.TargetKey.SequenceEqual(navigation.Target.Key) ? navigation.LocalKey : [];

        private object? Show(ColumnDefinition column, object? value) => (column.Kind, value) switch
        {
            (DisplayKind.RichText or DisplayKind.Markdown, string text) => Html(_context, text, column.Kind == DisplayKind.Markdown),
            (DisplayKind.Blocks, string text) => Blocks(column, text),
            (DisplayKind.Tags or DisplayKind.Images or DisplayKind.Files, string text) => Forms.FieldCodec.ReadTags(text),
            (DisplayKind.KeyValue, string text) => Forms.FieldCodec.ReadObject(text),
            _ => ValueCodec.ToJson(value),
        };

        /// <summary>The blocks with their labels, so that the browser can show them without knowing the form.</summary>
        private object Blocks(ColumnDefinition column, string text) =>
            Forms.FieldCodec.ReadBlocks(text).Select(item => (Item: item, Block: column.Blocks.FirstOrDefault(block => block.Name == BlockName(item))))
                .Where(pair => pair.Block is not null).Select(pair => new
                {
                    label = Languages.Text.Get(pair.Block!.Label),
                    icon = pair.Block.Icon,
                    fields = pair.Block.Form.Fields.Where(field => field.Kind != Forms.FieldKind.Hidden && pair.Item!["values"]?[field.Name] is not null).Select(field => new
                    {
                        name = field.Name,
                        label = Languages.Text.Get(field.Label),
                        kind = field.Kind switch
                        {
                            Forms.FieldKind.RichText => "richText",
                            Forms.FieldKind.Markdown => "markdown",
                            Forms.FieldKind.Image => "image",
                            Forms.FieldKind.Images => "images",
                            Forms.FieldKind.File => "file",
                            Forms.FieldKind.Files => "files",
                            Forms.FieldKind.Color => "color",
                            Forms.FieldKind.Date => "date",
                            Forms.FieldKind.DateTime => "dateTime",
                            Forms.FieldKind.Rating => "rating",
                            _ => field.HoldsTexts ? "tags" : TypeName(field.Property!.Type) == "boolean" ? "boolean" : Defaults.IsNumber(field.Property.Type) ? "number" : "text",
                        },
                        type = TypeName(field.Property!.Type),
                        max = field.Max,
                        choices = field.Choices?.Select(choice => new { value = ValueCodec.ToJson(choice.Value), label = Languages.Text.Get(choice.Label), tone = System.Text.Json.JsonNamingPolicy.CamelCase.ConvertName(choice.Tone.ToString()), icon = choice.Icon }),
                        value = field.Kind == Forms.FieldKind.Markdown ? Html(_context, pair.Item!["values"]![field.Name]!.ToString(), true) : (object?)pair.Item!["values"]![field.Name],
                    }).ToList(),
                }).ToList();

        /// <summary>An address, email address or phone number leads somewhere without any code.</summary>
        private static string? Address(ColumnDefinition column, object? value) =>
            column.Kind != DisplayKind.Link || value is not string { Length: > 0 } text ? null
            : column.IsPhone ? "tel:" + string.Concat(text.Where(letter => char.IsAsciiDigit(letter) || letter == '+'))
            : text.Contains('@', StringComparison.Ordinal) && !text.Contains(':', StringComparison.Ordinal) ? "mailto:" + text
            : text;

        /// <summary>True when some column is filled by code of the host app for several rows at once.</summary>
        public bool Loads => _columns.Any(column => column.Load is not null);

        /// <summary>The values of the columns as they are, for a file.</summary>
        public async Task<List<object?[]>> RawAsync(KalvatoContext context, IReadOnlyList<object?[]> rows)
        {
            var data = rows.Select(Data).ToList();
            var loaded = await LoadAsync(context, data);
            return [.. data.Select((row, index) => _columns.Select(column =>
                loaded.TryGetValue(column, out var found) ? found[index] : column.Path is null ? column.Compute!(row) : row.Values[column.Path.Text]).ToArray())];
        }

        public async Task<List<RecordResult>> ReadAsync(IEnumerable<object?[]> rows)
        {
            var data = rows.Select(Data).ToList();
            var loaded = await LoadAsync(_context, data);
            return [.. data.Select((row, index) => Read(row, column => loaded.TryGetValue(column, out var found) ? found[index] : column.Compute!(row)))];
        }

        private RecordData Data(object?[] row)
        {
            var values = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            for (var index = 0; index < row.Length; index++)
            {
                values[Paths[index]] = row[index];
            }

            return new(values);
        }

        private async Task<Dictionary<ColumnDefinition, IReadOnlyList<object?>>> LoadAsync(KalvatoContext context, IReadOnlyList<RecordData> rows)
        {
            var loaded = new Dictionary<ColumnDefinition, IReadOnlyList<object?>>();
            foreach (var column in rows.Count == 0 ? [] : _columns.Where(column => column.Load is not null))
            {
                var found = await column.Load!(context, rows);
                loaded[column] = found.Count == rows.Count ? found
                    : throw new KalvatoConfigurationException($"The column '{column.Name}' got {rows.Count} rows and returned {found.Count} values. It must return one value for each row.");
            }

            return loaded;
        }

        private RecordResult Read(RecordData data, Func<ColumnDefinition, object?> compute)
        {
            var values = data.Values;
            var key = _resource.Entity.Key.Select(name => values[name]).ToList();
            var shown = new Dictionary<string, object?>();
            Dictionary<string, string>? links = null;
            Dictionary<string, string>? related = null;
            foreach (var column in _columns)
            {
                shown[column.Name] = Show(column, column.Path is null ? compute(column) : values[column.Path.Text]);
                if (column.DescriptionPath is { } description)
                {
                    shown[description] = ValueCodec.ToJson(values[description]);
                }

                if (ForeignKey(column) is { Count: > 0 } foreignKey && foreignKey.All(name => values[name] is not null))
                {
                    (related ??= [])[column.Name] = ValueCodec.WriteKey(foreignKey.Select(name => values[name]));
                }

                if ((column.Link is null ? Address(column, column.Path is null ? null : values[column.Path.Text]) : column.Link(data)) is { } link && IsSafe(link))
                {
                    (links ??= [])[column.Name] = link;
                }
            }

            return new RecordResult(
                ValueCodec.WriteKey(key),
                Title(_showsTitle ? values[_resource.TitlePath] : null, key),
                shown,
                links,
                related,
                [.. _abilities.Where(ability => ability.Condition?.Matches(path => data[path]) ?? true).Select(ability => ability.Name)])
            {
                Group = _group is null ? null : ValueCodec.ToJson(values[_group]),
                Start = _calendar is null ? null : ValueCodec.ToJson(values[_calendar.Path!]),
                End = _calendar?.EndPath is { } end ? ValueCodec.ToJson(values[end]) : null,
                Tone = _showsTitle ? _resource.Table.RowTone?.Invoke(data) : null,
            };
        }
    }
}

/// <summary>An open list: a resource, or linked records of one record.</summary>
/// <param name="Resource">The resource.</param>
/// <param name="Via">The parent record, for linked records.</param>
public sealed record ResourceView(ResourceDefinition Resource, LinkedFrom? Via)
{
    /// <summary>The link that was followed.</summary>
    public RelationDefinition? Relation { get; init; }

    /// <summary>The resource of the parent record.</summary>
    public ResourceDefinition? ParentResource { get; init; }
}
