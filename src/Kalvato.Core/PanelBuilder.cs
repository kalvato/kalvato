using System.Reflection;
using Kalvato.Data;
using Kalvato.Resources;

namespace Kalvato;

/// <summary>Sets up one panel: its data, resources and look.</summary>
public class PanelBuilder
{
    /// <summary>Creates a builder.</summary>
    /// <param name="name">The name of the panel. The first panel is called "default".</param>
    public PanelBuilder(string name) => Name = name;

    /// <summary>The name of the panel.</summary>
    public string Name { get; }

    /// <summary>The name shown in the panel.</summary>
    public string BrandName { get; set; } = "Kalvato";

    /// <summary>The databases of the panel.</summary>
    public IList<IDataProvider> Providers { get; } = [];

    internal List<Resource> Resources { get; } = [];

    internal Func<EntityModel, bool>? AllTables { get; private set; }

    /// <summary>Adds a resource.</summary>
    /// <typeparam name="TResource">A class that derives from <see cref="Resource{T}"/>.</typeparam>
    public PanelBuilder AddResource<TResource>() where TResource : Resource, new() => AddResource(new TResource());

    /// <summary>Adds a resource.</summary>
    public PanelBuilder AddResource(Resource resource)
    {
        Resources.Add(resource);
        return this;
    }

    /// <summary>Adds every resource class in the assembly that contains a type.</summary>
    /// <typeparam name="T">Any type in the assembly.</typeparam>
    public PanelBuilder AddResourcesFromAssemblyContaining<T>() => AddResourcesFrom(typeof(T).Assembly);

    /// <summary>Adds every resource class in an assembly, except private classes inside another class.</summary>
    public PanelBuilder AddResourcesFrom(Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        foreach (var type in assembly.GetTypes().Where(type => type is { IsAbstract: false, ContainsGenericParameters: false, IsNestedPrivate: false } && type.IsSubclassOf(typeof(Resource)))
                     .OrderBy(type => type.FullName, StringComparer.Ordinal))
        {
            if (type.GetConstructor(Type.EmptyTypes) is null)
            {
                throw new KalvatoConfigurationException($"{type.Name} needs a constructor without parameters. Get services from the context inside your rules instead.");
            }

            Resources.Add((Resource)Activator.CreateInstance(type)!);
        }

        return this;
    }

    /// <summary>
    /// Shows every table that has no resource class. This also happens when a panel has no resource at all.
    /// </summary>
    /// <param name="where">Chooses which tables to show.</param>
    public PanelBuilder AddAllTables(Func<EntityModel, bool>? where = null)
    {
        AllTables = where ?? (_ => true);
        return this;
    }
}

/// <summary>A panel after setup.</summary>
public sealed class Panel
{
    private readonly Dictionary<EntityModel, Dictionary<string, List<AccessRule>>> _restrictions = [];

    private Panel(PanelBuilder options) => Options = options;

    /// <summary>The settings.</summary>
    public PanelBuilder Options { get; }

    /// <summary>The name of the panel.</summary>
    public string Name => Options.Name;

    /// <summary>The resources in menu order.</summary>
    public IReadOnlyList<ResourceDefinition> Resources { get; private set; } = [];

    /// <summary>Finds a resource by the name in its address.</summary>
    public ResourceDefinition? Find(string name) => Resources.FirstOrDefault(resource => resource.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    /// <summary>Finds the first resource of an entity.</summary>
    public ResourceDefinition? Find(EntityModel entity) => Resources.FirstOrDefault(resource => resource.Entity == entity);

    /// <summary>Reads the databases and applies the setup.</summary>
    /// <param name="options">The settings.</param>
    /// <param name="services">Services of a scope.</param>
    /// <param name="cancellationToken">Stops the work.</param>
    public static async Task<Panel> BuildAsync(PanelBuilder options, IServiceProvider services, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        var panel = new Panel(options);
        var models = new List<(IDataProvider Provider, DataModel Model)>();
        foreach (var provider in options.Providers)
        {
            models.Add((provider, await provider.GetModelAsync(services, cancellationToken)));
        }

        var definitions = new List<ResourceDefinition>();
        foreach (var resource in options.Resources)
        {
            var (provider, entity) = await FindSourceAsync(resource, models, services, cancellationToken);
            var name = resource.Name ?? Names.Slug(Names.Plural(resource.SourceQuery is null ? entity.Name : resource.EntityType.Name));
            var definition = new ResourceDefinition(entity, provider, name, resource.EntityType);
            resource.Apply(definition);
            definitions.Add(definition);
        }

        if (options.AllTables is not null || options.Resources.Count == 0)
        {
            var known = definitions.Select(definition => definition.Entity).ToHashSet();
            var schemas = models.SelectMany(item => item.Model.Entities).Select(entity => entity.Schema).Distinct().Count();
            foreach (var (provider, model) in models)
            {
                foreach (var entity in model.Entities.Where(entity => !known.Contains(entity) && (options.AllTables?.Invoke(entity) ?? true)))
                {
                    var slug = Names.Slug(Names.Plural(entity.Name));
                    if (definitions.Exists(definition => definition.Name == slug))
                    {
                        slug = Names.Slug($"{entity.Schema} {Names.Plural(entity.Name)}");
                    }

                    definitions.Add(new ResourceDefinition(entity, provider, slug)
                    {
                        // Large databases use schemas as areas, so the menu follows them.
                        Group = schemas > 1 && entity.Schema is { } schema ? Names.Label(schema) : null,
                        SoftDelete = Defaults.SoftDelete(entity),
                    });
                }
            }
        }

        if (definitions.GroupBy(definition => definition.Name).FirstOrDefault(group => group.Count() > 1) is { } twice)
        {
            throw new KalvatoConfigurationException($"Two resources are called '{twice.Key}'. Override Name in one of them.");
        }

        panel.Resources = [.. definitions.OrderBy(definition => definition.Order)];
        foreach (var definition in definitions)
        {
            Defaults.Complete(definition);
        }

        foreach (var definition in definitions)
        {
            panel.CompleteRelations(definition);
            panel.AddRestrictions(definition);
        }

        return panel;
    }

    /// <summary>Returns the rules a user must pass to see a value, wherever it is shown.</summary>
    internal IEnumerable<AccessRule> RestrictionsOf(EntityModel entity, string property) =>
        _restrictions.TryGetValue(entity, out var rules) && rules.TryGetValue(property, out var found) ? found : [];

    private static async Task<(IDataProvider Provider, EntityModel Entity)> FindSourceAsync(
        Resource resource, List<(IDataProvider Provider, DataModel Model)> models, IServiceProvider services, CancellationToken cancellationToken)
    {
        if (resource.SourceQuery is { } sql)
        {
            var source = models.Select(model => model.Provider).OfType<IQuerySource>().FirstOrDefault()
                ?? throw new KalvatoConfigurationException($"{resource.GetType().Name} has a SourceQuery, which needs a SQL database. Call AddSql on the panel.");
            return ((IDataProvider)source, await source.DescribeAsync(services, resource.EntityType.Name, sql, resource.SourceKey, cancellationToken));
        }

        foreach (var (provider, model) in models)
        {
            var entity = resource.SourceTable is { } table ? FindTable(model, table)
                : model.Find(resource.EntityType)
                ?? (provider is IQuerySource ? ClassMap.FindTable(model, resource.EntityType) : null);
            if (entity is not null)
            {
                if (resource.EntityType != typeof(Row))
                {
                    ClassMap.Apply(model, entity, resource.EntityType);
                }

                return (provider, entity);
            }
        }

        throw new KalvatoConfigurationException(
            $"No table was found for {resource.GetType().Name}. " +
            (models.Count == 0 ? "The panel has no database. Call AddEntityFramework or AddSql." : $"Check that {resource.EntityType.Name} is in your DbContext, or override SourceTable."));
    }

    private static EntityModel? FindTable(DataModel model, string text)
    {
        var dot = text.IndexOf('.', StringComparison.Ordinal);
        return (dot < 0 ? null : model.Entities.FirstOrDefault(entity => entity.IsTable(text[..dot], text[(dot + 1)..])))
            ?? model.Entities.FirstOrDefault(entity => entity.IsTable(null, text));
    }

    private void CompleteRelations(ResourceDefinition definition)
    {
        if (definition.Relations.Count == 0)
        {
            foreach (var navigation in definition.Entity.Navigations.Where(n => n.Kind != NavigationKind.Reference).Take(6))
            {
                definition.Relations.Add(new RelationDefinition { Name = navigation.Name, Label = Names.Label(navigation.Name), Navigation = navigation });
            }
        }

        foreach (var relation in definition.Relations)
        {
            var primary = Find(relation.Navigation.Target);
            var related = new ResourceDefinition(relation.Navigation.Target, definition.Provider, primary?.Name ?? Names.Slug(relation.Navigation.Target.Name), primary?.Form.Type) { Primary = primary };
            if (primary is not null)
            {
                (related.Label, related.PluralLabel, related.TitlePath, related.Icon) = (primary.Label, primary.PluralLabel, primary.TitlePath, primary.Icon);
            }

            relation.Configure?.Invoke(related);
            if (primary is not null && related.Table.Columns.Count == 0)
            {
                // The parent is already on the page, so its own column adds nothing.
                related.Table.Columns.AddRange(primary.Table.Columns.Where(column =>
                    column.Path is null || column.Path.Navigations.Count == 0 || !column.Path.Navigations[0].LocalKey.SequenceEqual(relation.Navigation.TargetKey) || relation.Navigation.Kind == NavigationKind.ManyToMany));
                related.Table.DefaultSort.AddRange(primary.Table.DefaultSort);
            }

            if (primary is not null)
            {
                Inherit(related, primary);
            }

            Defaults.Complete(related);
            related.Table.PageSize = Math.Min(related.Table.PageSize, 10);
            relation.Related = related;
            AddRestrictions(related);
        }
    }

    /// <summary>A list on another page works like the resource itself, except where the page says otherwise.</summary>
    private static void Inherit(ResourceDefinition related, ResourceDefinition primary)
    {
        if (related.Form.Fields.Count == 0)
        {
            related.Form.Fields.AddRange(primary.Form.Fields);
            related.Form.Layout.Children.AddRange(primary.Form.Layout.Children);
            related.Form.Layout.Columns = primary.Form.Layout.Columns;
        }

        related.Actions.AddRange(primary.Actions.Where(action => action.NeedsRecord && !related.Actions.Exists(item => item.Name == action.Name)));
        related.SoftDelete ??= primary.SoftDelete;
        related.Writer ??= primary.Writer;
        related.Validators.InsertRange(0, primary.Validators);
        related.BeforeSave.InsertRange(0, primary.BeforeSave);
        related.AfterSave.InsertRange(0, primary.AfterSave);
        related.BeforeDelete.InsertRange(0, primary.BeforeDelete);
        foreach (var (name, rules) in primary.EditRestrictions)
        {
            related.EditRestrictions.TryAdd(name, rules);
        }
    }

    private void AddRestrictions(ResourceDefinition definition)
    {
        if (!_restrictions.TryGetValue(definition.Entity, out var entity))
        {
            _restrictions[definition.Entity] = entity = new(StringComparer.OrdinalIgnoreCase);
        }

        foreach (var (property, rules) in definition.Restrictions)
        {
            entity[property] = [.. entity.GetValueOrDefault(property) ?? [], .. rules];
        }
    }
}
