using Kalvato.Languages;
using Kalvato.Resources;

namespace Kalvato;

/// <summary>An entry of the menu that is not a resource or a dashboard.</summary>
public sealed class MenuLink
{
    internal MenuLink(string label, string address) => (Label, Address) = (label, address);

    /// <summary>The text.</summary>
    public string Label { get; }

    /// <summary>A web address, or a path below the panel.</summary>
    public string Address { get; }

    /// <summary>The name of a Lucide icon.</summary>
    public string? Icon { get; set; }

    /// <summary>The group in the menu.</summary>
    public string? Group { get; set; }

    /// <summary>The position. Lower comes first.</summary>
    public int Order { get; set; }

    /// <summary>True to open a new tab.</summary>
    public bool NewTab { get; set; }

    /// <summary>A policy of the host app that the user must meet to see the entry.</summary>
    public string? Policy { get; set; }
}

/// <summary>A group of the menu, or a set of pages behind one entry.</summary>
public sealed class MenuGroup
{
    internal MenuGroup(string name) => Name = name;

    /// <summary>The heading. Resources name it in their Menu or PageGroup call.</summary>
    [Translated]
    public string Name { get; }

    /// <summary>The name of a Lucide icon.</summary>
    public string? Icon { get; set; }

    /// <summary>True to start closed.</summary>
    public bool Collapsed { get; set; }
}

/// <summary>A page whose content is a component of a plugin.</summary>
public sealed class CustomPage
{
    internal CustomPage(string name, string title, string component) => (Name, Title, Component) = (name, title, component);

    /// <summary>The name used in addresses.</summary>
    public string Name { get; }

    /// <summary>The heading and menu label.</summary>
    public string Title { get; }

    /// <summary>The name that the plugin registered in the browser.</summary>
    public string Component { get; }

    /// <summary>The name of a Lucide icon.</summary>
    public string? Icon { get; set; }

    /// <summary>The group in the menu.</summary>
    public string? Group { get; set; }

    /// <summary>The position. Lower comes first.</summary>
    public int Order { get; set; }

    /// <summary>False to leave the page out of the menu.</summary>
    public bool InMenu { get; set; } = true;

    /// <summary>A policy of the host app that the user must meet to open the page.</summary>
    public string? Policy { get; set; }

    /// <summary>Returns the data for the component. It is sent as JSON.</summary>
    public Func<KalvatoContext, Task<object?>>? Load { get; set; }
}

/// <summary>Sets up the menu. Resources and dashboards place themselves.</summary>
public sealed class MenuBuilder
{
    internal List<MenuLink> Links { get; } = [];

    internal List<MenuLink> UserLinks { get; } = [];

    internal List<MenuGroup> Groups { get; } = [];

    internal List<MenuGroup> PageGroups { get; } = [];

    /// <summary>Adds a link.</summary>
    /// <param name="label">The text.</param>
    /// <param name="address">A web address, a path of the site that starts with a slash, or a path below the panel.</param>
    /// <param name="configure">Further settings.</param>
    public MenuBuilder Link(string label, string address, Action<MenuLink>? configure = null) => Add(Links, new MenuLink(label, Check(address)), configure);

    /// <summary>Adds a link to the menu of the user, for example to sign out.</summary>
    /// <param name="label">The text.</param>
    /// <param name="address">A web address, a path of the site that starts with a slash, or a path below the panel.</param>
    /// <param name="configure">Further settings.</param>
    public MenuBuilder UserLink(string label, string address, Action<MenuLink>? configure = null) => Add(UserLinks, new MenuLink(label, Check(address)), configure);

    /// <summary>Sets the order and look of a group. Groups that are not listed here come last.</summary>
    public MenuBuilder Group(string name, Action<MenuGroup>? configure = null) => Add(Groups, new MenuGroup(name), configure);

    /// <summary>Sets the icon and place of a set of pages that share one entry. See <c>PageGroup</c> on a resource.</summary>
    public MenuBuilder PageGroup(string name, Action<MenuGroup>? configure = null) => Add(PageGroups, new MenuGroup(name), configure);

    private static string Check(string address)
    {
        ArgumentNullException.ThrowIfNull(address);
        return address.StartsWith('/') || !address.Contains(':', StringComparison.Ordinal) || (Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" or "mailto")
            ? address
            : throw new KalvatoConfigurationException($"'{address}' is not a web address.");
    }

    private MenuBuilder Add<T>(List<T> list, T item, Action<T>? configure)
    {
        configure?.Invoke(item);
        list.Add(item);
        return this;
    }
}

/// <summary>Adds resources, pages, widgets or settings to a panel from another package.</summary>
public interface IKalvatoPlugin
{
    /// <summary>Changes the panel. Runs once, when the panel is set up. Translate labels with <c>AddWords</c>, which leaves the languages of the app as they are.</summary>
    /// <param name="panel">The panel.</param>
    void Configure(PanelBuilder panel);
}

/// <summary>A number beside an entry of the menu.</summary>
/// <param name="Name">The entry.</param>
/// <param name="Text">The text, for example "12" or "99+".</param>
/// <param name="Tone">The color.</param>
public sealed record MenuBadge(string Name, string Text, Tone Tone);
