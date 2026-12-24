using System.Linq.Expressions;
using Kalvato.Data;

namespace Kalvato.Resources;

/// <summary>A list of linked records on the page of a record.</summary>
public sealed class RelationDefinition
{
    /// <summary>The name used in addresses.</summary>
    public required string Name { get; init; }

    /// <summary>The label.</summary>
    public required string Label { get; set; }

    /// <summary>The link to follow.</summary>
    public required NavigationModel Navigation { get; init; }

    /// <summary>The list and rules of the linked records.</summary>
    public ResourceDefinition Related { get; internal set; } = null!;

    internal Action<ResourceDefinition>? Configure { get; init; }
}

public sealed partial class ResourceBuilder<T>
{
    /// <summary>Shows linked records on the page of a record. Without setup, it looks like the resource of those records.</summary>
    /// <typeparam name="TRelated">The linked entity.</typeparam>
    /// <param name="navigation">A one-to-many or many-to-many link.</param>
    /// <param name="configure">Changes the list for this page.</param>
    public ResourceBuilder<T> Relation<TRelated>(
        Expression<Func<T, IEnumerable<TRelated>?>> navigation, Action<ResourceBuilder<TRelated>>? configure = null)
        where TRelated : class =>
        AddRelation(DataPath.FromExpression(navigation), null, configure is null ? null : definition => configure(new(definition)));

    /// <summary>Shows linked records by the name of the link.</summary>
    public ResourceBuilder<T> Relation(string navigation, string? label = null, Action<ResourceBuilder<Row>>? configure = null) =>
        AddRelation(navigation, label, configure is null ? null : definition => configure(new(definition)));

    private ResourceBuilder<T> AddRelation(string name, string? label, Action<ResourceDefinition>? configure)
    {
        var navigation = Definition.Entity.FindNavigation(name);
        if (navigation is null || navigation.Kind == NavigationKind.Reference)
        {
            throw new KalvatoConfigurationException($"'{name}' is not a list of linked records on {Definition.Entity.Name}.");
        }

        Definition.Relations.Add(new RelationDefinition
        {
            Name = navigation.Name,
            Label = label ?? Names.Label(navigation.Name),
            Navigation = navigation,
            Configure = configure,
        });
        return this;
    }
}
