namespace Kalvato;

/// <summary>Describes one entity in the panel. Derive from <see cref="Resource{T}"/>.</summary>
public abstract class Resource
{
    private protected Resource()
    {
    }

    /// <summary>The table or view to read, when it does not follow from the class name. SQL only.</summary>
    public virtual string? SourceTable => null;

    /// <summary>A SELECT statement to read instead of a table. SQL only. The result is read-only.</summary>
    public virtual string? SourceQuery => null;

    /// <summary>The key of a <see cref="SourceQuery"/>.</summary>
    public virtual string SourceKey => "Id";

    /// <summary>The name used in addresses. By default it is the plural of the class.</summary>
    public virtual string? Name => null;

    internal abstract Type EntityType { get; }

    internal abstract void Apply(Resources.ResourceDefinition definition);
}

/// <summary>Describes how one entity looks and behaves in the panel.</summary>
/// <typeparam name="T">The entity, or a class whose properties match the columns.</typeparam>
public abstract class Resource<T> : Resource where T : class
{
    internal sealed override Type EntityType => typeof(T);

    /// <summary>Sets up the pages and rules. Anything left out gets a sensible default.</summary>
    /// <param name="r">The builder.</param>
    public abstract void Configure(Resources.ResourceBuilder<T> r);

    internal sealed override void Apply(Resources.ResourceDefinition definition) => Configure(new(definition));
}

/// <summary>Stands in for a class when a resource is set up with column names only.</summary>
public sealed class Row
{
    private Row()
    {
    }
}
