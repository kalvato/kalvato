using Kalvato.Data;
using Kalvato.Languages;
using Kalvato.Resources;

namespace Kalvato.Engine;

/// <summary>An entry of the menu.</summary>
/// <param name="Name">The path below the panel. For a link to another place, its address.</param>
/// <param name="Label">The text.</param>
/// <param name="Icon">The name of a Lucide icon.</param>
/// <param name="Group">The heading it belongs to.</param>
/// <param name="PageGroup">The shared entry it belongs to.</param>
public sealed record MenuItem(string Name, [property: Translated] string Label, string? Icon, [property: Translated] string? Group, [property: Translated] string? PageGroup = null)
{
    /// <summary>True when the address is outside the panel.</summary>
    public bool IsExternal { get; init; }

    /// <summary>True to open a new tab.</summary>
    public bool NewTab { get; init; }

    internal int Order { get; init; }
}

public sealed partial class PanelEngine
{
    /// <summary>The path of the first dashboard, which is also the first page of the panel.</summary>
    internal const string DashboardPath = "-/dashboards/";

    private const string CustomPath = "-/pages/";

    private const string SettingsPath = "-/settings/";

    /// <summary>Returns the menu that a user sees.</summary>
    public async Task<IReadOnlyList<MenuItem>> MenuAsync(KalvatoContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var items = new List<MenuItem>();
        foreach (var (dashboard, index) in (await DashboardsAsync(context)).Select((item, index) => (item, index)))
        {
            items.Add(new(index == 0 ? "" : DashboardPath + dashboard.Name, dashboard.Title, dashboard.Icon, dashboard.Group) { Order = dashboard.Order });
        }

        items.AddRange((await ResourcesAsync(context)).Where(resource => resource.InMenu)
            .Select(resource => new MenuItem(resource.Name, resource.PluralLabel, resource.Icon ?? "table-2", resource.Group, resource.PageGroup) { Order = resource.Order }));
        foreach (var page in Panel.Options.Pages.Where(page => page.InMenu))
        {
            if (page.Policy is null || await context.IsAllowedAsync(page.Policy))
            {
                items.Add(new(CustomPath + page.Name, page.Title, page.Icon ?? "file", page.Group) { Order = page.Order });
            }
        }

        foreach (var page in Panel.Settings)
        {
            if (await CanAsync(context, page, Ability.Update))
            {
                items.Add(new(SettingsPath + page.Name, page.Label, page.Icon, page.Group) { Order = page.Order });
            }
        }

        items.AddRange(await LinksAsync(context, Panel.Options.MenuItems.Links));

        // The order of groups is the order of the setup, then the order in which they first appear.
        var groups = Panel.Options.MenuItems.Groups.Select(group => group.Name).ToList();
        return [.. items.OrderBy(item => item.Order).OrderBy(item => item.Group is null ? -1 : groups.IndexOf(item.Group) is var place and >= 0 ? place : groups.Count)];
    }

    /// <summary>Returns the menu of the user.</summary>
    public Task<IReadOnlyList<MenuItem>> UserMenuAsync(KalvatoContext context) => LinksAsync(context, Panel.Options.MenuItems.UserLinks);

    /// <summary>Counts what waits behind entries of the menu.</summary>
    public async Task<IReadOnlyList<MenuBadge>> BadgesAsync(KalvatoContext context)
    {
        const int Most = 99;
        var badges = new List<MenuBadge>();
        foreach (var resource in (await ResourcesAsync(context)).Where(resource => resource is { InMenu: true, Badge: not null }))
        {
            var (condition, tone) = resource.Badge!.Value;
            var query = new EntityQuery(resource.Entity) { Filter = Filter.All(Scope(context, resource), condition(context)) };
            var count = await RunAsync(context, resource, false, session => session.CountAsync(query, Most + 1, context.CancellationToken));
            if (count > 0)
            {
                badges.Add(new MenuBadge(resource.Name, count > Most ? $"{Most}+" : count.ToString(System.Globalization.CultureInfo.InvariantCulture), tone));
            }
        }

        return badges;
    }

    /// <summary>Loads a page of a plugin.</summary>
    public async Task<(CustomPage Page, object? Data)> PageAsync(KalvatoContext context, string name)
    {
        ArgumentNullException.ThrowIfNull(context);
        var page = Panel.Options.Pages.Find(page => page.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        return page is null || (page.Policy is not null && !await context.IsAllowedAsync(page.Policy))
            ? throw KalvatoException.NotFound("This page does not exist or you cannot open it.")
            : (page, page.Load is null ? null : await page.Load(context));
    }

    private static async Task<IReadOnlyList<MenuItem>> LinksAsync(KalvatoContext context, IEnumerable<MenuLink> links)
    {
        var items = new List<MenuItem>();
        foreach (var link in links)
        {
            if (link.Policy is null || await context.IsAllowedAsync(link.Policy))
            {
                items.Add(new(link.Address, link.Label, link.Icon ?? "arrow-up-right", link.Group)
                {
                    Order = link.Order,
                    NewTab = link.NewTab,
                    IsExternal = link.Address.StartsWith('/') || link.Address.Contains(':', StringComparison.Ordinal),
                });
            }
        }

        return items;
    }
}
