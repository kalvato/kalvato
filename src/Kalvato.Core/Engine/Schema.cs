using Kalvato.Actions;
using Kalvato.Data;
using Kalvato.Forms;
using Kalvato.Languages;
using Kalvato.Resources;

namespace Kalvato.Engine;

/// <summary>Describes a resource to the browser. It holds only what this user may see.</summary>
public sealed record ResourceSchema
{
    /// <summary>The name used in addresses.</summary>
    public required string Name { get; init; }

    /// <summary>The label of one record.</summary>
    [Translated]
    public required string Label { get; init; }

    /// <summary>The label of the list.</summary>
    [Translated]
    public required string PluralLabel { get; init; }

    /// <summary>The name of a Lucide icon.</summary>
    public string? Icon { get; init; }

    /// <summary>What the user can do with the resource.</summary>
    public required IReadOnlyList<string> Abilities { get; init; }

    /// <summary>The columns of the list.</summary>
    public required IReadOnlyList<ColumnSchema> Columns { get; init; }

    /// <summary>The filters of the list.</summary>
    public required IReadOnlyList<FilterSchema> Filters { get; init; }

    /// <summary>The tabs above the list.</summary>
    public IReadOnlyList<TabSchema> Tabs { get; init; } = [];

    /// <summary>The other ways to look at the list.</summary>
    public IReadOnlyList<ViewSchema> Views { get; init; } = [];

    /// <summary>The way that opens first.</summary>
    public ListViewKind FirstView { get; init; }

    /// <summary>True when the user can change the order of the records.</summary>
    public bool Ordered { get; init; }

    /// <summary>The values a list can be grouped by.</summary>
    public required IReadOnlyList<Choice> Groups { get; init; }

    /// <summary>The order when the user has not picked one.</summary>
    public required IReadOnlyList<Sort> DefaultSort { get; init; }

    /// <summary>Rows on a page.</summary>
    public required int PageSize { get; init; }

    /// <summary>Text for an empty list.</summary>
    [Translated]
    public string? EmptyText { get; init; }

    /// <summary>The values on the page of a record.</summary>
    public required IReadOnlyList<ColumnSchema> Entries { get; init; }

    /// <summary>Lists of linked records on the page of a record.</summary>
    public required IReadOnlyList<RelationSchema> Relations { get; init; }

    /// <summary>How the values on the page of a record are placed.</summary>
    public required LayoutNode ViewLayout { get; init; }

    /// <summary>The buttons that run C# code.</summary>
    public required IReadOnlyList<ActionSchema> Actions { get; init; }

    /// <summary>True when the form opens beside the list.</summary>
    public bool EditInPanel { get; init; }

    /// <summary>True when the table holds one record.</summary>
    public bool Single { get; init; }

    /// <summary>True when a record can be copied.</summary>
    public bool Duplicate { get; init; }

    /// <summary>True when deleted records are kept.</summary>
    public bool KeepsDeleted { get; init; }

    /// <summary>True when existing records can be attached to this list.</summary>
    public bool Attach { get; init; }
}

/// <summary>Describes a column to the browser.</summary>
public sealed record ColumnSchema(
    string Name, [property: Translated] string Label, DisplayKind Kind, string Type, bool Sortable, bool Searchable, bool Hidden,
    string? Currency, int? Decimals, string? Description, IReadOnlyList<Choice>? Choices, string? LinksTo, bool Computed, bool Editable, string? Component)
{
    /// <summary>The number that fills a bar or a row of stars.</summary>
    public decimal? Max { get; init; }

    /// <summary>True when a date is shown as the time that has passed.</summary>
    public bool Relative { get; init; }

    /// <summary>True when a button copies the value.</summary>
    public bool Copyable { get; init; }

    /// <summary>True when a long text is shown completely.</summary>
    public bool Wrapped { get; init; }

    /// <summary>True when the value stands out.</summary>
    public bool Strong { get; init; }

    /// <summary>Text before the value.</summary>
    [Translated]
    public string? Prefix { get; init; }

    /// <summary>Text after the value.</summary>
    [Translated]
    public string? Suffix { get; init; }

    /// <summary>A heading that is shared with the columns beside it.</summary>
    [Translated]
    public string? Heading { get; init; }
}

/// <summary>Describes an action to the browser.</summary>
public sealed record ActionSchema(string Name, [property: Translated] string Label, string? Icon, Tone Tone, IReadOnlyList<ActionPlace> Places, [property: Translated] string? Confirm, bool HasForm);

/// <summary>Describes a filter to the browser.</summary>
public sealed record FilterSchema(string Name, [property: Translated] string Label, FilterKind Kind, string? Type, IReadOnlyList<Choice>? Choices, string? OptionsFrom);

/// <summary>Describes a list of linked records to the browser.</summary>
public sealed record RelationSchema(string Name, [property: Translated] string Label, string? Resource, string Kind);

/// <summary>Describes a tab above a list.</summary>
/// <param name="Name">The name.</param>
/// <param name="Label">The label.</param>
/// <param name="Icon">An icon.</param>
/// <param name="Tone">The color of the number.</param>
public sealed record TabSchema(string Name, [property: Translated] string Label, string? Icon, Tone Tone);

/// <summary>Describes a way to look at a list.</summary>
/// <param name="Kind">The way.</param>
/// <param name="Field">The field that a drag changes. Null when the user cannot move records.</param>
/// <param name="EndField">The field with the last day, for a drag in a calendar.</param>
/// <param name="Type">The type of the value that places a record.</param>
/// <param name="Choices">The columns of a board.</param>
/// <param name="CanBeEmpty">True when a record can have no value.</param>
public sealed record ViewSchema(ListViewKind Kind, string? Field, string? EndField, string? Type, IReadOnlyList<Choice>? Choices, bool CanBeEmpty);

public sealed partial class PanelEngine
{
    /// <summary>Describes a list or resource as this user may see it.</summary>
    public async Task<ResourceSchema> DescribeAsync(KalvatoContext context, ResourceView view)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(view);
        var resource = view.Resource;
        var filters = new List<FilterSchema>();
        foreach (var filter in resource.Table.Filters)
        {
            if (await CanUseAsync(context, resource, filter))
            {
                filters.Add(new FilterSchema(filter.Name, filter.Label, filter.Kind, filter.Path is null ? null : TypeName(filter.Path.Type), filter.Choices, filter.Navigation?.Name));
            }
        }

        var groups = new List<Choice>();
        foreach (var group in resource.Table.Groups)
        {
            if (await AllVisibleAsync(context, resource.Entity, [group]))
            {
                groups.Add(new Choice(group, Defaults.Label(DataPath.Resolve(resource.Entity, group))));
            }
        }

        var views = new List<ViewSchema>();
        foreach (var item in resource.Table.Views)
        {
            if (await AllVisibleAsync(context, resource.Entity, new[] { item.Path, item.EndPath }.OfType<string>()))
            {
                views.Add(new ViewSchema(
                    item.Kind, await MovesAsync(context, view, item.Parent?.Name ?? item.Path), await MovesAsync(context, view, item.EndPath),
                    item.Path is null ? null : TypeName(resource.Entity.FindProperty(item.Path)!.Type), item.Choices,
                    item.Path is not null && resource.Entity.FindProperty(item.Path)!.IsNullable));
            }
        }

        var relations = new List<RelationSchema>();
        foreach (var relation in view.Via is null ? resource.Relations : [])
        {
            if (await CanAsync(context, relation.Related, Ability.View))
            {
                relations.Add(new RelationSchema(relation.Name, relation.Label, relation.Related.Primary?.Name, relation.Navigation.Kind == NavigationKind.ManyToMany ? "manyToMany" : "collection"));
            }
        }

        var entries = await ColumnsAsync(context, resource, resource.Entries);
        var actions = new List<ActionSchema>();
        foreach (var action in resource.Actions)
        {
            if (await CanRunAsync(context, action))
            {
                actions.Add(new ActionSchema(
                    action.Name, action.Label, action.Icon, action.Tone, [.. Enum.GetValues<ActionPlace>().Where(place => action.Places.HasFlag(place))], action.Confirm, action.Form is not null));
            }
        }

        return new ResourceSchema
        {
            Name = resource.Name,
            Label = resource.Label,
            PluralLabel = view.Relation?.Label ?? resource.PluralLabel,
            Icon = resource.Icon,
            Abilities = await AbilitiesAsync(context, resource),
            Columns = await ColumnsAsync(context, resource, resource.Table.Columns),
            Filters = filters,
            Groups = groups,
            Tabs = [.. resource.Table.Tabs.Select(tab => new TabSchema(tab.Name, tab.Label, tab.Icon, tab.Tone))],
            Views = views,
            FirstView = views.Exists(item => item.Kind == resource.Table.FirstView) ? resource.Table.FirstView : ListViewKind.Table,
            Ordered = await CanOrderAsync(context, view),
            DefaultSort = resource.Table.DefaultSort,
            PageSize = resource.Table.PageSize,
            EmptyText = resource.Table.EmptyText,
            Entries = entries,
            Relations = relations,
            ViewLayout = resource.ViewLayout.Only(entries.Select(entry => entry.Name).ToHashSet(StringComparer.OrdinalIgnoreCase)),
            Actions = actions,
            EditInPanel = resource.EditInPanel || view.Via is not null,
            Single = resource.IsSingle,
            Duplicate = resource.CanDuplicate,
            KeepsDeleted = resource.SoftDelete is not null,
            Attach = view is { Via.Navigation.Kind: NavigationKind.ManyToMany, ParentResource: { } parent }
                && Supports(parent, Ability.Update) && await CanAsync(context, parent, Ability.Update),
        };
    }

    /// <summary>The field that moves a record on a board, calendar or tree, when this user may change it.</summary>
    private async Task<string?> MovesAsync(KalvatoContext context, ResourceView view, string? path)
    {
        var form = view.Resource.Form;
        return path is not null && (form.Find(path) ?? form.FindWriter(path)) is { IsReadOnly: false } field
            && await CanUseAsync(context, view.Resource, Ability.Update) && await IsAllowedAsync(view, field, context)
            && !await IsRestrictedAsync(view.Resource, field.Writes.Append(field.Name), context) ? field.Name : null;
    }

    private async Task<bool> CanOrderAsync(KalvatoContext context, ResourceView view) =>
        view.Resource is { Table.OrderPath: { } path, Entity.IsReadOnly: false, Writer: null }
        && await CanUseAsync(context, view.Resource, Ability.Update) && await AllVisibleAsync(context, view.Resource.Entity, [path])
        && !await IsRestrictedAsync(view.Resource, [path], context);

    private async Task<IReadOnlyList<string>> AbilitiesAsync(KalvatoContext context, ResourceDefinition resource)
    {
        var abilities = new List<string>();
        foreach (var ability in Enum.GetValues<Ability>())
        {
            if (Supports(resource, ability) && await CanAsync(context, resource, ability) && (ability != Ability.History || await HasHistoryAsync(context, resource)) && (ability != Ability.Comment || KeepsData(context)))
            {
                abilities.Add(System.Text.Json.JsonNamingPolicy.CamelCase.ConvertName(ability.ToString()));
            }
        }

        return abilities;
    }

    /// <summary>True when the data can do it and the user may.</summary>
    internal async Task<bool> CanUseAsync(KalvatoContext context, ResourceDefinition resource, Ability ability) =>
        Supports(resource, ability) && await CanAsync(context, resource, ability);

    private static bool Supports(ResourceDefinition resource, Ability ability) => ability switch
    {
        Ability.View => true,
        Ability.Create => !resource.Entity.IsReadOnly || resource.Writer?.Create is not null,
        Ability.Update => !resource.Entity.IsReadOnly || resource.Writer?.Update is not null,
        Ability.Delete => !resource.Entity.IsReadOnly || resource.Writer?.Delete is not null,
        Ability.Restore or Ability.ForceDelete => !resource.Entity.IsReadOnly && resource.SoftDelete is not null,
        Ability.Export => !resource.IsSingle,
        Ability.Import => CanImport(resource),
        Ability.History => resource.KeepsHistory && resource.Entity.Key.Count > 0,
        Ability.Comment => resource.KeepsComments && resource.Entity.Key.Count > 0,
        _ => false,
    };

    private async Task<IReadOnlyList<ColumnSchema>> ColumnsAsync(KalvatoContext context, ResourceDefinition resource, IEnumerable<ColumnDefinition> columns)
    {
        var result = new List<ColumnSchema>();
        var canUpdate = Supports(resource, Ability.Update) && await CanAsync(context, resource, Ability.Update);
        foreach (var column in await VisibleAsync(context, resource, columns))
        {
            string? linksTo = null;

            // A linked record's name leads to its page. The key is already on this row, so nothing extra is loaded.
            if (column.Path is { Navigations: [{ HoldsForeignKey: true } navigation], Property: not null }
                && column.Path.Property.Name == (Panel.Find(navigation.Target)?.TitlePath ?? "")
                && navigation.TargetKey.SequenceEqual(navigation.Target.Key)
                && Panel.Find(navigation.Target) is { } target && await CanAsync(context, target, Ability.View))
            {
                linksTo = target.Name;
            }

            result.Add(new ColumnSchema(
                column.Name, column.Label, column.Kind, column.Path is null ? "text" : TypeName(column.Path.Type), column.IsSortable, column.IsSearchable, column.IsHidden,
                column.Currency, column.Decimals, column.DescriptionPath, column.Choices, linksTo, column.Path is null,
                column.IsEditable && canUpdate && resource.Form.Find(column.Name) is not null, column.Component)
            {
                Max = column.Max,
                Relative = column.IsRelative,
                Copyable = column.IsCopyable,
                Wrapped = column.IsWrapped,
                Strong = column.IsStrong,
                Prefix = column.Prefix,
                Suffix = column.Suffix,
                Heading = column.Heading,
            });
        }

        return result;
    }

    /// <summary>A short type name that the browser understands.</summary>
    internal static string TypeName(Type type) =>
        type == typeof(string) ? "text"
        : type == typeof(bool) ? "boolean"
        : type == typeof(DateOnly) ? "date"
        : type == typeof(DateTime) || type == typeof(DateTimeOffset) ? "dateTime"
        : type == typeof(TimeOnly) || type == typeof(TimeSpan) ? "time"
        : Defaults.IsWholeNumber(type) ? "integer"
        : Defaults.IsNumber(type) ? "number"
        : type.IsEnum ? "choice"
        : "text";
}
