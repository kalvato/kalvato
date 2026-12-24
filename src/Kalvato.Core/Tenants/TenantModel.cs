using Kalvato.Data;
using Kalvato.Resources;

namespace Kalvato.Tenants;

/// <summary>Knows for every table how its rows lead to their tenant. A table without an answer stays closed.</summary>
internal sealed class TenantModel
{
    private readonly HashSet<EntityModel> _shared = [];
    private readonly Dictionary<EntityModel, Way> _ways = [];

    /// <summary>How to get from a row to the key of its tenant.</summary>
    /// <param name="Path">The path of the value that equals the key.</param>
    /// <param name="Property">The same value, when the row holds it itself.</param>
    private sealed record Way(string Path, PropertyModel? Property);

    private TenantModel(TenantOptions options, IDataProvider provider, EntityModel entity) => (Options, Provider, Entity) = (options, provider, entity);

    public TenantOptions Options { get; }

    public IDataProvider Provider { get; }

    /// <summary>The entity that stands for a tenant.</summary>
    public EntityModel Entity { get; }

    public PropertyModel Key => Entity.FindProperty(Entity.Key[0])!;

    public string Label => Options.Label ?? Names.Label(Entity.Name);

    public string TitlePath { get; private init; } = "";

    /// <summary>True when every tenant sees the same rows.</summary>
    public bool IsShared(EntityModel entity) => _shared.Contains(entity);

    /// <summary>The value of a row that holds the key of its tenant. Null when another row leads to the tenant.</summary>
    public PropertyModel? OwnKey(EntityModel entity) => _ways.GetValueOrDefault(entity)?.Property;

    /// <summary>The rows of one tenant. Without a tenant there are none, so a forgotten check shows nothing.</summary>
    public Filter? Filter(EntityModel entity, string? tenantKey)
    {
        if (IsShared(entity))
        {
            return null;
        }

        var path = entity == Entity ? Entity.Key[0] : _ways.GetValueOrDefault(entity)?.Path;
        return path is null || tenantKey is null || ValueCodec.ReadKey(Entity, tenantKey) is not [var key]
            ? Data.Filter.Never : Data.Filter.Where(path, FilterOperator.Equal, key);
    }

    public static TenantModel Build(TenantOptions options, IReadOnlyList<(IDataProvider Provider, DataModel Model)> models, IReadOnlyList<ResourceDefinition> resources)
    {
        var (provider, entity) = Find(models, resources, options.Type, null)
            ?? throw new KalvatoConfigurationException($"The tenant {options.Type.Name} has no table in the databases of this panel.");
        if (entity.Key.Count != 1)
        {
            throw new KalvatoConfigurationException($"The tenant {entity.Name} needs a key with exactly one value.");
        }

        var result = new TenantModel(options, provider, entity)
        {
            TitlePath = DataPath.Resolve(entity, options.TitlePath ?? ResourceDefinition.DefaultTitle(entity)).Text,
        };
        foreach (var (type, table) in options.Shared)
        {
            var (_, shared) = Find(models, resources, type, table) ?? throw Unknown(type, table);
            result._shared.Add(shared == entity ? throw new KalvatoConfigurationException($"{entity.Name} is the tenant itself, so it cannot be shared.") : shared);
        }

        foreach (var (type, table, path) in options.Owners)
        {
            var (_, owned) = Find(models, resources, type, table) ?? throw Unknown(type, table);
            result._ways[owned] = result.Read(owned, path);
        }

        foreach (var item in models.SelectMany(model => model.Model.Entities).Concat(resources.Select(resource => resource.Entity)).Distinct().Where(item => item != entity && !result._shared.Contains(item) && !result._ways.ContainsKey(item)).ToList())
        {
            if (result.Search(item) is { Count: 1 } found)
            {
                result._ways[item] = result.Read(item, found[0]);
            }
        }

        return result;
    }

    /// <summary>Stops the setup when a page would be empty for everybody, or would show something about other tenants.</summary>
    public void Check(ResourceDefinition resource)
    {
        var entity = resource.Entity;
        if (entity != Entity && !IsShared(entity) && !_ways.ContainsKey(entity))
        {
            var found = Search(entity);
            throw new KalvatoConfigurationException(
                (found.Count > 1 ? $"{entity.Name} leads to {Entity.Name} in more than one way: {string.Join(", ", found)}. Choose one" : $"Nothing links {entity.Name} to {Entity.Name}. Say how it belongs to one")
                + $" with Owner<{entity.Name}>(...) in the setup of the tenants, or call Share<{entity.Name}>() when every {Label.ToLowerInvariant()} may see all of it.");
        }

        var paths = resource.Table.Columns.Concat(resource.Entries).SelectMany(column => new[] { column.Path?.Text, column.DescriptionPath }.Concat(column.Needs).Concat(column.LinkNeeds))
            .Concat(resource.Table.Filters.Select(filter => filter.Path?.Text)).Concat(resource.Table.Groups).Append(resource.TitlePath);
        foreach (var path in paths.OfType<string>())
        {
            if (Leaks(entity, path))
            {
                throw new KalvatoConfigurationException(
                    $"'{path}' on {resource.PluralLabel} mixes the records of every {Label.ToLowerInvariant()}, because {entity.Name} is shared. Remove it from this panel.");
            }
        }
    }

    /// <summary>A path that goes from shared rows to rows of tenants reaches all tenants at once.</summary>
    public bool Leaks(EntityModel entity, string path)
    {
        if (DataPath.TryResolve(entity, path) is not { } resolved)
        {
            return false;
        }

        var current = entity;
        foreach (var step in resolved.Navigations.Append(resolved.Counted).OfType<NavigationModel>())
        {
            if (step.IsOwned)
            {
                continue;
            }

            if (IsShared(current) && !IsShared(step.Target))
            {
                return true;
            }

            current = step.Target;
        }

        return false;
    }

    /// <summary>Finds the shortest ways that follow foreign keys. More than one means that a person has to choose.</summary>
    private List<string> Search(EntityModel start)
    {
        var seen = new HashSet<EntityModel> { start };
        var current = new List<(EntityModel Entity, string Path)> { (start, "") };
        while (current.Count > 0)
        {
            var steps = current.SelectMany(item => item.Entity.Navigations
                .Where(step => step is { Kind: NavigationKind.Reference, HoldsForeignKey: true, IsOwned: false })
                .Select(step => (Entity: step.Target, Path: item.Path.Length == 0 ? step.Name : $"{item.Path}.{step.Name}"))).ToList();
            var found = steps.Where(step => step.Entity == Entity).Select(step => step.Path).ToList();
            if (found.Count > 0)
            {
                return found;
            }

            // Shared rows belong to nobody, so no way leads through them.
            current = [.. steps.Where(step => !_shared.Contains(step.Entity) && !seen.Contains(step.Entity))];
            seen.UnionWith(current.Select(step => step.Entity));
        }

        return [];
    }

    private Way Read(EntityModel entity, string path)
    {
        var parts = path.Split('.');
        var current = entity;
        for (var index = 0; index < parts.Length; index++)
        {
            var isLast = index == parts.Length - 1;
            var before = string.Concat(parts[..index].Select(part => part + "."));
            if (current.FindNavigation(parts[index]) is { Kind: NavigationKind.Reference } step)
            {
                if (isLast && step.Target == Entity)
                {
                    // The foreign key says the same as the row it points to, without another join.
                    return step is { HoldsForeignKey: true, LocalKey: [var local] } && step.TargetKey.SequenceEqual(Entity.Key)
                        ? new Way(before + local, index == 0 ? entity.FindProperty(local) : null)
                        : new Way($"{path}.{Entity.Key[0]}", null);
                }

                current = step.Target;
            }
            else if (isLast && current.FindProperty(parts[index]) is { } property && property.Type == Key.Type)
            {
                return new Way(path, index == 0 ? property : null);
            }
            else
            {
                break;
            }
        }

        throw new KalvatoConfigurationException($"'{path}' on {entity.Name} does not lead to {Entity.Name}. Use a link to it, or a value that holds its key.");
    }

    private static (IDataProvider Provider, EntityModel Entity)? Find(IReadOnlyList<(IDataProvider Provider, DataModel Model)> models, IReadOnlyList<ResourceDefinition> resources, Type? type, string? table)
    {
        foreach (var (provider, model) in models)
        {
            if ((table is not null ? Panel.FindTable(model, table) : Panel.FindEntity(provider, model, type!)) is { } entity)
            {
                if (type is not null)
                {
                    ClassMap.Apply(model, entity, type);
                }

                return (provider, entity);
            }
        }

        // The rows of a resource with its own SELECT statement are not a table of the database.
        return resources.FirstOrDefault(resource => resource.Entity.Query is not null && (type is null ? resource.Entity.Name == table : resource.Form.Type == type)) is { } custom
            ? (custom.Provider, custom.Entity) : null;
    }

    private static KalvatoConfigurationException Unknown(Type? type, string? table) => new($"{type?.Name ?? table} has no table in the databases of this panel.");
}
