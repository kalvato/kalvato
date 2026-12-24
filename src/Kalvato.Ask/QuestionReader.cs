using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using Kalvato.AspNetCore;
using Kalvato.Data;
using Kalvato.Engine;
using Kalvato.Languages;
using Kalvato.Resources;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Kalvato.Ask;

/// <summary>
/// Turns words into a question that the engine can check. The model gets the names of resources and fields that this user may see. It answers with
/// a description, never with SQL, and it does not see the answer.
/// </summary>
internal sealed class QuestionReader(IOptions<KalvatoAskOptions> options, ILogger<QuestionReader> logger) : IQuestionReader, IDisposable
{
    internal const int MaxLength = 500;

    private const string Rules =
        """
        You translate a question about business data into one JSON object. You never answer the question yourself, and you never see the data.
        Use only the resources and field paths from the catalog, spelled exactly as they are there. If the catalog cannot answer the question, or if it asks to change something, set "problem" to one short sentence in the language of the question and leave the rest empty. Do not guess.

        How to fill the object:
        - resource: the records that are counted, added up or listed.
        - show: "table" for a list of records, "number" for one total, "bar" to compare values or steps in time, "line" for a development over time, "pie" for shares of a whole. When the question says "by" something, or "per" something, use a chart. When it names no form and asks which records or asks for a list, use "table".
        - match and conditions: "all" when every condition holds, "any" when one is enough. values holds the values as text, also numbers and true or false. For choices, use the value and not the label. Several allowed values: operator "in". No value for "isNull" and "isNotNull". For names of people, places and things that somebody typed, use "contains", unless the catalog lists the value. "Without" or "not yet" something that is a date usually means "isNull".
        - "over" and "more than" are "greater", "at least" is "greaterOrEqual", "under" and "less than" are "less", "at most" is "lessOrEqual".
        - period: only when the question names a time. path is the date that fits best. Use name for a time that moves with the calendar, or from and to (as 2026-01-31, first and last day) for fixed dates. Never put the same time into conditions as well.
        - measure: "count" for how many records, or "sum", "average", "min", "max" of the number in of. For a table it is "count".
        - groupBy: for a chart, the field that it is split by. For a development over time, the date, with unit "day", "month" or "year" when the question says so.
        - splitBy: a second field for the colors of a chart, only when the question names two.
        - sort: for a table, when the question asks for the newest, highest, lowest and so on.
        - limit: a number that the question gives, as in "top 5".
        Unused values are null, and unused lists are empty.
        """;

    private static readonly JsonElement Schema = JsonDocument.Parse(
        """
        {
          "type": "object",
          "additionalProperties": false,
          "required": ["problem", "resource", "show", "match", "conditions", "period", "measure", "of", "groupBy", "unit", "splitBy", "sort", "limit"],
          "properties": {
            "problem": { "type": ["string", "null"] },
            "resource": { "type": ["string", "null"] },
            "show": { "type": "string", "enum": ["table", "number", "bar", "line", "pie"] },
            "match": { "type": "string", "enum": ["all", "any"] },
            "conditions": {
              "type": "array",
              "items": {
                "type": "object",
                "additionalProperties": false,
                "required": ["path", "operator", "values"],
                "properties": {
                  "path": { "type": "string" },
                  "operator": { "type": "string", "enum": ["equal", "notEqual", "less", "lessOrEqual", "greater", "greaterOrEqual", "contains", "startsWith", "endsWith", "in", "isNull", "isNotNull"] },
                  "values": { "type": "array", "items": { "type": "string" } }
                }
              }
            },
            "period": {
              "anyOf": [
                { "type": "null" },
                {
                  "type": "object",
                  "additionalProperties": false,
                  "required": ["path", "name", "from", "to"],
                  "properties": {
                    "path": { "type": "string" },
                    "name": { "anyOf": [{ "type": "null" }, { "type": "string", "enum": ["today", "yesterday", "thisWeek", "lastWeek", "thisMonth", "lastMonth", "thisQuarter", "lastQuarter", "thisYear", "lastYear", "last7Days", "last30Days", "last90Days", "last365Days"] }] },
                    "from": { "type": ["string", "null"] },
                    "to": { "type": ["string", "null"] }
                  }
                }
              ]
            },
            "measure": { "type": "string", "enum": ["count", "sum", "average", "min", "max"] },
            "of": { "type": ["string", "null"] },
            "groupBy": { "type": ["string", "null"] },
            "unit": { "anyOf": [{ "type": "null" }, { "type": "string", "enum": ["day", "month", "year"] }] },
            "splitBy": { "type": ["string", "null"] },
            "sort": {
              "type": "array",
              "items": { "type": "object", "additionalProperties": false, "required": ["path", "descending"], "properties": { "path": { "type": "string" }, "descending": { "type": "boolean" } } }
            },
            "limit": { "type": ["integer", "null"] }
          }
        }
        """).RootElement;

    private static readonly JsonSerializerOptions Json = new(PanelEngine.QuestionJson)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly PartitionedRateLimiter<string> _limiter = PartitionedRateLimiter.Create<string, string>(user => RateLimitPartition.GetSlidingWindowLimiter(user, _ => new()
    {
        PermitLimit = Math.Max(1, options.Value.QuestionsPerHour),
        Window = TimeSpan.FromHours(1),
        SegmentsPerWindow = 12,
        QueueLimit = 0,
    }));

    public IReadOnlyList<string> Examples => [.. options.Value.Examples];

    public bool HasModel(IServiceProvider services) => options.Value.Client(services) is not null;

    public async Task<QuestionRequest> ReadAsync(PanelEngine engine, KalvatoContext context, string? text)
    {
        text = text?.Trim() ?? "";
        if (text.Length is 0 or > MaxLength)
        {
            throw KalvatoException.Invalid(Text.Get("Ask a question of at most {count} characters.", ("count", MaxLength)));
        }

        var client = options.Value.Client(context.Services) ?? throw KalvatoException.NotFound("This panel has no language model. Build your question by hand.");
        using var permit = _limiter.AttemptAcquire(context.UserId ?? "");
        if (!permit.IsAcquired)
        {
            throw KalvatoException.Invalid("You have asked many questions in a short time. Wait a while, or build your question by hand.");
        }

        using var timer = CancellationTokenSource.CreateLinkedTokenSource(context.CancellationToken);
        timer.CancelAfter(options.Value.Timeout);
        var catalog = await CatalogAsync(engine, PanelEngine.ForQuestion(context, timer.Token));
        ChatMessage[] messages = [new(ChatRole.System, Instructions(context, catalog)), new(ChatRole.User, text)];
        string reply;
        try
        {
            reply = (await client.GetResponseAsync(messages, new() { ResponseFormat = ChatResponseFormat.ForJsonSchema(Schema, "question") }, timer.Token)).Text;
        }
        catch (Exception error) when (!context.CancellationToken.IsCancellationRequested)
        {
            // The reason can hold addresses and keys, so it is only for the log.
            logger.LogError(error, "The language model did not answer.");
            throw KalvatoException.Invalid("The language model did not answer. Try again later, or build your question by hand.");
        }

        return Read(reply, catalog);
    }

    public void Dispose() => _limiter.Dispose();

    /// <summary>Everything that the user may ask about, and nothing else.</summary>
    internal static async Task<IReadOnlyList<CatalogResource>> CatalogAsync(PanelEngine engine, KalvatoContext context)
    {
        var catalog = new List<CatalogResource>();
        foreach (var resource in await engine.QuestionResourcesAsync(context))
        {
            var fields = new List<CatalogField>();
            foreach (var field in await engine.QuestionFieldsAsync(context, resource))
            {
                fields.Add(new(field.Name, Text.Get(field.Label), PanelEngine.TypeName(field.Path!.Type), field.Choices?.ToDictionary(choice => choice.Value.ToString()!, choice => Text.Get(choice.Label)),
                    await SharesAsync(engine, context, resource, field.Path) ? await engine.SharedValuesAsync(context, resource, field.Name) : null));
            }

            catalog.Add(new(resource.Name, Text.Get(resource.PluralLabel), fields));
        }

        return catalog;
    }

    /// <summary>Reads the reply of the model. Anything unexpected in it is an error.</summary>
    internal static QuestionRequest Read(string reply, IReadOnlyList<CatalogResource> catalog)
    {
        Reply? read;
        try
        {
            read = JsonSerializer.Deserialize<Reply>(Plain(reply), Json);
        }
        catch (JsonException)
        {
            read = null;
        }

        if (read is null)
        {
            throw KalvatoException.Invalid("The language model gave an answer that cannot be used. Ask in other words, or build your question by hand.");
        }

        if (!string.IsNullOrWhiteSpace(read.Problem))
        {
            throw KalvatoException.Invalid(read.Problem.Length > 300 ? read.Problem[..300] : read.Problem);
        }

        var resource = catalog.FirstOrDefault(item => item.Name.Equals(read.Resource, StringComparison.OrdinalIgnoreCase));
        return new()
        {
            Resource = read.Resource,
            Show = read.Show,
            Where = read.Conditions is not { Count: > 0 } conditions ? null : new() { Any = read.Match == Match.Any, Items = [.. conditions.Select(Condition)] },
            Period = read.Period,
            Measure = read.Measure,
            Of = Empty(read.Of),
            GroupBy = Empty(read.GroupBy),
            Unit = read.Unit,
            SplitBy = Empty(read.SplitBy),
            Sort = read.Sort is { Count: > 0 } ? read.Sort : null,
            Limit = read.Limit,
        };

        ConditionRequest Condition(ReplyCondition condition)
        {
            var isYesNo = resource?.Fields.FirstOrDefault(field => field.Path.Equals(condition.Path, StringComparison.OrdinalIgnoreCase))?.Type == "boolean";
            var values = (condition.Values ?? []).Select(value => JsonSerializer.SerializeToElement(isYesNo && bool.TryParse(value, out var flag) ? flag : (object)value)).ToList();
            return new()
            {
                Path = condition.Path,
                Operator = condition.Operator,
                Value = condition.Operator is FilterOperator.IsNull or FilterOperator.IsNotNull ? null : condition.Operator != FilterOperator.In && values.Count == 1 ? values[0] : JsonSerializer.SerializeToElement(values),
            };
        }

        static string? Empty(string? text) => string.IsNullOrWhiteSpace(text) ? null : text;
    }

    private string Instructions(KalvatoContext context, IReadOnlyList<CatalogResource> catalog)
    {
        var today = (context.Services.GetService(typeof(TimeProvider)) as TimeProvider ?? TimeProvider.System).GetUtcNow();
        return $"""
            {Rules}
            Today is {today.ToString("dddd, yyyy-MM-dd", CultureInfo.InvariantCulture)}.{(string.IsNullOrWhiteSpace(options.Value.Instructions) ? "" : "\nAbout this business: " + options.Value.Instructions)}

            The catalog:
            {JsonSerializer.Serialize(catalog, Json)}
            """;
    }

    /// <summary>A linked value is shared when the resource it belongs to shares it.</summary>
    private static async Task<bool> SharesAsync(PanelEngine engine, KalvatoContext context, ResourceDefinition resource, DataPath path)
    {
        if (path.Property is null || path.Type != typeof(string))
        {
            return false;
        }

        var owner = path.Navigations.Count == 0 ? resource : engine.Panel.Find(path.Owner(resource.Entity));
        return (resource.SharedValues.Contains(path.Text) || owner?.SharedValues.Contains(path.Property.Name) == true)
            && await engine.CanSeeAsync(context, resource.Entity, path);
    }

    /// <summary>Some models put the object into a code block, although they are asked not to.</summary>
    private static string Plain(string reply)
    {
        var text = reply.Trim();
        return text.StartsWith("```", StringComparison.Ordinal) && text.EndsWith("```", StringComparison.Ordinal) && text.IndexOf('\n', StringComparison.Ordinal) is > 0 and var start && text.Length > start + 3
            ? text[start..^3] : text;
    }

    private enum Match
    {
        All,
        Any,
    }

    private sealed record ReplyCondition(string Path, FilterOperator Operator, IReadOnlyList<string>? Values);

    private sealed record Reply(
        string? Problem, string? Resource, AnswerKind Show, Match Match, IReadOnlyList<ReplyCondition>? Conditions, QuestionPeriod? Period, AggregateFunction Measure,
        string? Of, string? GroupBy, DateUnit? Unit, string? SplitBy, IReadOnlyList<Sort>? Sort, int? Limit);
}

/// <summary>A resource as the model sees it.</summary>
internal sealed record CatalogResource(string Name, string Label, IReadOnlyList<CatalogField> Fields);

/// <summary>A field as the model sees it.</summary>
internal sealed record CatalogField(string Path, string Label, string Type, IReadOnlyDictionary<string, string>? Choices, IReadOnlyList<string>? Values);
