using System.Linq.Expressions;
using Kalvato.Data;
using Kalvato.Resources;

namespace Kalvato.Tenants;

/// <summary>Says how records belong to tenants, such as the companies that share one database.</summary>
public abstract class TenantOptions
{
    private protected TenantOptions(Type type) => Type = type;

    /// <summary>What one tenant is called, for example "Company". By default it comes from the class.</summary>
    public string? Label { get; set; }

    internal Type Type { get; }

    internal RecordRule Members { get; private protected init; } = _ => Filter.Never;

    internal string? TitlePath { get; private protected set; }

    internal List<(Type? Type, string? Table)> Shared { get; } = [];

    internal List<(Type? Type, string? Table, string Path)> Owners { get; } = [];
}

/// <summary>Says how records belong to tenants, such as the companies that share one database.</summary>
/// <typeparam name="TTenant">The entity that stands for a tenant.</typeparam>
public sealed class TenantOptions<TTenant> : TenantOptions where TTenant : class
{
    internal TenantOptions(Func<KalvatoContext, Expression<Func<TTenant, bool>>> members) : base(typeof(TTenant)) =>
        Members = context => Filter.From(members(context));

    /// <summary>Chooses the value that names a tenant.</summary>
    public TenantOptions<TTenant> Title(Expression<Func<TTenant, object?>> path)
    {
        TitlePath = DataPath.FromExpression(path);
        return this;
    }

    /// <summary>Sets what one tenant is called.</summary>
    public TenantOptions<TTenant> Name(string label)
    {
        Label = label;
        return this;
    }

    /// <summary>Lets every tenant see the same records, for example countries. The other rules of the panel still apply.</summary>
    /// <typeparam name="T">The entity.</typeparam>
    public TenantOptions<TTenant> Share<T>() where T : class
    {
        Shared.Add((typeof(T), null));
        return this;
    }

    /// <summary>Lets every tenant see the same records of a table.</summary>
    /// <param name="table">The name of the table, with or without its schema.</param>
    public TenantOptions<TTenant> Share(string table)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(table);
        Shared.Add((null, table));
        return this;
    }

    /// <summary>
    /// Says how a record leads to its tenant. This is only needed when Kalvato cannot find one clear way itself.
    /// </summary>
    /// <typeparam name="T">The entity.</typeparam>
    /// <param name="path">A link to the tenant, or a value that holds its key.</param>
    /// <example><c>t.Owner&lt;Shipment&gt;(s => s.Order.Company)</c></example>
    public TenantOptions<TTenant> Owner<T>(Expression<Func<T, object?>> path) where T : class
    {
        Owners.Add((typeof(T), null, DataPath.FromExpression(path)));
        return this;
    }

    /// <summary>Says how a record of a table leads to its tenant.</summary>
    /// <param name="table">The name of the table, with or without its schema.</param>
    /// <param name="path">A link to the tenant, or a value that holds its key.</param>
    public TenantOptions<TTenant> Owner(string table, string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(table);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        Owners.Add((null, table, path));
        return this;
    }
}
