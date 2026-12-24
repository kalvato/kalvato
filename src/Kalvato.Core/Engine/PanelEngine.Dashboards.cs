using System.Globalization;
using Kalvato.Dashboards;
using Kalvato.Data;
using Kalvato.History;
using Kalvato.Languages;
using Kalvato.Resources;

namespace Kalvato.Engine;

/// <summary>What the browser knows about a dashboard.</summary>
public sealed record DashboardSchema(string Name, [property: Translated] string Title, int? Days, int? RefreshSeconds, IReadOnlyList<WidgetSchema> Widgets);

/// <summary>What the browser knows about a widget.</summary>
public sealed record WidgetSchema(
    string Name, [property: Translated] string Title, WidgetKind Kind, [property: Translated] string? Text, int Span, string? Currency, int? Decimals, string? Component, bool LowerIsBetter, bool HasPeriod, string? Resource)
{
    /// <summary>The name of a Lucide icon.</summary>
    public string? Icon { get; init; }

    /// <summary>The links below the widget.</summary>
    public IReadOnlyList<WidgetLink>? Links { get; init; }
}

/// <summary>The period of a dashboard.</summary>
/// <param name="From">The first day.</param>
/// <param name="To">The last day.</param>
public sealed record PeriodRequest(DateOnly? From = null, DateOnly? To = null);

/// <summary>The data of a number.</summary>
/// <param name="Value">The number.</param>
/// <param name="Previous">The number of the period before.</param>
/// <param name="Points">The number for each step of the period.</param>
public sealed record NumberResult(object? Value, object? Previous, IReadOnlyList<double>? Points)
{
    /// <summary>The number to reach. Null without a goal.</summary>
    public object? Goal { get; init; }
}

/// <summary>A change in the list of activity.</summary>
/// <param name="Resource">The name of the resource, for the address of the record.</param>
/// <param name="Label">What the record is.</param>
/// <param name="Key">The key of the record.</param>
/// <param name="Title">The name of the record at that time.</param>
/// <param name="Kind">What happened.</param>
/// <param name="User">Who did it.</param>
/// <param name="At">When it happened.</param>
public sealed record ActivityEntry(string Resource, [property: Translated] string Label, string Key, string Title, HistoryKind Kind, string? User, DateTime At);

/// <summary>The data of a chart.</summary>
/// <param name="Labels">The names of the steps or bars. Dates are written as year, month and day.</param>
/// <param name="Unit">The size of a step in time.</param>
/// <param name="Series">The lines or groups of bars.</param>
public sealed record ChartResult(IReadOnlyList<string> Labels, DateUnit? Unit, IReadOnlyList<ChartSeries> Series)
{
    /// <summary>True when the last label adds up everything that has no bar of its own.</summary>
    public bool HasOther { get; init; }
}

/// <summary>One line, or one color of bars.</summary>
/// <param name="Name">The name. Null when there is only one.</param>
/// <param name="Values">One value for each label.</param>
public sealed record ChartSeries(string? Name, IReadOnlyList<double> Values);

/// <summary>The data of a table.</summary>
public sealed record TableResult(IReadOnlyList<ColumnSchema> Columns, IReadOnlyList<RecordResult> Rows);

public sealed partial class PanelEngine
{
    /// <summary>The most steps of a chart. More would not be readable.</summary>
    private const int MaxSteps = 400;

    /// <summary>The most lines of a chart, because more colors cannot be told apart.</summary>
    private const int MaxSeries = 6;

    /// <summary>Returns the dashboards that a user may open.</summary>
    public async Task<IReadOnlyList<DashboardDefinition>> DashboardsAsync(KalvatoContext context)
    {
        var allowed = new List<DashboardDefinition>();
        foreach (var dashboard in Panel.Dashboards)
        {
            if (await PassesAsync(context, dashboard.Rules))
            {
                allowed.Add(dashboard);
            }
        }

        return allowed;
    }

    /// <summary>Describes a dashboard, with the widgets that a user may see.</summary>
    public async Task<DashboardSchema> DashboardAsync(KalvatoContext context, string name)
    {
        var dashboard = await FindDashboardAsync(context, name);
        var widgets = new List<WidgetSchema>();
        foreach (var widget in dashboard.Widgets)
        {
            if (await CanSeeAsync(context, widget))
            {
                widgets.Add(new WidgetSchema(
                    widget.Name, widget.Title, widget.Kind, widget.Text, widget.Span, widget.Currency, widget.Decimals, widget.Component,
                    widget.LowerIsBetter, widget.DatePath is not null || (widget.Load is not null && widget.Kind is not (WidgetKind.Activity or WidgetKind.Note)), widget.Resource?.Name)
                {
                    Icon = widget.Icon,
                    Links = widget.Links.Count == 0 ? null : widget.Links,
                });
            }
        }

        return new DashboardSchema(dashboard.Name, dashboard.Title, dashboard.Days, dashboard.RefreshSeconds, widgets);
    }

    /// <summary>Loads the data of a widget.</summary>
    public async Task<object?> WidgetAsync(KalvatoContext context, string dashboardName, string widgetName, PeriodRequest request)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(request);
        var dashboard = await FindDashboardAsync(context, dashboardName);
        var widget = dashboard.Widgets.Find(item => item.Name == widgetName);
        if (widget is null || !await CanSeeAsync(context, widget))
        {
            throw KalvatoException.NotFound("This widget does not exist or you cannot see it.");
        }

        var to = request.To ?? Today(context);
        var from = request.From ?? Back(to, (dashboard.Days ?? 30) - 1);
        if (from > to)
        {
            throw KalvatoException.Invalid("The period ends before it starts.");
        }

        // Without a period on the page, a number counts everything and a chart shows the last days.
        var limits = dashboard.Days is not null || request.From is not null || widget.Kind is WidgetKind.Line or WidgetKind.Area;
        if (widget.Kind == WidgetKind.Activity)
        {
            return await ActivityAsync(context, widget);
        }

        if (widget.Load is { } load)
        {
            return await WithGoalAsync(await load(new WidgetContext(context, from, to)));
        }

        var resource = widget.Resource!;
        var condition = widget.Condition?.Invoke(context);
        return widget.Kind switch
        {
            WidgetKind.Table or WidgetKind.Feed => await TableAsync(context, resource, widget, condition, limits ? (from, to) : null),
            WidgetKind.Number => await WithGoalAsync(await NumberAsync(context, resource, widget, condition, limits ? (from, to) : null)),
            WidgetKind.Heatmap when widget.GroupPath is null => await ChartAsync(context, resource, new ChartQuery(widget.Measure, widget.DatePath, DateUnit.Day, null, null, 0), condition, (from, to)),
            _ => await ChartAsync(context, resource, new ChartQuery(widget.Measure, widget.DatePath, widget.Unit, widget.GroupPath, widget.SeriesPath, widget.Limit) { MaxSeries = widget.Kind == WidgetKind.Heatmap ? 12 : MaxSeries }, condition, limits || widget.GroupPath is null ? (from, to) : null),
        };

        async Task<object?> WithGoalAsync(object? result) =>
            result is NumberResult number && widget.Goal is { } goal ? number with { Goal = ValueCodec.ToJson(await goal(new WidgetContext(context, from, to))) } : result;
    }

    /// <summary>The newest changes of several resources. A resource whose history the user may not read is left out.</summary>
    private async Task<IReadOnlyList<ActivityEntry>> ActivityAsync(KalvatoContext context, WidgetDefinition widget)
    {
        var entries = new List<ActivityEntry>();
        foreach (var resource in widget.Resources!)
        {
            if (await CanAsync(context, resource, Ability.View) && await CanAsync(context, resource, Ability.History))
            {
                var changes = await ListHistoryAsync(context, new ResourceView(resource, null), new HistoryRequest());
                entries.AddRange(changes.Entries.Take(widget.Limit).Select(entry => new ActivityEntry(resource.Name, resource.Label, entry.Key, entry.Title, entry.Kind, entry.User, entry.At)));
            }
        }

        return [.. entries.OrderByDescending(entry => entry.At).Take(widget.Limit)];
    }

    private static DateOnly Today(KalvatoContext context) =>
        DateOnly.FromDateTime((context.Services.GetService(typeof(TimeProvider)) as TimeProvider ?? TimeProvider.System).GetUtcNow().UtcDateTime);

    private static DateOnly Back(DateOnly day, int days) => DateOnly.FromDayNumber(Math.Max(0, day.DayNumber - days));

    private static async Task<bool> PassesAsync(KalvatoContext context, IEnumerable<AccessRule> rules)
    {
        foreach (var rule in rules)
        {
            if (!await context.DecideAsync(rule, () => rule(context)))
            {
                return false;
            }
        }

        return true;
    }

    private async Task<DashboardDefinition> FindDashboardAsync(KalvatoContext context, string name) =>
        Panel.Dashboards.FirstOrDefault(item => item.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } dashboard && await PassesAsync(context, dashboard.Rules)
            ? dashboard
            : throw KalvatoException.NotFound("This page does not exist or you cannot open it.");

    /// <summary>A widget disappears when it uses a resource or a value that the user may not see.</summary>
    private async Task<bool> CanSeeAsync(KalvatoContext context, WidgetDefinition widget)
    {
        if (!await PassesAsync(context, widget.Rules))
        {
            return false;
        }

        if (widget.Resources is { } resources)
        {
            foreach (var item in resources)
            {
                if (await CanAsync(context, item, Ability.View) && await CanAsync(context, item, Ability.History))
                {
                    return true;
                }
            }

            return false;
        }

        return widget.Resource is not { } resource || (await CanAsync(context, resource, Ability.View) && (widget.Kind is WidgetKind.Table or WidgetKind.Feed
            || await AllVisibleAsync(context, resource.Entity, new[] { widget.Measure.Path, widget.DatePath, widget.GroupPath, widget.SeriesPath }.OfType<string>())));
    }

    private async Task<TableResult> TableAsync(KalvatoContext context, ResourceDefinition resource, WidgetDefinition widget, Filter? condition, (DateOnly From, DateOnly To)? period)
    {
        var columns = await VisibleAsync(context, resource, resource.Table.Columns);
        var query = await QueryAsync(context, new ResourceView(resource, null), new ListRequest(), columns);
        var reader = await ReaderAsync(context, resource, columns);
        query = query with { Select = reader.Paths, Take = widget.Limit, Filter = Filter.All(query.Filter, condition, Within(resource.Entity, widget.DatePath, period)) };
        var rows = await RunAsync(context, resource, false, session => session.ListAsync(query, context.CancellationToken));
        return new TableResult(await ColumnsAsync(context, resource, columns), [.. rows.Select(reader.Read)]);
    }

    private async Task<NumberResult> NumberAsync(KalvatoContext context, ResourceDefinition resource, WidgetDefinition widget, Filter? condition, (DateOnly From, DateOnly To)? period)
    {
        var entity = resource.Entity;
        if (widget.DatePath is null || period is not { } days)
        {
            var total = await MeasureAsync(context, resource, condition, [], widget.Measure);
            return new NumberResult(ValueCodec.ToJson(total[0][0]), null, null);
        }

        var length = days.To.DayNumber - days.From.DayNumber + 1;
        var before = Back(days.From, 1);
        var now = await MeasureAsync(context, resource, Filter.All(condition, Within(entity, widget.DatePath, days)), [], widget.Measure);
        var previous = await MeasureAsync(context, resource, Filter.All(condition, Within(entity, widget.DatePath, (Back(before, length - 1), before))), [], widget.Measure);
        var trend = await ChartAsync(context, resource, new ChartQuery(widget.Measure, widget.DatePath, null, null, null, 0), condition, days);
        return new NumberResult(ValueCodec.ToJson(now[0][0]) ?? 0, ValueCodec.ToJson(previous[0][0]) ?? 0, trend.Series.Count == 0 ? null : trend.Series[0].Values);
    }

    /// <summary>What a chart asks for. Plain-language questions use the same description.</summary>
    internal sealed record ChartQuery(Aggregate Measure, string? DatePath, DateUnit? Unit, string? GroupPath, string? SeriesPath, int Limit)
    {
        /// <summary>The most groups that the database may return. A chart with more is refused.</summary>
        public int? MaxGroups { get; init; }

        /// <summary>The most values of the second property. The rest is added up.</summary>
        public int MaxSeries { get; init; } = PanelEngine.MaxSeries;

        /// <summary>True when the limit counts without the bar that adds up the rest, as in "the top 5".</summary>
        public bool KeepsLimit { get; init; }
    }

    /// <summary>Loads a chart over time, or a chart that compares values.</summary>
    internal async Task<ChartResult> ChartAsync(KalvatoContext context, ResourceDefinition resource, ChartQuery query, Filter? condition, (DateOnly From, DateOnly To)? period)
    {
        var entity = resource.Entity;
        var where = Filter.All(condition, Within(entity, query.DatePath, period));
        if (query.GroupPath is { } groupPath)
        {
            var group = DataPath.Resolve(entity, groupPath);
            var rows = await MeasureAsync(context, resource, where, [new(groupPath), .. query.SeriesPath is null ? [] : new[] { new Grouping(query.SeriesPath) }], query.Measure, query.MaxGroups, query.SeriesPath is null);
            var bars = Top(rows, 0, query.Limit + (query.KeepsLimit && query.Measure.Function is (AggregateFunction.Sum or AggregateFunction.Count) && rows.Select(row => row[0]).Distinct().Count() > query.Limit ? 1 : 0), query.Measure.Function, group, keepOrder: Choice.For(group.Property!) is not null || Defaults.IsNumber(group.Type) || group.Type == typeof(bool));
            var chart = Pivot(entity, query, rows, bars.Labels, row => bars.Find(row[0]), null) with { HasOther = bars.HasOther };
            if (rows.Count > query.MaxGroups && bars.HasOther)
            {
                // Only the largest groups came back. What is missing belongs to the last bar.
                var all = await MeasureAsync(context, resource, where, [], query.Measure);
                chart = chart with { Series = [chart.Series[0] with { Values = [.. chart.Series[0].Values.SkipLast(1), Number(all[0][0]) - chart.Series[0].Values.SkipLast(1).Sum()] }] };
            }

            return chart;
        }

        var (from, to) = period!.Value;
        var unit = query.Unit ?? (to.DayNumber - from.DayNumber) switch { <= 92 => DateUnit.Day, <= 1100 => DateUnit.Month, _ => DateUnit.Year };
        var steps = Steps(from, to, unit);
        var points = await MeasureAsync(context, resource, where, [new(query.DatePath!, unit), .. query.SeriesPath is null ? [] : new[] { new Grouping(query.SeriesPath) }], query.Measure, query.MaxGroups);
        return Pivot(entity, query, points, [.. steps.Select(step => step.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))], row => row[0] is null ? -1 : steps.IndexOf(Day(row[0]!)), unit);
    }

    private static ChartResult Pivot(EntityModel entity, ChartQuery query, IReadOnlyList<object?[]> rows, IReadOnlyList<string> labels, Func<object?[], int> place, DateUnit? unit)
    {
        var canAdd = query.Measure.Function is AggregateFunction.Sum or AggregateFunction.Count;
        var (names, find, _) = query.SeriesPath is { } path
            ? Top(rows, 1, query.MaxSeries, query.Measure.Function, DataPath.Resolve(entity, path), keepOrder: true)
            : ([null!], _ => 0, false);
        var values = names.Select(_ => new double[labels.Count]).ToList();
        foreach (var row in rows)
        {
            var (index, series) = (place(row), query.SeriesPath is null ? 0 : find(row[1]));
            if (index < 0 || series < 0)
            {
                continue;
            }

            var value = Number(row[^1]);
            values[series][index] = canAdd ? values[series][index] + value : value;
        }

        return new ChartResult(labels, unit, [.. names.Select((name, index) => new ChartSeries(name, values[index]))]);
    }

    /// <summary>Keeps the largest groups and adds the rest up as "Other". An average cannot be added up, so the rest is left out there.</summary>
    private static (IReadOnlyList<string> Labels, Func<object?, int> Find, bool HasOther) Top(
        IReadOnlyList<object?[]> rows, int column, int limit, AggregateFunction function, DataPath path, bool keepOrder)
    {
        var canAdd = function is AggregateFunction.Sum or AggregateFunction.Count;
        var choices = path.Property is null ? null : Choice.For(path.Property);
        var groups = rows.GroupBy(row => Key(row[column])).Select(group => (group.Key, Value: group.First()[column], Total: canAdd ? group.Sum(row => Number(row[^1])) : group.Max(row => Number(row[^1]))))
            .OrderByDescending(group => group.Total).ToList();
        var kept = groups.Take(groups.Count > limit && canAdd ? limit - 1 : limit).ToList();
        if (keepOrder)
        {
            // A color belongs to a value, so the order must not follow the size.
            kept = [.. kept.OrderBy(group => choices is null ? 0 : choices.ToList().FindIndex(choice => choice.Value.ToString() == group.Key)).ThenBy(group => group.Value as IComparable)];
        }

        var labels = kept.Select(group => group.Value is null or "" ? "None" : choices?.FirstOrDefault(choice => choice.Value.ToString() == group.Key)?.Label
            ?? (group.Value is bool flag ? flag ? "Yes" : "No" : group.Key)).ToList();
        var hasOther = canAdd && groups.Count > kept.Count;
        if (hasOther)
        {
            labels.Add("Other");
        }

        var places = kept.Select((group, index) => (group.Key, index)).ToDictionary(item => item.Key, item => item.index, StringComparer.Ordinal);
        return (labels, value => places.TryGetValue(Key(value), out var index) ? index : hasOther ? labels.Count - 1 : -1, hasOther);

        static string Key(object? value) => ValueCodec.ToJson(value)?.ToString() ?? "";
    }

    /// <summary>Runs a total with every rule that hides records from this user.</summary>
    private async Task<IReadOnlyList<object?[]>> MeasureAsync(KalvatoContext context, ResourceDefinition resource, Filter? condition, IReadOnlyList<Grouping> groups, Aggregate measure, int? most = null, bool keepsLargest = false)
    {
        await RequireAsync(context, resource, Ability.View);
        if (!await AllVisibleAsync(context, resource.Entity, groups.Select(group => group.Path).Append(measure.Path!).Where(path => path is not null)))
        {
            throw KalvatoException.Forbidden();
        }

        if (Panel.Tenants is { } tenants && groups.Select(group => group.Path).Append(measure.Path).OfType<string>().Any(path => tenants.Leaks(resource.Entity, path)))
        {
            throw new KalvatoConfigurationException($"A widget on {resource.PluralLabel} mixes the records of every {tenants.Label.ToLowerInvariant()}. Start it from the records of the tenant instead.");
        }

        var query = new EntityQuery(resource.Entity) { Filter = Filter.All(Scope(context, resource), condition), Take = groups.Count == 0 || most is null ? null : most + 1 };
        var rows = await RunAsync(context, resource, false, session => session.AggregateAsync(query, groups, [measure], context.CancellationToken));
        return rows.Count > most && !keepsLargest ? throw KalvatoException.Invalid("There are too many different values for a chart. Pick another value, or show the records in a table.") : rows;
    }

    /// <summary>The records of some days. The last day counts as a whole.</summary>
    private static Filter? Within(EntityModel entity, string? path, (DateOnly From, DateOnly To)? period)
    {
        if (path is null || period is not { } days)
        {
            return null;
        }

        var property = DataPath.Resolve(entity, path).Property!;
        return Filter.All(
            Filter.Where(path, FilterOperator.GreaterOrEqual, Read(days.From)),
            days.To == DateOnly.MaxValue ? null : Filter.Where(path, FilterOperator.Less, Read(days.To.AddDays(1))));

        object Read(DateOnly day) => ValueCodec.TryRead(day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), property, out var value) ? value! : throw KalvatoException.Invalid("This day is not valid.");
    }

    private static List<DateOnly> Steps(DateOnly from, DateOnly to, DateUnit unit)
    {
        var steps = new List<DateOnly>();
        var step = unit switch { DateUnit.Day => from, DateUnit.Month => new(from.Year, from.Month, 1), _ => new DateOnly(from.Year, 1, 1) };
        while (step <= to)
        {
            if (steps.Count == MaxSteps)
            {
                throw KalvatoException.Invalid("This period is too long for a chart with such small steps.");
            }

            steps.Add(step);
            step = unit switch { DateUnit.Day => step.AddDays(1), DateUnit.Month => step.AddMonths(1), _ => step.AddYears(1) };
        }

        return steps;
    }

    private static DateOnly Day(object value) => value switch
    {
        DateOnly day => day,
        DateTime time => DateOnly.FromDateTime(time),
        DateTimeOffset offset => DateOnly.FromDateTime(offset.UtcDateTime),
        _ => throw new InvalidOperationException($"{value.GetType().Name} is not a date."),
    };

    private static double Number(object? value) => value is null ? 0 : Convert.ToDouble(value, CultureInfo.InvariantCulture);
}
