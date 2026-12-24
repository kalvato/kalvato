using System.Linq.Expressions;
using Kalvato.Data;
using Kalvato.Engine;
using Kalvato.Languages;
using Kalvato.Resources;

namespace Kalvato.Dashboards;

/// <summary>A page with numbers, charts and short lists. Derive from this class and add it to the panel.</summary>
public abstract class Dashboard
{
    /// <summary>The name used in addresses. By default it follows from the class name.</summary>
    public virtual string Name
    {
        get
        {
            var name = GetType().Name;
            return Names.Slug(name.Length > 9 && name.EndsWith("Dashboard", StringComparison.Ordinal) ? name[..^9] : name);
        }
    }

    /// <summary>Adds the widgets.</summary>
    /// <param name="d">The builder.</param>
    public abstract void Configure(DashboardBuilder d);
}

/// <summary>What a widget shows.</summary>
public enum WidgetKind
{
    /// <summary>One number, with the change since the period before.</summary>
    Number,

    /// <summary>A line over time.</summary>
    Line,

    /// <summary>Bars to compare values.</summary>
    Bar,

    /// <summary>Parts of a whole.</summary>
    Pie,

    /// <summary>The first records of a list.</summary>
    Table,

    /// <summary>A component of a plugin.</summary>
    Custom,

    /// <summary>Filled lines over time, on top of each other.</summary>
    Area,

    /// <summary>Squares that are darker where there is more.</summary>
    Heatmap,

    /// <summary>The newest records, with the time of each one.</summary>
    Feed,

    /// <summary>What people changed.</summary>
    Activity,

    /// <summary>A text, with links.</summary>
    Note,
}

/// <summary>A link on a widget.</summary>
/// <param name="Label">The text of the link.</param>
/// <param name="Address">A page of the panel, such as <c>orders?tab=to-pay</c>, or a complete address.</param>
public sealed record WidgetLink([property: Translated] string Label, string Address);

/// <summary>A dashboard after setup.</summary>
public sealed class DashboardDefinition
{
    /// <summary>The name used in addresses.</summary>
    public required string Name { get; init; }

    /// <summary>The heading and menu label.</summary>
    public string Title { get; internal set; } = "";

    /// <summary>The name of a Lucide icon.</summary>
    public string Icon { get; internal set; } = "layout-dashboard";

    /// <summary>The group in the menu.</summary>
    public string? Group { get; internal set; }

    /// <summary>The position in the menu. Lower comes first.</summary>
    public int Order { get; internal set; }

    /// <summary>The days that are shown first. Null when the dashboard has no period.</summary>
    public int? Days { get; internal set; }

    /// <summary>The seconds between two refreshes. Null to refresh only when the page opens.</summary>
    public int? RefreshSeconds { get; internal set; }

    /// <summary>The widgets, in order.</summary>
    public List<WidgetDefinition> Widgets { get; } = [];

    internal List<AccessRule> Rules { get; } = [];
}

/// <summary>A widget after setup.</summary>
public sealed class WidgetDefinition
{
    /// <summary>The name used in addresses.</summary>
    public required string Name { get; init; }

    /// <summary>The heading.</summary>
    public required string Title { get; init; }

    /// <summary>What it shows.</summary>
    public required WidgetKind Kind { get; set; }

    /// <summary>A line of explanation.</summary>
    public string? Text { get; internal set; }

    /// <summary>Columns to use, out of four.</summary>
    public int Span { get; internal set; } = 1;

    /// <summary>The currency of the values.</summary>
    public string? Currency { get; internal set; }

    /// <summary>Digits after the decimal point.</summary>
    public int? Decimals { get; internal set; }

    /// <summary>The name of a component that a plugin registered.</summary>
    public string? Component { get; internal set; }

    /// <summary>True when a lower number is better, such as for refunds.</summary>
    public bool LowerIsBetter { get; internal set; }

    /// <summary>The name of a Lucide icon.</summary>
    public string? Icon { get; internal set; }

    /// <summary>The links, in order.</summary>
    public List<WidgetLink> Links { get; } = [];

    internal Func<WidgetContext, Task<decimal>>? Goal { get; set; }

    internal IReadOnlyList<ResourceDefinition>? Resources { get; set; }

    internal ResourceDefinition? Resource { get; set; }

    internal Aggregate Measure { get; set; } = new(AggregateFunction.Count);

    internal string? DatePath { get; set; }

    internal DateUnit? Unit { get; set; }

    internal string? GroupPath { get; set; }

    internal string? SeriesPath { get; set; }

    internal int Limit { get; set; } = 6;

    internal RecordRule? Condition { get; set; }

    internal Func<WidgetContext, Task<object?>>? Load { get; set; }

    internal List<AccessRule> Rules { get; } = [];
}

/// <summary>What a widget with its own code receives.</summary>
/// <param name="Context">Who is asking.</param>
/// <param name="From">The first day of the period.</param>
/// <param name="To">The last day of the period.</param>
public sealed record WidgetContext(KalvatoContext Context, DateOnly From, DateOnly To);

/// <summary>Sets up a dashboard.</summary>
public sealed class DashboardBuilder
{
    private readonly Panel _panel;

    internal DashboardBuilder(Panel panel, DashboardDefinition definition) => (_panel, Definition) = (panel, definition);

    internal DashboardDefinition Definition { get; }

    /// <summary>Sets the heading.</summary>
    public DashboardBuilder Title(string title) => Set(dashboard => dashboard.Title = title);

    /// <summary>Sets the icon in the menu.</summary>
    /// <param name="lucideIcon">The name of a Lucide icon.</param>
    public DashboardBuilder Icon(string lucideIcon) => Set(dashboard => dashboard.Icon = lucideIcon);

    /// <summary>Places the dashboard in a group of the menu.</summary>
    /// <param name="group">The heading of the group.</param>
    /// <param name="order">The position. Lower comes first.</param>
    public DashboardBuilder Menu(string? group, int order = 0) => Set(dashboard => (dashboard.Group, dashboard.Order) = (group, order));

    /// <summary>Lets the user pick a period for every widget that has a date.</summary>
    /// <param name="days">The days that are shown first, up to today.</param>
    public DashboardBuilder Period(int days = 30) => Set(dashboard => dashboard.Days = Math.Clamp(days, 1, 3660));

    /// <summary>Loads the widgets again after some time.</summary>
    /// <param name="seconds">At least five seconds.</param>
    public DashboardBuilder Refresh(int seconds) => Set(dashboard => dashboard.RefreshSeconds = Math.Max(5, seconds));

    /// <summary>Requires a policy of the host app.</summary>
    public DashboardBuilder Policy(string policy) => Set(dashboard => dashboard.Rules.Add(context => new(context.IsAllowedAsync(policy))));

    /// <summary>Adds a number from the records of a resource.</summary>
    /// <typeparam name="T">The entity of the resource.</typeparam>
    /// <example><c>d.Number&lt;Order&gt;("Revenue", w => w.Sum(o => o.Total).On(o => o.PlacedAt).Money("USD"))</c></example>
    public DashboardBuilder Number<T>(string title, Action<WidgetBuilder<T>>? configure = null) where T : class => Add(WidgetKind.Number, title, 1, configure);

    /// <summary>Adds a chart from the records of a resource: a line with <c>On</c>, bars with <c>By</c>.</summary>
    /// <typeparam name="T">The entity of the resource.</typeparam>
    /// <example><c>d.Chart&lt;Order&gt;("Orders", w => w.On(o => o.PlacedAt).Series(o => o.Status))</c></example>
    public DashboardBuilder Chart<T>(string title, Action<WidgetBuilder<T>> configure) where T : class => Add(WidgetKind.Line, title, 2, configure);

    /// <summary>Adds the first records of a resource.</summary>
    /// <typeparam name="T">The entity of the resource.</typeparam>
    public DashboardBuilder Table<T>(string title, Action<TableBuilder<T>>? table = null, Action<WidgetBuilder<T>>? configure = null) where T : class =>
        AddList(WidgetKind.Table, title, 2, table, configure);

    /// <summary>Adds the newest records of a resource, each with its time.</summary>
    /// <typeparam name="T">The entity of the resource.</typeparam>
    /// <param name="title">The heading.</param>
    /// <param name="date">The time of a record.</param>
    /// <param name="table">The values to show below the title of a record.</param>
    /// <param name="configure">Further settings.</param>
    /// <example><c>d.Feed&lt;Order&gt;("Latest orders", o => o.PlacedAt, t => t.Column(o => o.Customer.Name))</c></example>
    public DashboardBuilder Feed<T>(string title, Expression<Func<T, object?>> date, Action<TableBuilder<T>>? table = null, Action<WidgetBuilder<T>>? configure = null) where T : class
    {
        ArgumentNullException.ThrowIfNull(date);
        return AddList(
            WidgetKind.Feed, title, 1,
            list =>
            {
                list.Column(date).Ago();
                table?.Invoke(list);
                list.DefaultSort(date, descending: true);
            },
            configure);
    }

    /// <summary>Adds the newest changes that people made. Everyone sees only changes of records they may read the history of.</summary>
    /// <param name="title">The heading.</param>
    /// <param name="rows">The most changes to show.</param>
    /// <param name="entities">The entities to follow. Without them it follows every resource of the panel.</param>
    public DashboardBuilder Activity(string title, int rows = 8, params Type[] entities)
    {
        ArgumentNullException.ThrowIfNull(entities);
        Add<Row>(WidgetKind.Activity, title, 1, widget => widget.Rows(rows), _ => Task.FromResult<object?>(null));
        Definition.Widgets[^1].Resources = entities.Length == 0 ? [.. _panel.Resources] : [.. entities.Select(Find)];
        return this;
    }

    /// <summary>Adds a text, for example a welcome or a few links.</summary>
    /// <param name="title">The heading.</param>
    /// <param name="text">The text. An empty line starts a new paragraph.</param>
    /// <param name="configure">Further settings, such as <c>Icon</c> and <c>Link</c>.</param>
    public DashboardBuilder Note(string title, string text, Action<WidgetBuilder<Row>>? configure = null)
    {
        Add(WidgetKind.Note, title, 1, configure, _ => Task.FromResult<object?>(null));
        Definition.Widgets[^1].Text = text;
        return this;
    }

    private DashboardBuilder AddList<T>(WidgetKind kind, string title, int span, Action<TableBuilder<T>>? table, Action<WidgetBuilder<T>>? configure) where T : class
    {
        var primary = Find(typeof(T));
        var list = new ResourceDefinition(primary.Entity, primary.Provider, primary.Name, primary.Form.Type)
        {
            Primary = primary,
            Label = primary.Label,
            PluralLabel = title,
            TitlePath = primary.TitlePath,
            Icon = primary.Icon,
            SoftDelete = primary.SoftDelete,
        };
        table?.Invoke(new TableBuilder<T>(list));
        if (list.Table.Columns.Count == 0)
        {
            list.Table.Columns.AddRange(primary.Table.Columns.Where(column => !column.IsHidden).Take(5));
        }

        if (list.Table.DefaultSort.Count == 0)
        {
            list.Table.DefaultSort.AddRange(primary.Table.DefaultSort);
        }

        Defaults.Complete(list);
        Add(kind, title, span, configure);
        Definition.Widgets[^1].Resource = list;
        return this;
    }

    /// <summary>Adds a number that your own code calculates.</summary>
    /// <param name="title">The heading.</param>
    /// <param name="load">Returns the number.</param>
    /// <param name="configure">Further settings.</param>
    public DashboardBuilder Number(string title, Func<WidgetContext, Task<decimal>> load, Action<WidgetBuilder<Row>>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(load);
        return Add(WidgetKind.Number, title, 1, configure, async context => new NumberResult(await load(context), null, null));
    }

    /// <summary>Adds a component that a plugin registered in the browser.</summary>
    /// <param name="title">The heading.</param>
    /// <param name="component">The name of the component.</param>
    /// <param name="load">Returns the data for the component. It is sent as JSON.</param>
    /// <param name="configure">Further settings.</param>
    public DashboardBuilder Custom(string title, string component, Func<WidgetContext, Task<object?>>? load = null, Action<WidgetBuilder<Row>>? configure = null)
    {
        Add(WidgetKind.Custom, title, 2, configure, load ?? (_ => Task.FromResult<object?>(null)));
        Definition.Widgets[^1].Component = component;
        return this;
    }

    private DashboardBuilder Add<T>(WidgetKind kind, string title, int span, Action<WidgetBuilder<T>>? configure, Func<WidgetContext, Task<object?>>? load = null) where T : class
    {
        var name = Names.Slug(title);
        if (name.Length == 0 || Definition.Widgets.Exists(item => item.Name == name))
        {
            name = $"{name}-{Definition.Widgets.Count + 1}".TrimStart('-');
        }

        var widget = new WidgetDefinition { Name = name, Title = title, Kind = kind, Span = span, Load = load, Resource = load is null ? Find(typeof(T)) : null };
        configure?.Invoke(new WidgetBuilder<T>(widget));
        if (widget is { Kind: WidgetKind.Line, DatePath: null })
        {
            throw new KalvatoConfigurationException($"The chart '{title}' needs On with a date, or By with a value to compare.");
        }

        if (widget is { Kind: WidgetKind.Area, DatePath: null } or { Kind: WidgetKind.Area, GroupPath: not null })
        {
            throw new KalvatoConfigurationException($"The chart '{title}' shows areas over time. It needs On with a date, and Series instead of By.");
        }

        if (widget is { Kind: WidgetKind.Heatmap, GroupPath: null, DatePath: null } or { Kind: WidgetKind.Heatmap, GroupPath: not null, SeriesPath: null } or { Kind: WidgetKind.Heatmap, GroupPath: null, SeriesPath: not null })
        {
            throw new KalvatoConfigurationException($"The chart '{title}' needs On with a date for a square per day, or By and Series for a square per pair of values.");
        }

        if (widget is { Kind: WidgetKind.Bar or WidgetKind.Pie, DatePath: null, GroupPath: null })
        {
            throw new KalvatoConfigurationException($"The chart '{title}' needs By with a value to compare.");
        }

        Definition.Widgets.Add(widget);
        return this;
    }

    private ResourceDefinition Find(Type type) =>
        _panel.Resources.FirstOrDefault(resource => resource.Form.Type == type || resource.Entity.ClrType == type)
        ?? throw new KalvatoConfigurationException($"The dashboard '{Definition.Name}' uses {type.Name}, which has no resource in this panel. The resource holds the rules for who sees what.");

    private DashboardBuilder Set(Action<DashboardDefinition> change)
    {
        change(Definition);
        return this;
    }
}

/// <summary>Sets up a widget.</summary>
/// <typeparam name="T">The entity.</typeparam>
public sealed class WidgetBuilder<T> where T : class
{
    private readonly WidgetDefinition _widget;

    internal WidgetBuilder(WidgetDefinition widget) => _widget = widget;

    /// <summary>Counts records. This is the default.</summary>
    public WidgetBuilder<T> Count() => Set(widget => widget.Measure = new(AggregateFunction.Count));

    /// <summary>Adds values up.</summary>
    public WidgetBuilder<T> Sum(Expression<Func<T, object?>> path) => Measure(AggregateFunction.Sum, path);

    /// <summary>Shows the average of values.</summary>
    public WidgetBuilder<T> Average(Expression<Func<T, object?>> path) => Measure(AggregateFunction.Average, path);

    /// <summary>Shows the lowest value.</summary>
    public WidgetBuilder<T> Min(Expression<Func<T, object?>> path) => Measure(AggregateFunction.Min, path);

    /// <summary>Shows the highest value.</summary>
    public WidgetBuilder<T> Max(Expression<Func<T, object?>> path) => Measure(AggregateFunction.Max, path);

    /// <summary>Uses only records that meet a condition.</summary>
    public WidgetBuilder<T> Where(Expression<Func<T, bool>> condition) => Where(_ => condition);

    /// <summary>Uses only records that meet a condition.</summary>
    public WidgetBuilder<T> Where(Func<KalvatoContext, Expression<Func<T, bool>>> condition) => Set(widget => widget.Condition = context => Filter.From(condition(context)));

    /// <summary>Places records in time. The widget then follows the period of the dashboard.</summary>
    /// <param name="date">The date of a record.</param>
    /// <param name="unit">The size of a step in a chart. By default it follows from the period.</param>
    public WidgetBuilder<T> On(Expression<Func<T, object?>> date, DateUnit? unit = null)
    {
        var path = Resolve(date);
        return Defaults.IsDate(path.Type)
            ? Set(widget => (widget.DatePath, widget.Unit) = (path.Text, unit))
            : throw new KalvatoConfigurationException($"'{path.Text}' is not a date.");
    }

    /// <summary>Compares the values of a property in bars.</summary>
    /// <param name="path">The value to compare by.</param>
    /// <param name="limit">The most bars. The rest is added up as "Other".</param>
    public WidgetBuilder<T> By(Expression<Func<T, object?>> path, int limit = 8)
    {
        var text = Resolve(path).Text;
        return Set(widget => (widget.GroupPath, widget.Limit, widget.Kind) = (text, Math.Clamp(limit, 1, 50), widget.Kind == WidgetKind.Line ? WidgetKind.Bar : widget.Kind));
    }

    /// <summary>Draws one line or one part of each bar for every value of a property.</summary>
    public WidgetBuilder<T> Series(Expression<Func<T, object?>> path)
    {
        var text = Resolve(path).Text;
        return Set(widget => widget.SeriesPath = text);
    }

    /// <summary>Draws a line.</summary>
    public WidgetBuilder<T> Line() => Set(widget => widget.Kind = WidgetKind.Line);

    /// <summary>Draws bars.</summary>
    public WidgetBuilder<T> Bar() => Set(widget => widget.Kind = WidgetKind.Bar);

    /// <summary>Draws a pie. Use it for a few parts of one whole.</summary>
    public WidgetBuilder<T> Pie() => Set(widget => (widget.Kind, widget.Limit) = (WidgetKind.Pie, Math.Min(widget.Limit, 5)));

    /// <summary>Fills the lines and puts them on top of each other, so the edge shows the total.</summary>
    public WidgetBuilder<T> Area() => Set(widget => widget.Kind = WidgetKind.Area);

    /// <summary>Draws squares that are darker where there is more: one for each day with <c>On</c>, or one for each pair of values with <c>By</c> and <c>Series</c>.</summary>
    public WidgetBuilder<T> Heatmap() => Set(widget => widget.Kind = WidgetKind.Heatmap);

    /// <summary>Shows how far a number is from a goal.</summary>
    public WidgetBuilder<T> Goal(decimal goal) => Goal(_ => Task.FromResult(goal));

    /// <summary>Shows how far a number is from a goal that your own code decides.</summary>
    public WidgetBuilder<T> Goal(Func<WidgetContext, Task<decimal>> goal)
    {
        ArgumentNullException.ThrowIfNull(goal);
        return _widget.Kind == WidgetKind.Number
            ? Set(widget => widget.Goal = goal)
            : throw new KalvatoConfigurationException($"The widget '{_widget.Title}' has no goal, because only a number has one.");
    }

    /// <summary>Shows an icon beside the heading.</summary>
    /// <param name="lucideIcon">The name of a Lucide icon.</param>
    public WidgetBuilder<T> Icon(string lucideIcon) => Set(widget => widget.Icon = lucideIcon);

    /// <summary>Adds a link below the widget.</summary>
    /// <param name="label">The text of the link.</param>
    /// <param name="address">A page of the panel, such as <c>orders?tab=to-pay</c>, or a complete address.</param>
    public WidgetBuilder<T> Link(string label, string address) => Set(widget => widget.Links.Add(new WidgetLink(label, address)));

    /// <summary>Shows values as money.</summary>
    /// <param name="currency">An ISO code, for example "USD".</param>
    public WidgetBuilder<T> Money(string currency) => Set(widget => widget.Currency = currency);

    /// <summary>Sets the digits after the decimal point.</summary>
    public WidgetBuilder<T> Decimals(int decimals) => Set(widget => widget.Decimals = decimals);

    /// <summary>Sets the rows of a table.</summary>
    public WidgetBuilder<T> Rows(int rows) => Set(widget => widget.Limit = Math.Clamp(rows, 1, 50));

    /// <summary>Sets the width in columns, out of four.</summary>
    public WidgetBuilder<T> Span(int columns) => Set(widget => widget.Span = Math.Clamp(columns, 1, 4));

    /// <summary>Adds a line of explanation.</summary>
    public WidgetBuilder<T> Text(string text) => Set(widget => widget.Text = text);

    /// <summary>Shows a drop as good news, for example for refunds.</summary>
    public WidgetBuilder<T> LowerIsBetter() => Set(widget => widget.LowerIsBetter = true);

    /// <summary>Requires a policy of the host app.</summary>
    public WidgetBuilder<T> Policy(string policy) => Set(widget => widget.Rules.Add(context => new(context.IsAllowedAsync(policy))));

    private WidgetBuilder<T> Measure(AggregateFunction function, Expression<Func<T, object?>> path)
    {
        var resolved = Resolve(path);
        if (!Defaults.IsNumber(resolved.Type))
        {
            throw new KalvatoConfigurationException($"'{resolved.Text}' is not a number.");
        }

        return Set(widget =>
        {
            widget.Measure = new(function, resolved.Text);
            widget.Decimals ??= resolved.Property is null ? null : Defaults.Decimals(resolved.Property);
        });
    }

    private DataPath Resolve(Expression<Func<T, object?>> path) => _widget.Resource is { } resource
        ? DataPath.Resolve(resource.Entity, DataPath.FromExpression(path))
        : throw new KalvatoConfigurationException($"The widget '{_widget.Title}' loads its own data, so it has no paths.");

    private WidgetBuilder<T> Set(Action<WidgetDefinition> change)
    {
        change(_widget);
        return this;
    }
}
