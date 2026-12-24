using System.Data.Common;
using System.Globalization;
using System.Text.Json;
using Kalvato.Data;
using Kalvato.Languages;
using Kalvato.Resources;
using Kalvato.Storage;

namespace Kalvato.Engine;

/// <summary>How an answer is shown.</summary>
public enum AnswerKind
{
    /// <summary>A list of records.</summary>
    Table,

    /// <summary>One number.</summary>
    Number,

    /// <summary>A bar for each value or step in time.</summary>
    Bar,

    /// <summary>A line over time.</summary>
    Line,

    /// <summary>The parts of a whole.</summary>
    Pie,
}

/// <summary>A time that moves along with the calendar.</summary>
public enum PeriodName
{
    /// <summary>This day.</summary>
    Today,

    /// <summary>The day before.</summary>
    Yesterday,

    /// <summary>From Monday to Sunday.</summary>
    ThisWeek,

    /// <summary>The week before.</summary>
    LastWeek,

    /// <summary>This calendar month.</summary>
    ThisMonth,

    /// <summary>The calendar month before.</summary>
    LastMonth,

    /// <summary>This quarter of the calendar year.</summary>
    ThisQuarter,

    /// <summary>The quarter before.</summary>
    LastQuarter,

    /// <summary>This calendar year.</summary>
    ThisYear,

    /// <summary>The calendar year before.</summary>
    LastYear,

    /// <summary>Seven days, up to and including today.</summary>
    Last7Days,

    /// <summary>30 days, up to and including today.</summary>
    Last30Days,

    /// <summary>90 days, up to and including today.</summary>
    Last90Days,

    /// <summary>365 days, up to and including today.</summary>
    Last365Days,
}

/// <summary>The days that a question is about: a name, or a first and a last day.</summary>
public sealed record QuestionPeriod
{
    /// <summary>The path of the date.</summary>
    public string? Path { get; init; }

    /// <summary>A period that moves along with the calendar.</summary>
    public PeriodName? Name { get; init; }

    /// <summary>The first day, when there is no name. Null has no start.</summary>
    public DateOnly? From { get; init; }

    /// <summary>The last day, when there is no name. Null has no end.</summary>
    public DateOnly? To { get; init; }
}

/// <summary>
/// A question about the data. It names resources and fields, and has no way to change anything. Whoever wrote it, a person or a language model,
/// it is checked against the setup and the rights of the user before it runs.
/// </summary>
public sealed record QuestionRequest
{
    /// <summary>The name of the resource.</summary>
    public string? Resource { get; init; }

    /// <summary>How the answer is shown.</summary>
    public AnswerKind Show { get; init; }

    /// <summary>The condition on records.</summary>
    public ConditionRequest? Where { get; init; }

    /// <summary>The days that count.</summary>
    public QuestionPeriod? Period { get; init; }

    /// <summary>How records become a number. Not used for a table.</summary>
    public AggregateFunction Measure { get; init; }

    /// <summary>The path of the value to add up or compare. Not used for a count.</summary>
    public string? Of { get; init; }

    /// <summary>The path that a chart is split into bars, steps or parts by.</summary>
    public string? GroupBy { get; init; }

    /// <summary>The size of a step in time. Null picks one that fits.</summary>
    public DateUnit? Unit { get; init; }

    /// <summary>The path that gives every bar or step its colors.</summary>
    public string? SplitBy { get; init; }

    /// <summary>The order of a table.</summary>
    public IReadOnlyList<Sort>? Sort { get; init; }

    /// <summary>The most rows or bars.</summary>
    public int? Limit { get; init; }
}

/// <summary>The answer to a question.</summary>
/// <param name="Question">The question as it was understood, with the names from the setup.</param>
/// <param name="Data">A <see cref="TableResult"/>, a <see cref="NumberResult"/> or a <see cref="ChartResult"/>.</param>
/// <param name="Currency">The currency of the number or chart.</param>
/// <param name="Decimals">Digits after the decimal point.</param>
/// <param name="Total">For a table, how many records there are.</param>
public sealed record QuestionAnswer(QuestionRequest Question, object Data, string? Currency, int? Decimals, TotalCount? Total);

/// <summary>What a question about one resource can use.</summary>
/// <param name="Columns">Every field.</param>
/// <param name="Measures">The names of fields to add up or compare.</param>
/// <param name="Groups">The names of fields that split a chart into bars or parts.</param>
/// <param name="Dates">The names of dates.</param>
public sealed record QuestionFields(IReadOnlyList<ColumnSchema> Columns, IReadOnlyList<string> Measures, IReadOnlyList<string> Groups, IReadOnlyList<string> Dates);

/// <summary>A question that somebody keeps.</summary>
public sealed record SavedQuestion(Guid Id, string Name, QuestionRequest Question, string? Dashboard, bool IsShared, bool IsMine);

/// <summary>A question to keep.</summary>
/// <param name="Name">The name.</param>
/// <param name="Question">The question.</param>
/// <param name="Dashboard">The dashboard that shows the answer as a card.</param>
/// <param name="IsShared">True to show it to everyone.</param>
public sealed record SaveQuestionRequest(string? Name, QuestionRequest? Question, string? Dashboard, bool IsShared);

public sealed partial class PanelEngine
{
    private const int MaxAnswerRows = 100;

    /// <summary>The most different values that a question may group by. Beyond this, a chart says nothing and the database works for nothing.</summary>
    internal int MaxGroups { get; set; } = 2000;

    private const int MaxQuestions = 100;

    /// <summary>The longest time that an answer may take.</summary>
    internal TimeSpan AnswerTime { get; set; } = TimeSpan.FromSeconds(20);

    /// <summary>The same user, who can now only read, and only what questions may reach.</summary>
    internal static KalvatoContext ForQuestion(KalvatoContext context, CancellationToken stop) =>
        new(context.User, context.Services, stop) { Origin = Origin.Question, ReadOnly = true, TenantKey = context.TenantKey };

    /// <summary>
    /// Returns the values that a question may use: what the pages of the resource show, and what the pages of the records it points to show.
    /// Anything that this user cannot see is left out.
    /// </summary>
    internal async Task<IReadOnlyList<ColumnDefinition>> QuestionFieldsAsync(KalvatoContext context, ResourceDefinition resource)
    {
        var fields = new Dictionary<string, ColumnDefinition>(StringComparer.OrdinalIgnoreCase);
        foreach (var column in Shown(resource))
        {
            Add(column.Path!, column, column.Label);
        }

        foreach (var path in resource.Table.Filters.Select(filter => filter.Path).OfType<DataPath>())
        {
            Add(path, null, null);
        }

        foreach (var navigation in resource.Entity.Navigations.Where(navigation => navigation is { Kind: NavigationKind.Reference, HoldsForeignKey: true, IsOwned: false }))
        {
            // A rule that hides some of the linked records would be bypassed by a value that comes along with ours.
            if (Panel.Find(navigation.Target) is not { } target || !await CanAsync(context, target, Ability.View) || RuleScope(context, target) is not null)
            {
                continue;
            }

            foreach (var column in Shown(target).Where(column => column.Path!.Property is not null && column.Path.Navigations.Count == 0))
            {
                if (DataPath.TryResolve(resource.Entity, $"{navigation.Name}.{column.Path!.Text}") is { } path)
                {
                    Add(path, column, null);
                }
            }
        }

        return await VisibleAsync(context, resource, fields.Values);

        static IEnumerable<ColumnDefinition> Shown(ResourceDefinition resource) => resource.Table.Columns.Concat(resource.Entries).Where(column => column.Path is not null);

        void Add(DataPath path, ColumnDefinition? like, string? label)
        {
            if (fields.ContainsKey(path.Text) || (path.Property is { } property && (Defaults.IsJson(property) || property.Type == typeof(byte[])))
                || like?.Kind is DisplayKind.Image or DisplayKind.File or DisplayKind.Json || Panel.Tenants?.Leaks(resource.Entity, path.Text) == true)
            {
                return;
            }

            var field = Defaults.Column(resource, path);
            field.IsSortable = true;
            if (like is not null)
            {
                (field.Kind, field.Currency, field.Decimals, field.Choices) = (like.Kind, like.Currency, like.Decimals, like.Choices ?? field.Choices);
            }

            field.Label = label ?? field.Label;
            fields[path.Text] = field;
        }
    }

    /// <summary>The resources that questions can be about.</summary>
    internal async Task<IReadOnlyList<ResourceDefinition>> QuestionResourcesAsync(KalvatoContext context) =>
        [.. (await ResourcesAsync(context)).Where(resource => resource is { IsSingle: false, Primary: null })];

    /// <summary>The fields of a resource, and where each of them fits.</summary>
    internal async Task<QuestionFields> QuestionSchemaAsync(KalvatoContext context, string name)
    {
        var resource = (await OpenAsync(context, name)).Resource;
        var fields = await QuestionFieldsAsync(context, resource);
        return new(
            await ColumnsAsync(context, resource, fields),
            Names(field => Defaults.IsNumber(field.Path!.Type) && !(field.Path.Navigations.Count == 0 && resource.Entity.Key.Contains(field.Path.Text))),
            Names(field => field.Path!.Property is not null && !Defaults.IsDate(field.Path.Type)),
            Names(field => Defaults.IsDate(field.Path!.Type)));

        IReadOnlyList<string> Names(Func<ColumnDefinition, bool> fits) => [.. fields.Where(fits).Select(field => field.Name)];
    }

    /// <summary>The most common values of the fields that the developer wants to share with a language model.</summary>
    internal async Task<IReadOnlyList<string>> SharedValuesAsync(KalvatoContext context, ResourceDefinition resource, string path)
    {
        var rows = await MeasureAsync(context, resource, null, [new(path)], new(AggregateFunction.Count), 50);
        return [.. rows.Select(row => ValueCodec.ToJson(row[0])?.ToString()).OfType<string>().Where(text => text.Length is > 0 and <= 100)];
    }

    /// <summary>Checks a question and answers it. A question that does not fit is refused, never changed.</summary>
    /// <param name="context">Who is asking. Use <see cref="ForQuestion"/>.</param>
    /// <param name="question">The question.</param>
    public async Task<QuestionAnswer> AnswerAsync(KalvatoContext context, QuestionRequest question)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(question);
        using var timer = CancellationTokenSource.CreateLinkedTokenSource(context.CancellationToken);
        timer.CancelAfter(AnswerTime);
        try
        {
            return await AnswerInTimeAsync(ForQuestion(context, timer.Token), question);
        }
        catch (Exception error) when (error is OperationCanceledException or DbException && timer.IsCancellationRequested && !context.CancellationToken.IsCancellationRequested)
        {
            throw KalvatoException.Invalid("This question takes too long to answer. Ask about fewer records or a shorter time.");
        }
    }

    private async Task<QuestionAnswer> AnswerInTimeAsync(KalvatoContext context, QuestionRequest question)
    {
        var view = await OpenAsync(context, question.Resource ?? "");
        var resource = view.Resource;
        var fields = await QuestionFieldsAsync(context, resource);
        var condition = question.Where is null ? null : await ConditionAsync(context, resource, fields, question.Where, 0);
        question = question with { Resource = resource.Name, Where = question.Where is null ? null : Clean(question.Where) };

        (DateOnly From, DateOnly To)? days = null;
        string? date = null;
        if (question.Period is { } period)
        {
            var field = Find(period.Path);
            date = Defaults.IsDate(field.Path!.Type) ? field.Name : throw NotFor(field);
            days = Days(period, Today(context));
            question = question with { Period = period.Name is null ? period with { Path = date } : new() { Path = date, Name = period.Name } };
        }

        var where = Filter.All(condition, Within(resource.Entity, date, days));
        if (question.Show == AnswerKind.Table)
        {
            return await ListAnswerAsync();
        }

        var measured = question.Measure == AggregateFunction.Count ? null : Find(question.Of);
        if (measured is not null && !Defaults.IsNumber(measured.Path!.Type))
        {
            throw NotFor(measured);
        }

        var measure = new Aggregate(question.Measure, measured?.Name);
        question = question with { Of = measured?.Name, Sort = null };
        if (question.Show == AnswerKind.Number)
        {
            var total = await MeasureAsync(context, resource, where, [], measure);
            return new(question with { GroupBy = null, SplitBy = null, Unit = null, Limit = null }, new NumberResult(ValueCodec.ToJson(total[0][0]), null, null), measured?.Currency, measured?.Decimals, null);
        }

        var group = Find(question.GroupBy);
        var split = question.SplitBy is null || question.Show == AnswerKind.Pie ? null : Groupable(Find(question.SplitBy));
        var isTime = Defaults.IsDate(group.Path!.Type);
        if (question.Show != AnswerKind.Bar && isTime != (question.Show == AnswerKind.Line))
        {
            throw NotFor(group);
        }

        ChartResult chart;
        if (isTime)
        {
            question = question with { Limit = null };
            chart = await RangeAsync(group.Name) is { } range
                ? await ChartAsync(context, resource, new(measure, group.Name, question.Unit, null, split?.Name, 0) { MaxGroups = MaxGroups }, where, range)
                : new([], question.Unit ?? DateUnit.Day, []);
        }
        else
        {
            var most = question.Show == AnswerKind.Pie ? MaxSeries : 50;
            question = question with { Unit = null, Limit = Math.Clamp(question.Limit ?? Math.Min(10, most), 1, most) };
            chart = await ChartAsync(context, resource, new(measure, null, null, Groupable(group).Name, split?.Name, question.Limit!.Value) { MaxGroups = MaxGroups, KeepsLimit = true }, where, null);
        }

        return new(question with { GroupBy = group.Name, SplitBy = split?.Name }, chart, measured?.Currency, measured?.Decimals, null);

        ColumnDefinition Find(string? name) => fields.FirstOrDefault(field => field.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            ?? throw KalvatoException.Invalid(string.IsNullOrEmpty(name) ? Text.Get("The question does not say which value it is about.") : Text.Get("There is no value called '{name}' here.", ("name", name)));

        KalvatoException NotFor(ColumnDefinition field) => KalvatoException.Invalid(Text.Get("{label} does not fit in this place of the question.", ("label", Text.Get(field.Label))));

        // A count of linked records cannot be grouped, and a chart of single moments would have a bar for every record.
        ColumnDefinition Groupable(ColumnDefinition field) => field.Path!.Property is null || Defaults.IsDate(field.Path.Type) ? throw NotFor(field) : field;

        ConditionRequest Clean(ConditionRequest request) => request.Items is { } items
            ? new() { Any = request.Any, Items = [.. items.Select(Clean)] }
            : new()
            {
                Path = fields.FirstOrDefault(field => field.Name.Equals(request.Path, StringComparison.OrdinalIgnoreCase))?.Name ?? request.Path,
                Operator = request.Operator,
                Value = request.Operator is FilterOperator.IsNull or FilterOperator.IsNotNull ? null : request.Value,
            };

        static IEnumerable<string> Used(ConditionRequest? request) => request is null ? [] : request.Items is { } items ? items.SelectMany(Used) : [request.Path!];

        // The steps of a chart end with the data, so that the rest of this year is not drawn as a fall to zero.
        async Task<(DateOnly From, DateOnly To)?> RangeAsync(string path)
        {
            var first = await MeasureAsync(context, resource, where, [], new(AggregateFunction.Min, path));
            var last = await MeasureAsync(context, resource, where, [], new(AggregateFunction.Max, path));
            if (first[0][0] is not { } low || last[0][0] is not { } high)
            {
                return null;
            }

            var (from, to) = (Day(low), Day(high));
            if (path == date && days is { } asked)
            {
                var today = Today(context);
                from = asked.From == DateOnly.MinValue ? from : asked.From;
                to = asked.To <= today ? asked.To : to > today ? to : today < from ? from : today;
            }

            return (from, to);
        }

        async Task<QuestionAnswer> ListAnswerAsync()
        {
            var columns = await VisibleAsync(context, resource, resource.Table.Columns);
            var sort = question.Sort?.Take(3).Select(item => new Sort(Find(item.Path).Name, item.Descending)).ToList();
            var needed = Used(question.Where).Concat(sort?.Select(item => item.Path) ?? []).Append(date).OfType<string>();

            // A condition on a value that has no column would leave people guessing.
            var extra = needed.Distinct(StringComparer.OrdinalIgnoreCase).Where(path => !columns.Any(column => column.Name.Equals(path, StringComparison.OrdinalIgnoreCase)))
                .Select(path => fields.FirstOrDefault(field => field.Name.Equals(path, StringComparison.OrdinalIgnoreCase))).OfType<ColumnDefinition>();
            columns = [.. columns, .. extra];

            var limit = Math.Clamp(question.Limit ?? 25, 1, MaxAnswerRows);
            var query = await QueryAsync(context, view, new ListRequest { Sort = sort }, fields);
            var reader = await ReaderAsync(context, resource, columns);
            query = query with { Select = reader.Paths, Filter = Filter.All(query.Filter, where), Take = limit };
            var (rows, count) = await RunAsync(context, resource, false, async session =>
                (await session.ListAsync(query, context.CancellationToken),
                 await session.CountAsync(query with { Select = [], Sort = [], Take = null }, CountLimit + 1, context.CancellationToken)));
            return new(
                question with { Measure = AggregateFunction.Count, Of = null, GroupBy = null, SplitBy = null, Unit = null, Sort = sort is { Count: > 0 } ? sort : null, Limit = limit },
                new TableResult(await ColumnsAsync(context, resource, columns), [.. rows.Select(reader.Read)]),
                null, null, new(Math.Min(count, CountLimit), count <= CountLimit));
        }
    }

    /// <summary>The first and last day of a period.</summary>
    internal static (DateOnly From, DateOnly To) Days(QuestionPeriod period, DateOnly today)
    {
        if (period.Name is not { } name)
        {
            var (from, to) = (period.From ?? DateOnly.MinValue, period.To ?? DateOnly.MaxValue);
            return period.From is null && period.To is null ? throw KalvatoException.Invalid("The question does not say which days it is about.")
                : from > to ? throw KalvatoException.Invalid("The period ends before it starts.")
                : (from, to);
        }

        var week = today.AddDays(-(((int)today.DayOfWeek + 6) % 7));
        var month = new DateOnly(today.Year, today.Month, 1);
        var quarter = new DateOnly(today.Year, ((today.Month - 1) / 3 * 3) + 1, 1);
        var year = new DateOnly(today.Year, 1, 1);
        return name switch
        {
            PeriodName.Today => (today, today),
            PeriodName.Yesterday => (today.AddDays(-1), today.AddDays(-1)),
            PeriodName.ThisWeek => (week, week.AddDays(6)),
            PeriodName.LastWeek => (week.AddDays(-7), week.AddDays(-1)),
            PeriodName.ThisMonth => (month, month.AddMonths(1).AddDays(-1)),
            PeriodName.LastMonth => (month.AddMonths(-1), month.AddDays(-1)),
            PeriodName.ThisQuarter => (quarter, quarter.AddMonths(3).AddDays(-1)),
            PeriodName.LastQuarter => (quarter.AddMonths(-3), quarter.AddDays(-1)),
            PeriodName.ThisYear => (year, year.AddYears(1).AddDays(-1)),
            PeriodName.LastYear => (year.AddYears(-1), year.AddDays(-1)),
            PeriodName.Last7Days => (today.AddDays(-6), today),
            PeriodName.Last30Days => (today.AddDays(-29), today),
            PeriodName.Last90Days => (today.AddDays(-89), today),
            PeriodName.Last365Days => (today.AddDays(-364), today),
            _ => throw new ArgumentOutOfRangeException(nameof(period)),
        };
    }

    /// <summary>Returns the questions that the user kept, and those that others share.</summary>
    internal async Task<IReadOnlyList<SavedQuestion>> SavedQuestionsAsync(KalvatoContext context, string? dashboard = null) =>
        !KeepsData(context) ? [] : [.. (await Store.RunAsync(context.Services, false, session => session.ListAsync(
            $"select * from kalvato.question where panel = @p0 and (user_id = @p1 or is_shared = {(session.IsSqlServer ? "1" : "true")}) and coalesce(tenant, '') = @p2 order by name",
            row => new SavedQuestion(
                (Guid)row["id"]!, row.Text("name"), JsonSerializer.Deserialize<QuestionRequest>(row.Text("question"), QuestionJson)!, row["dashboard"] as string, (bool)row["is_shared"]!, row.Text("user_id") == context.UserId),
            Panel.Name, context.UserId, context.TenantKey ?? ""), context.CancellationToken)).Where(item => dashboard is null || item.Dashboard == dashboard)];

    /// <summary>Keeps a question. It has to work for the user who keeps it. Whoever opens it later gets an answer with their own rights.</summary>
    internal async Task<SavedQuestion> SaveQuestionAsync(KalvatoContext context, SaveQuestionRequest request)
    {
        RequireUser(context);
        var name = request.Name?.Trim() ?? "";
        if (name.Length is 0 or > 100)
        {
            throw new KalvatoException(FailureReason.Invalid, "Check the marked fields.", new Dictionary<string, string[]> { ["name"] = ["Enter a name of at most 100 characters."] });
        }

        if (request.IsShared && !await CanShareViewsAsync(context))
        {
            throw KalvatoException.Forbidden("You cannot share questions.");
        }

        var dashboard = request.Dashboard is null ? null : (await FindDashboardAsync(context, request.Dashboard)).Name;
        var question = (await AnswerAsync(context, request.Question ?? throw KalvatoException.Invalid("There is no question to keep."))).Question;
        var text = JsonSerializer.Serialize(question, QuestionJson);
        if (text.Length > 8000)
        {
            throw KalvatoException.Invalid("This question is too large to keep.");
        }

        return await Store.RunAsync(context.Services, true, async session =>
        {
            const string Mine = "panel = @p0 and user_id = @p1 and coalesce(tenant, '') = @p2";
            object?[] owner = [Panel.Name, context.UserId, context.TenantKey ?? ""];
            await session.ExecuteAsync($"delete from kalvato.question where {Mine} and name = @p3", [.. owner, name]);
            if (Convert.ToInt32(await session.ScalarAsync($"select count(*) from kalvato.question where {Mine}", owner), CultureInfo.InvariantCulture) >= MaxQuestions)
            {
                throw KalvatoException.Invalid("You keep 100 questions. Remove one first.");
            }

            var saved = new SavedQuestion(Guid.NewGuid(), name, question, dashboard, request.IsShared, true);
            await session.ExecuteAsync(
                "insert into kalvato.question (panel, user_id, tenant, id, name, question, dashboard, is_shared, created_at) values (@p0, @p1, @p2, @p3, @p4, @p5, @p6, @p7, @p8)",
                Panel.Name, context.UserId, context.TenantKey, saved.Id, name, text, dashboard, request.IsShared, UtcNow(context.Services));
            return saved;
        }, context.CancellationToken);
    }

    /// <summary>Removes a question of the user.</summary>
    internal async Task RemoveQuestionAsync(KalvatoContext context, Guid id)
    {
        RequireUser(context);
        if (await Store.RunAsync(context.Services, false, session => session.ExecuteAsync(
            "delete from kalvato.question where id = @p0 and user_id = @p1 and panel = @p2 and coalesce(tenant, '') = @p3", id, context.UserId, Panel.Name, context.TenantKey ?? ""), context.CancellationToken) == 0)
        {
            throw KalvatoException.NotFound("This question does not exist or somebody else made it.");
        }
    }

    internal static readonly JsonSerializerOptions QuestionJson = new(JsonSerializerDefaults.Web)
    {
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false) },
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
        MaxDepth = 32,
    };
}
