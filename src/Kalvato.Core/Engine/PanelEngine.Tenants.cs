using Kalvato.Data;
using Kalvato.Languages;
using Kalvato.Resources;

namespace Kalvato.Engine;

/// <summary>A tenant that a user can work in.</summary>
/// <param name="Key">The key, as it appears in addresses.</param>
/// <param name="Title">The name.</param>
public sealed record TenantResult(string Key, string Title);

public sealed partial class PanelEngine
{
    /// <summary>True when the records of the panel belong to tenants.</summary>
    public bool HasTenants => Panel.Tenants is not null;

    /// <summary>Returns the tenants that a user can work in, by name.</summary>
    /// <param name="context">Who is asking.</param>
    /// <param name="search">Text to look for.</param>
    public async Task<IReadOnlyList<TenantResult>> TenantsAsync(KalvatoContext context, string? search = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (Panel.Tenants is not { } tenants)
        {
            return [];
        }

        var title = DataPath.Resolve(tenants.Entity, tenants.TitlePath);
        return await FindTenantsAsync(context, string.IsNullOrWhiteSpace(search) ? null : Search(search, [title], null), 50);
    }

    /// <summary>
    /// Starts to work in a tenant. Until this has happened, the panel shows nothing that belongs to one.
    /// </summary>
    /// <param name="context">Who is asking.</param>
    /// <param name="key">The key of the tenant.</param>
    /// <exception cref="KalvatoException">The tenant does not exist, or the user does not belong to it.</exception>
    public async Task<TenantResult> EnterAsync(KalvatoContext context, string key)
    {
        ArgumentNullException.ThrowIfNull(context);
        context.TenantKey = null;
        var found = Panel.Tenants is { } tenants && ValueCodec.ReadKey(tenants.Entity, key) is { } values
            ? await FindTenantsAsync(context, KeyFilter(tenants.Entity, values), 1) : [];
        if (found.Count == 0)
        {
            throw KalvatoException.NotFound(Text.Get("This {name} does not exist or you do not belong to it.", ("name", Text.Inside(Panel.Tenants?.Label ?? "Page"))));
        }

        context.TenantKey = found[0].Key;
        return found[0];
    }

    private async Task<IReadOnlyList<TenantResult>> FindTenantsAsync(KalvatoContext context, Filter? condition, int limit)
    {
        var (tenants, entity) = (Panel.Tenants!, Panel.Tenants!.Entity);
        var query = new EntityQuery(entity)
        {
            Select = [entity.Key[0], tenants.TitlePath],
            Filter = Filter.All(tenants.Options.Members(context), Panel.Find(entity) is { } resource ? TrashFilter(resource, Trash.Hide) : null, condition),
            Sort = [new(tenants.TitlePath), new(entity.Key[0])],
            Take = limit,
        };
        var rows = await tenants.Provider.RunAsync(context.Services, false, session => session.ListAsync(query, context.CancellationToken), context.CancellationToken);
        return [.. rows.Select(row => new TenantResult(ValueCodec.WriteKey(row[..1]), Title(row[1], row[..1])))];
    }

    /// <summary>The conditions on records of a table, also when it has no resource.</summary>
    private Filter? ScopeOf(KalvatoContext context, EntityModel entity, Trash trash = Trash.Hide) =>
        Panel.Find(entity) is { } resource ? Scope(context, resource, trash) : Panel.Tenants?.Filter(entity, context.TenantKey);

    /// <summary>The panel fills in the tenant, so nobody has to, and nobody can pick another one.</summary>
    private bool IsTenantField(EntityModel entity, Forms.FieldDefinition field) =>
        Panel.Tenants?.OwnKey(entity) is { } key && field.Writes.Contains(key.Name, StringComparer.OrdinalIgnoreCase);

    /// <summary>Tenants are added and removed outside of the panel that works inside one.</summary>
    private bool IsTenantItself(ResourceDefinition resource, Ability ability) =>
        Panel.Tenants?.Entity == resource.Entity && ability is (Ability.Create or Ability.Import or Ability.Delete or Ability.Restore or Ability.ForceDelete);
}
