using Kalvato.Data;
using Kalvato.Resources;

namespace Kalvato.Engine;

/// <summary>Describes a resource to the browser. It holds only what this user may see.</summary>
public sealed record ResourceSchema
{
    /// <summary>The name used in addresses.</summary>
    public required string Name { get; init; }

    /// <summary>The label of one record.</summary>
    public required string Label { get; init; }

    /// <summary>The label of the list.</summary>
    public required string PluralLabel { get; init; }

    /// <summary>The name of a Lucide icon.</summary>
    public string? Icon { get; init; }

    /// <summary>What the user can do with the resource.</summary>
    public required IReadOnlyList<string> Abilities { get; init; }

    /// <summary>The columns of the list.</summary>
    public required IReadOnlyList<ColumnSchema> Columns { get; init; }

    /// <summary>The filters of the list.</summary>
    public required IReadOnlyList<FilterSchema> Filters { get; init; }

    /// <summary>The values a list can be grouped by.</summary>
    public required IReadOnlyList<Choice> Groups { get; init; }

    /// <summary>The order when the user has not picked one.</summary>
    public required IReadOnlyList<Sort> DefaultSort { get; init; }

    /// <summary>Rows on a page.</summary>
    public required int PageSize { get; init; }

    /// <summary>Text for an empty list.</summary>
    public string? EmptyText { get; init; }

    /// <summary>The values on the page of a record.</summary>
    public required IReadOnlyList<ColumnSchema> Entries { get; init; }

    /// <summary>Lists of linked records on the page of a record.</summary>
    public required IReadOnlyList<RelationSchema> Relations { get; init; }
}

/// <summary>Describes a column to the browser.</summary>
public sealed record ColumnSchema(
    string Name, string Label, DisplayKind Kind, string Type, bool Sortable, bool Searchable, bool Hidden,
    string? Currency, int? Decimals, string? Description, IReadOnlyList<Choice>? Choices, string? LinksTo, bool Computed);

/// <summary>Describes a filter to the browser.</summary>
public sealed record FilterSchema(string Name, string Label, FilterKind Kind, string? Type, IReadOnlyList<Choice>? Choices, string? OptionsFrom);

/// <summary>Describes a list of linked records to the browser.</summary>
public sealed record RelationSchema(string Name, string Label, string? Resource, string Kind);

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

        var relations = new List<RelationSchema>();
        foreach (var relation in view.Via is null ? resource.Relations : [])
        {
            if (await CanAsync(context, relation.Related, Ability.View))
            {
                relations.Add(new RelationSchema(relation.Name, relation.Label, relation.Related.Primary?.Name, relation.Navigation.Kind == NavigationKind.ManyToMany ? "manyToMany" : "collection"));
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
            DefaultSort = resource.Table.DefaultSort,
            PageSize = resource.Table.PageSize,
            EmptyText = resource.Table.EmptyText,
            Entries = await ColumnsAsync(context, resource, resource.Entries),
            Relations = relations,
        };
    }

    private async Task<IReadOnlyList<string>> AbilitiesAsync(KalvatoContext context, ResourceDefinition resource)
    {
        var abilities = new List<string>();
        foreach (var ability in Enum.GetValues<Ability>())
        {
            if (Supports(resource, ability) && await CanAsync(context, resource, ability))
            {
                abilities.Add(System.Text.Json.JsonNamingPolicy.CamelCase.ConvertName(ability.ToString()));
            }
        }

        return abilities;
    }

    private static bool Supports(ResourceDefinition resource, Ability ability) => ability == Ability.View;

    private async Task<IReadOnlyList<ColumnSchema>> ColumnsAsync(KalvatoContext context, ResourceDefinition resource, IEnumerable<ColumnDefinition> columns)
    {
        var result = new List<ColumnSchema>();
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
                column.Currency, column.Decimals, column.DescriptionPath, column.Choices, linksTo, column.Path is null));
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
