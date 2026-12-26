using System.Text.Json;
using System.Text.Json.Serialization;
using Kalvato.Forms;
using Kalvato.Resources;

namespace Kalvato.Engine;

/// <summary>What a settings page shows besides its form.</summary>
/// <param name="Title">The heading.</param>
/// <param name="ChangedBy">Who saved it last.</param>
/// <param name="ChangedAt">When.</param>
public sealed record SettingsResult([property: Languages.Translated] string Title, string? ChangedBy, DateTime? ChangedAt);

/// <summary>Settings pages and the message at the top.</summary>
public sealed partial class PanelEngine
{
    private static readonly JsonSerializerOptions SettingsJson = new() { Converters = { new JsonStringEnumConverter() } };

    /// <summary>Finds a settings page that the user may open.</summary>
    /// <param name="context">Who is asking.</param>
    /// <param name="name">The name in the address.</param>
    public async Task<ResourceView> OpenSettingsAsync(KalvatoContext context, string name)
    {
        ArgumentNullException.ThrowIfNull(context);
        var page = Panel.Settings.FirstOrDefault(page => page.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        return page is not null && await CanAsync(context, page, Ability.Update) ? new ResourceView(page, null) : throw KalvatoException.NotFound("This page does not exist or you cannot open it.");
    }

    /// <summary>Returns the heading of a settings page and who saved it last.</summary>
    public async Task<SettingsResult> SettingsAsync(KalvatoContext context, ResourceView view)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(view);
        var stored = await StoredSettingsAsync(context.Services, view.Resource.Name, context.TenantKey, context.CancellationToken);
        return new SettingsResult(view.Resource.Label, stored?.User, stored?.At);
    }

    /// <summary>Checks and saves a settings page.</summary>
    public async Task SaveSettingsAsync(KalvatoContext context, ResourceView view, SaveRequest request)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(view);
        ArgumentNullException.ThrowIfNull(request);
        var page = view.Resource;
        await RequireAsync(context, page, Ability.Update);
        RequireUser(context);
        for (var round = 0; round < 5; round++)
        {
            var stored = await StoredSettingsAsync(context.Services, page.Name, context.TenantKey, context.CancellationToken);
            var state = new FormState(context, page.Form, FormMode.Edit, SettingsValues(page, stored?.Data));
            var errors = new Dictionary<string, string[]>();
            var before = page.Form.Fields.ToDictionary(field => field.Name, field => state.Peek(field.Name));
            await ReadValuesAsync(view, page.Form, state, request.Values, errors);
            await KeepLockedAsync(view, page.Form, state, request.Values.Keys, before, errors);
            if (request.Original is { } original)
            {
                await FindConflictsAsync(view, page.Form, state, request.Values.Keys, original);
            }

            await RunAsync(context, page, false, async session =>
            {
                await ValidateAsync(session, view, page.Form, state, null, errors, "");
                return true;
            });
            if (errors.Count > 0)
            {
                throw new KalvatoException(FailureReason.Invalid, "Check the marked fields.", errors);
            }

            Protect(page.Form, state);
            var data = JsonSerializer.Serialize(SettingsObject(page, state), page.Form.Type!, SettingsJson);
            object?[] values = [Panel.Name, context.TenantKey ?? "", page.Name, data, Cut(context.RecordedName ?? "", 300), UtcNow(context.Services), stored?.Version ?? 0, Guid.NewGuid()];
            var changed = await Store.RunAsync(context.Services, false, session => session.ExecuteAsync(
                stored is null
                    ? $"insert into kalvato.setting (id, panel, tenant, name, data, version, user_name, updated_at) select @p7, @p0, @p1, @p2, @p3, @p6 + 1, @p4, @p5{session.Dialect.FromNothing} where not exists (select 1 from kalvato.setting where panel = @p0 and tenant = @p1 and name = @p2)"
                    : "update kalvato.setting set data = @p3, version = version + 1, user_name = @p4, updated_at = @p5 where panel = @p0 and tenant = @p1 and name = @p2 and version = @p6",
                values), context.CancellationToken);

            // Zero rows means that somebody saved in the meantime. The next round compares with their values.
            if (changed > 0)
            {
                return;
            }
        }

        throw new KalvatoException(FailureReason.Conflict, "Someone else changed this record while you were editing it.");
    }

    /// <summary>Returns the saved settings of a class.</summary>
    /// <typeparam name="T">The class of the settings page.</typeparam>
    /// <param name="services">Services of a scope.</param>
    /// <param name="tenant">The key of the tenant.</param>
    /// <param name="cancellationToken">Stops the work.</param>
    public async Task<T> ReadSettingsAsync<T>(IServiceProvider services, string? tenant = null, CancellationToken cancellationToken = default) where T : class, new()
    {
        var page = Panel.Settings.FirstOrDefault(page => page.Form.Type == typeof(T))
            ?? throw new KalvatoConfigurationException($"The panel '{Panel.Name}' has no settings page for {typeof(T).Name}. Add one with AddSettings<{typeof(T).Name}>.");
        return await StoredSettingsAsync(services, page.Name, tenant, cancellationToken) is { } stored ? (T)ReadSettings(page, stored.Data) : new T();
    }

    /// <summary>Returns the message for the top of the page, or null.</summary>
    public async Task<Banner?> BannerAsync(KalvatoContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return Panel.Options.Banner is { } find && await find(context) is { Text.Length: > 0 } banner
            ? banner with { Link = SafeLink(banner.Link) } : null;
    }

    /// <summary>Drops an address that would run code or open another program.</summary>
    private static string? SafeLink(string? link) =>
        link is not null && Uri.TryCreate(link, UriKind.Absolute, out var uri) && uri.Scheme is not ("http" or "https" or "file") ? null : link;

    private Task<StoredSettings?> StoredSettingsAsync(IServiceProvider services, string name, string? tenant, CancellationToken cancellationToken) =>
        Store.RunAsync(services, false, async session => (await session.ListAsync(
            "select data, version, user_name, updated_at from kalvato.setting where panel = @p0 and tenant = @p1 and name = @p2",
            row => new StoredSettings(row.Text("data"), row.Number("version") ?? 0, row["user_name"] as string, row.Time("updated_at")!.Value),
            Panel.Name, tenant ?? "", name)).FirstOrDefault(), cancellationToken);

    private static object ReadSettings(ResourceDefinition page, string? data) =>
        (data is null ? null : JsonSerializer.Deserialize(data, page.Form.Type!, SettingsJson)) ?? Activator.CreateInstance(page.Form.Type!)!;

    private static Dictionary<string, object?> SettingsValues(ResourceDefinition page, string? data)
    {
        var settings = ReadSettings(page, data);
        return page.Entity.Properties.ToDictionary(property => property.Name, property => page.Form.Type!.GetProperty(property.Name)!.GetValue(settings));
    }

    private static object SettingsObject(ResourceDefinition page, FormState state)
    {
        var settings = Activator.CreateInstance(page.Form.Type!)!;
        foreach (var property in page.Entity.Properties)
        {
            var member = page.Form.Type!.GetProperty(property.Name)!;
            var value = state.Peek(property.Name);
            if (value is not null || !member.PropertyType.IsValueType || Nullable.GetUnderlyingType(member.PropertyType) is not null)
            {
                member.SetValue(settings, value);
            }
        }

        return settings;
    }

    private sealed record StoredSettings(string Data, int Version, string? User, DateTime At);
}
