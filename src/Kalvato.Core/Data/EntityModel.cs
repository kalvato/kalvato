namespace Kalvato.Data;

/// <summary>Everything a data provider knows about the tables behind a panel.</summary>
public sealed class DataModel
{
    /// <summary>The entities or tables, in a stable order.</summary>
    public required IReadOnlyList<EntityModel> Entities { get; init; }

    /// <summary>Finds an entity by its .NET type.</summary>
    public EntityModel? Find(Type type) => Entities.FirstOrDefault(entity => entity.ClrType == type);

    /// <summary>Finds an entity by name, ignoring case.</summary>
    public EntityModel? Find(string name) =>
        Entities.FirstOrDefault(entity => string.Equals(entity.Name, name, StringComparison.OrdinalIgnoreCase))
        ?? Entities.FirstOrDefault(entity => string.Equals(entity.Table, name, StringComparison.OrdinalIgnoreCase));
}

/// <summary>One entity, table, view or custom query.</summary>
public sealed class EntityModel
{
    private readonly Dictionary<string, PropertyModel> _properties = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, NavigationModel> _navigations = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The singular name, for example "OrderLine".</summary>
    public required string Name { get; init; }

    /// <summary>The .NET type, when there is one.</summary>
    public Type? ClrType { get; init; }

    /// <summary>The database schema.</summary>
    public string? Schema { get; init; }

    /// <summary>The table or view name.</summary>
    public string? Table { get; init; }

    /// <summary>The SELECT statement behind a custom query.</summary>
    public string? Query { get; init; }

    /// <summary>A comment stored in the database.</summary>
    public string? Comment { get; init; }

    /// <summary>True when rows cannot be written, for example a view or a table without a key.</summary>
    public bool IsReadOnly { get; init; }

    /// <summary>The names of the key properties. Empty when there is no key.</summary>
    public IReadOnlyList<string> Key { get; init; } = [];

    /// <summary>The scalar properties.</summary>
    public required IReadOnlyList<PropertyModel> Properties
    {
        get => [.. _properties.Values];
        init
        {
            foreach (var property in value)
            {
                _properties.Add(property.Name, property);
            }
        }
    }

    /// <summary>Links to other entities.</summary>
    public IReadOnlyCollection<NavigationModel> Navigations => _navigations.Values;

    /// <summary>Checks a table name. Without a schema, the name of the entity counts as well.</summary>
    internal bool IsTable(string? schema, string table) =>
        (schema is null || string.Equals(Schema, schema, StringComparison.OrdinalIgnoreCase))
        && (string.Equals(Table, table, StringComparison.OrdinalIgnoreCase) || (schema is null && string.Equals(Name, table, StringComparison.OrdinalIgnoreCase)));

    /// <summary>Adds a link to another entity. Providers call this after all entities exist.</summary>
    public void AddNavigation(NavigationModel navigation) => _navigations.TryAdd(navigation.Name, navigation);

    internal void RenameNavigation(NavigationModel navigation, string name)
    {
        _navigations.Remove(navigation.Name);
        _navigations[name] = navigation with { Name = name };
    }

    internal void RemoveProperty(string name) => _properties.Remove(name);

    internal void RemoveNavigations(EntityModel target)
    {
        foreach (var name in _navigations.Values.Where(navigation => navigation.Target == target).Select(navigation => navigation.Name).ToList())
        {
            _navigations.Remove(name);
        }
    }

    /// <summary>Finds a scalar property, ignoring case.</summary>
    public PropertyModel? FindProperty(string name) => _properties.GetValueOrDefault(name);

    /// <summary>Finds a link, ignoring case.</summary>
    public NavigationModel? FindNavigation(string name) => _navigations.GetValueOrDefault(name);

    /// <inheritdoc />
    public override string ToString() => Name;
}

/// <summary>One scalar property or column.</summary>
public sealed class PropertyModel
{
    /// <summary>The property name.</summary>
    public required string Name { get; init; }

    /// <summary>The .NET type, without Nullable.</summary>
    public required Type Type { get; set; }

    /// <summary>The type the database driver uses, when it differs from <see cref="Type"/>.</summary>
    public Type? StoreType { get; set; }

    /// <summary>True when the database converts the value to text, because the driver has no matching type.</summary>
    internal bool ReadAsText { get; init; }

    /// <summary>
    /// True when the column says little about its values, because the database has few types: SQLite keeps dates and GUIDs as text, and Oracle keeps every number and flag as a number.
    /// A class that names a better type is then right.
    /// </summary>
    internal bool IsLoose { get; init; }

    /// <summary>The database column.</summary>
    public string? Column { get; init; }

    /// <summary>The database type, for example "jsonb".</summary>
    public string? ColumnType { get; init; }

    /// <summary>True when the value may be missing.</summary>
    public bool IsNullable { get; init; }

    /// <summary>True for a key property.</summary>
    public bool IsKey { get; init; }

    /// <summary>True when the database or the app creates the value on insert.</summary>
    public bool IsGenerated { get; init; }

    /// <summary>True when the value can never be written, for example a computed column.</summary>
    public bool IsReadOnly { get; init; }

    /// <summary>True when the value takes part in optimistic concurrency.</summary>
    public bool IsConcurrencyToken { get; init; }

    /// <summary>True when the value must be unique on its own.</summary>
    public bool IsUnique { get; init; }

    /// <summary>True when an index starts with this property.</summary>
    public bool IsIndexed { get; init; }

    /// <summary>The longest allowed text.</summary>
    public int? MaxLength { get; init; }

    /// <summary>All digits of a decimal number.</summary>
    public int? Precision { get; init; }

    /// <summary>Digits after the decimal point.</summary>
    public int? Scale { get; init; }

    /// <summary>True when a date and time is stored as a point in time and is shown in the reader's time zone.</summary>
    public bool IsUtc { get; init; }

    /// <summary>Allowed text values of a database enum.</summary>
    public IReadOnlyList<string>? EnumValues { get; init; }

    /// <summary>A comment stored in the database.</summary>
    public string? Comment { get; init; }

    /// <inheritdoc />
    public override string ToString() => Name;
}

/// <summary>How two entities are linked.</summary>
public enum NavigationKind
{
    /// <summary>This row points to one other row.</summary>
    Reference,

    /// <summary>Other rows point to this row.</summary>
    Collection,

    /// <summary>Both sides are linked through a join table.</summary>
    ManyToMany,
}

/// <summary>A link from one entity to another.</summary>
public sealed record NavigationModel
{
    /// <summary>The name, for example "Customer" or "Lines".</summary>
    public required string Name { get; init; }

    /// <summary>The kind of link.</summary>
    public required NavigationKind Kind { get; init; }

    /// <summary>The entity on the other side.</summary>
    public required EntityModel Target { get; init; }

    /// <summary>Properties on this entity that take part in the link.</summary>
    public required IReadOnlyList<string> LocalKey { get; init; }

    /// <summary>Properties on the target entity that take part in the link.</summary>
    public required IReadOnlyList<string> TargetKey { get; init; }

    /// <summary>True when this side holds the foreign key.</summary>
    public bool HoldsForeignKey { get; init; }

    /// <summary>The place of the foreign key in a document of MongoDB.</summary>
    internal string? LocalColumn { get; init; }

    /// <summary>True when the link must have a value.</summary>
    public bool IsRequired { get; init; }

    /// <summary>True when deleting this row also deletes the linked rows.</summary>
    public bool CascadesDelete { get; init; }

    /// <summary>True when the target is part of this row, such as an address with its own class.</summary>
    public bool IsOwned { get; init; }

    /// <summary>The join table of a many-to-many link.</summary>
    public JoinTable? Join { get; init; }

    /// <inheritdoc />
    public override string ToString() => Name;
}

/// <summary>A join table. Columns are in the same order as the keys they point to.</summary>
/// <param name="Schema">The schema of the join table.</param>
/// <param name="Table">The name of the join table.</param>
/// <param name="LocalColumns">Columns that point to this entity.</param>
/// <param name="TargetColumns">Columns that point to the target entity.</param>
public sealed record JoinTable(string? Schema, string Table, IReadOnlyList<string> LocalColumns, IReadOnlyList<string> TargetColumns);
