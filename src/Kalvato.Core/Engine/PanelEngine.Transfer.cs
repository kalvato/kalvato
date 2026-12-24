using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Kalvato.Data;
using Kalvato.Forms;
using Kalvato.Languages;
using Kalvato.Resources;
using Kalvato.Transfer;

namespace Kalvato.Engine;

/// <summary>The kind of file to write.</summary>
public enum ExportFormat
{
    /// <summary>Text with values separated by commas.</summary>
    Csv,

    /// <summary>An Excel workbook.</summary>
    Excel,
}

/// <summary>Which records and columns go into a file.</summary>
public sealed record ExportRequest
{
    /// <summary>The kind of file.</summary>
    public ExportFormat Format { get; init; }

    /// <summary>The search, filters and order of the list.</summary>
    public ListRequest? List { get; init; }

    /// <summary>Only these records.</summary>
    public IReadOnlyList<string>? Keys { get; init; }

    /// <summary>The names of the columns, in order. By default, the columns that a list starts with.</summary>
    public IReadOnlyList<string>? Columns { get; init; }

    /// <summary>The time zone of the user, for example "Africa/Johannesburg".</summary>
    public string? TimeZone { get; init; }
}

/// <summary>A field that a column of a file can fill.</summary>
public sealed record ImportField(string Name, [property: Translated] string Label, bool Required, bool Linked);

/// <summary>What was found in an uploaded file, with a first guess of what goes where.</summary>
public sealed record ImportPlan
{
    /// <summary>The first row.</summary>
    public required IReadOnlyList<string> Headers { get; init; }

    /// <summary>A few rows to look at.</summary>
    public required IReadOnlyList<IReadOnlyList<string>> Sample { get; init; }

    /// <summary>The number of rows after the first one.</summary>
    public required int Rows { get; init; }

    /// <summary>The fields that can be filled.</summary>
    public required IReadOnlyList<ImportField> Fields { get; init; }

    /// <summary>The position of a column in the file, by field name.</summary>
    public required IReadOnlyDictionary<string, int> Mapping { get; init; }

    /// <summary>The fields that can tell whether a record already exists.</summary>
    public required IReadOnlyList<string> MatchBy { get; init; }

    /// <summary>How the dates in the file seem to be written.</summary>
    public required DateOrder Dates { get; init; }
}

/// <summary>How to read an uploaded file.</summary>
public sealed record ImportRequest
{
    /// <summary>The file, as the upload returned it.</summary>
    public string? File { get; init; }

    /// <summary>The position of a column in the file, by field name.</summary>
    public IReadOnlyDictionary<string, int> Mapping { get; init; } = new Dictionary<string, int>();

    /// <summary>The field that tells whether a record already exists. Such a record is changed. Null to only add records.</summary>
    public string? MatchBy { get; init; }

    /// <summary>The order of day, month and year.</summary>
    public DateOrder Dates { get; init; }

    /// <summary>True when a comma comes before the decimals.</summary>
    public bool DecimalComma { get; init; }

    /// <summary>The time zone of the user.</summary>
    public string? TimeZone { get; init; }
}

/// <summary>What an import did.</summary>
public sealed record ImportResult(int Saved, int Failed);

public sealed partial class PanelEngine
{
    /// <summary>The largest file that can be imported.</summary>
    internal const int ImportBytes = 50 * 1024 * 1024;

    /// <summary>The most rows in one import.</summary>
    internal const int ImportRows = 100_000;

    private JobStore? _jobs;

    internal JobStore Jobs => LazyInitializer.EnsureInitialized(ref _jobs, () => new JobStore(Store, Panel.Name));

    /// <summary>Writes the records of a list to a file. Every rule of the list applies.</summary>
    /// <param name="context">Who is asking.</param>
    /// <param name="view">The list.</param>
    /// <param name="request">What to write.</param>
    /// <param name="output">Where to write it.</param>
    /// <param name="progress">Receives the number of finished rows from time to time.</param>
    /// <returns>The number of rows.</returns>
    public async Task<int> ExportAsync(KalvatoContext context, ResourceView view, ExportRequest request, Stream output, Func<int, Task>? progress = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(view);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(output);
        var resource = view.Resource;
        var (query, columns) = await PlanExportAsync(context, view, request);
        var reader = new RecordReader(context, resource, columns, false, [], null);
        query = query with { Select = reader.Paths };
        if (request.Format == ExportFormat.Excel)
        {
            query = query with { Take = ExcelWriter.MaxRows - 1 };
        }

        var zone = Zone(request.TimeZone);
        return await RunAsync(context, resource, false, async session =>
        {
            var count = 0;
            await using ITableWriter writer = request.Format == ExportFormat.Excel ? new ExcelWriter(output, Text.Get(view.Relation?.Label ?? resource.PluralLabel), columns.Count) : new CsvWriter(output);
            writer.Write([.. columns.Select(column => Text.Get(column.Label))]);
            var (waiting, most) = (new List<object?[]>(), reader.Loads ? 100 : 1);

            await foreach (var row in session.StreamAsync(query, context.CancellationToken).WithCancellation(context.CancellationToken))
            {
                waiting.Add(row);
                if (waiting.Count == most)
                {
                    await WriteAsync();
                }
            }

            await WriteAsync();
            return count;

            async Task WriteAsync()
            {
                List<object?[]> ready = [];
                if (reader.Loads && context.Services.GetService(typeof(InScope)) is InScope scopes)
                {
                    // The connection of this scope is busy with the rows, so code that loads more values gets its own.
                    await scopes(async services => ready = await reader.RawAsync(context.In(services, context.CancellationToken), waiting));
                }
                else
                {
                    ready = await reader.RawAsync(context, waiting);
                }

                foreach (var values in ready)
                {
                    for (var index = 0; index < values.Length; index++)
                    {
                        values[index] = Plain(columns[index], values[index], zone);
                    }

                    writer.Write(values);
                    if (++count % 500 == 0 && progress is not null)
                    {
                        await progress(count);
                    }
                }

                waiting.Clear();
            }
        });
    }

    /// <summary>Finds mistakes in a request before the work starts.</summary>
    internal Task CheckExportAsync(KalvatoContext context, ResourceView view, ExportRequest request) => PlanExportAsync(context, view, request);

    private async Task<(EntityQuery Query, IReadOnlyList<ColumnDefinition> Columns)> PlanExportAsync(KalvatoContext context, ResourceView view, ExportRequest request)
    {
        var resource = view.Resource;
        await RequireAsync(context, resource, Ability.Export);
        var visible = await VisibleAsync(context, resource, resource.Table.Columns);
        var columns = request.Columns is null
            ? [.. visible.Where(column => !column.IsHidden)]
            : request.Columns.Select(name => visible.FirstOrDefault(column => column.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                ?? throw KalvatoException.Invalid(Text.Get("There is no column called '{name}'.", ("name", name)))).Distinct().ToList();
        if (columns.Count == 0)
        {
            throw KalvatoException.Invalid("Pick at least one column.");
        }

        var query = await QueryAsync(context, view, (request.List ?? new()) with { GroupBy = null }, visible);
        if (request.Keys is { } keys)
        {
            var found = keys.Take(1001).Select(key => ValueCodec.ReadKey(resource.Entity, key)).OfType<IReadOnlyList<object>>().ToList();
            if (found.Count is 0 or > 1000)
            {
                throw KalvatoException.Invalid("Select between 1 and 1000 records.");
            }

            query = query with { Filter = Filter.All(query.Filter, Filter.Any(found.Select(key => KeyFilter(resource.Entity, key)))) };
        }

        return (query, columns);
    }

    /// <summary>Looks into an uploaded file and guesses which column fills which field.</summary>
    /// <param name="context">Who is asking.</param>
    /// <param name="view">The list that the records are added to.</param>
    /// <param name="content">The file.</param>
    public async Task<ImportPlan> PlanImportAsync(KalvatoContext context, ResourceView view, byte[] content)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(view);
        ArgumentNullException.ThrowIfNull(content);
        var resource = view.Resource;
        await RequireAsync(context, resource, Ability.Import);
        if (content.Contains((byte)0) && content is not ([0xFF, 0xFE, ..] or [0xFE, 0xFF, ..]))
        {
            throw KalvatoException.Invalid("This is not a CSV file. In a spreadsheet, save the sheet as CSV first.");
        }

        using var text = Csv.Open(content);
        using var rows = Csv.Read(text, Csv.Delimiter(content)).GetEnumerator();
        if (!rows.MoveNext())
        {
            throw KalvatoException.Invalid("The file is empty.");
        }

        var headers = rows.Current.Select(name => Csv.Unprotect(name).Trim()).ToList();
        var (sample, count) = (new List<IReadOnlyList<string>>(), 0);
        while (rows.MoveNext())
        {
            if (IsBlank(rows.Current))
            {
                continue;
            }

            if (++count > ImportRows)
            {
                throw KalvatoException.Invalid(Text.Get("The file has more than {count} rows. Split it into smaller files.", ("count", ImportRows)));
            }

            if (sample.Count < 200)
            {
                sample.Add(rows.Current);
            }
        }

        if (count == 0)
        {
            throw KalvatoException.Invalid("The file has a heading but no rows.");
        }

        var fields = await ImportFieldsAsync(context, view);
        var mapping = new Dictionary<string, int>();
        foreach (var field in fields)
        {
            string[] names = [Text.Get(field.Label), field.Label, field.Name, .. field.Navigation is null ? Array.Empty<string>() : field.Navigation.LocalKey];
            var index = names.Select(name => headers.FindIndex(header => Simple(header) == Simple(name) || (field.Navigation is not null && header.StartsWith(field.Name + ".", StringComparison.OrdinalIgnoreCase))))
                .FirstOrDefault(index => index >= 0 && !mapping.ContainsValue(index), -1);
            if (index >= 0)
            {
                mapping[field.Name] = index;
            }
        }

        var dates = fields.Where(field => field.Property is { } property && Defaults.IsDate(property.Type) && mapping.ContainsKey(field.Name))
            .Select(field => CellReader.Guess(sample.Select(row => row.ElementAtOrDefault(mapping[field.Name]) ?? ""))).FirstOrDefault(order => order is not null);
        return new ImportPlan
        {
            Headers = headers,
            Sample = [.. sample.Take(5)],
            Rows = count,
            Fields = [.. fields.Select(field => new ImportField(field.Name, field.Label, field.IsRequired && field.Default is null, field.Navigation is not null))],
            Mapping = mapping,
            MatchBy = Supports(resource, Ability.Update) && await CanAsync(context, resource, Ability.Update) ? [.. fields.Where(IsMatch).Select(field => field.Name)] : [],
            Dates = dates ?? DateOrder.YearFirst,
        };
    }

    /// <summary>
    /// Saves the rows of a file one by one, the same way as the form does. A row with a mistake does not stop the others:
    /// it goes to a second file with an explanation.
    /// </summary>
    /// <param name="context">Who is asking.</param>
    /// <param name="view">The list that the records are added to.</param>
    /// <param name="request">How to read the file.</param>
    /// <param name="content">The file.</param>
    /// <param name="problems">Receives the rows that could not be saved.</param>
    /// <param name="progress">Receives the number of saved and failed rows after each row.</param>
    /// <param name="unexpected">Receives errors that are not the fault of the file.</param>
    public async Task<ImportResult> ImportAsync(
        KalvatoContext context, ResourceView view, ImportRequest request, byte[] content, Stream problems, Func<ImportResult, Task>? progress = null, Action<Exception>? unexpected = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(view);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(problems);
        var resource = view.Resource;
        await RequireAsync(context, resource, Ability.Import);
        var allowed = await ImportFieldsAsync(context, view);
        var fields = request.Mapping.Select(item => (
            Field: allowed.Find(field => field.Name.Equals(item.Key, StringComparison.OrdinalIgnoreCase)) ?? throw KalvatoException.Invalid(Text.Get("The field '{name}' cannot be imported.", ("name", item.Key))),
            Index: item.Value)).ToList();
        if (fields.Count == 0)
        {
            throw KalvatoException.Invalid("Pick a column for at least one field.");
        }

        (FieldDefinition Field, int Index)? match = null;
        if (request.MatchBy is { } name)
        {
            await RequireAsync(context, resource, Ability.Update);
            match = fields.Find(item => item.Field.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (match is not { Field: { } by } || !IsMatch(by))
            {
                throw KalvatoException.Invalid("Pick a column for the field that finds existing records.");
            }
        }

        var cells = new CellReader(request.Dates, request.DecimalComma, Zone(request.TimeZone));
        var links = new Dictionary<(string Field, string Text), (string? Error, string? Key)>();
        using var text = Csv.Open(content);
        using var rows = Csv.Read(text, Csv.Delimiter(content)).GetEnumerator();
        if (!rows.MoveNext())
        {
            throw KalvatoException.Invalid("The file is empty.");
        }

        var width = rows.Current.Count;
        await using var writer = new CsvWriter(problems);
        writer.Write([.. rows.Current, "Problem"]);
        var (saved, failed, surprises) = (0, 0, 0);
        while (rows.MoveNext())
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            var row = rows.Current;
            if (IsBlank(row))
            {
                continue;
            }

            string? problem = null;
            try
            {
                problem = await ImportRowAsync(context, view, fields, match, row, cells, links);
                surprises = 0;
            }
            catch (KalvatoException error)
            {
                problem = error.Errors is null ? Text.Get(error.Message)
                    : string.Join(" ", error.Errors.Select(item => $"{(resource.Form.Find(item.Key)?.Label is { } label ? Text.Get(label) + ": " : "")}{string.Join(" ", item.Value.Select(text => Text.Get(text)))}"));
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                // One bad row can upset the code of the app. When every row does, going on makes no sense.
                unexpected?.Invoke(error);
                problem = "This row could not be saved because of an unexpected error.";
                if (++surprises == 20)
                {
                    throw;
                }
            }

            if (problem is null)
            {
                saved++;
            }
            else
            {
                failed++;
                writer.Write([.. Enumerable.Range(0, width).Select(index => Csv.Unprotect(row.ElementAtOrDefault(index) ?? "")), problem]);
            }

            if (progress is not null)
            {
                await progress(new(saved, failed));
            }
        }

        return new(saved, failed);
    }

    private async Task<string?> ImportRowAsync(
        KalvatoContext context, ResourceView view, IReadOnlyList<(FieldDefinition Field, int Index)> fields, (FieldDefinition Field, int Index)? match,
        IReadOnlyList<string> row, CellReader cells, Dictionary<(string Field, string Text), (string? Error, string? Key)> links)
    {
        var values = new Dictionary<string, JsonElement>();
        var problems = new List<string>();
        foreach (var (field, index) in fields)
        {
            // An empty cell keeps the default of a new record, and the value of an existing one.
            if (row.ElementAtOrDefault(index) is not { } text || string.IsNullOrWhiteSpace(text))
            {
                continue;
            }

            string? error;
            if (field.Navigation is not null)
            {
                text = Csv.Unprotect(text).Trim();
                if (!links.TryGetValue((field.Name, text), out var link))
                {
                    links[(field.Name, text)] = link = await FindLinkAsync(context, view, field, text);
                }

                error = link.Error;
                values[field.Name] = JsonSerializer.SerializeToElement(link.Key);
            }
            else
            {
                (error, values[field.Name]) = cells.Read(field, text);
            }

            if (error is not null)
            {
                problems.Add($"{Text.Get(field.Label)}: {Text.Get(error)}");
            }
        }

        if (problems.Count > 0)
        {
            return string.Join(" ", problems);
        }

        string? key = null;
        if (match is { Field: var by })
        {
            if (!values.TryGetValue(by.Name, out var json))
            {
                return Text.Get("{label}: This value finds the existing record, so it cannot be empty.", ("label", Text.Get(by.Label)));
            }

            if (FieldCodec.Read(by, json, out var value) is { } error)
            {
                return $"{Text.Get(by.Label)}: {Text.Get(error)}";
            }

            var entity = view.Resource.Entity;
            var found = await RunAsync(context, view.Resource, false, session => session.ListAsync(
                new EntityQuery(entity)
                {
                    Select = entity.Key,
                    Filter = Filter.All(Filter.Where(by.Name, FilterOperator.Equal, value), Scope(context, view.Resource)),
                    Via = view.Via,
                    Take = 2,
                },
                context.CancellationToken));
            if (found.Count > 1)
            {
                return Text.Get("{label}: Several records have this value.", ("label", Text.Get(by.Label)));
            }

            key = found.Count == 1 ? ValueCodec.WriteKey(found[0]) : null;
            if (key is not null && by.Property!.IsKey)
            {
                values.Remove(by.Name);
            }
        }

        await SaveAsync(context, view, key, new SaveRequest { Values = values });
        return null;
    }

    /// <summary>Finds a linked record by its name, or by its key.</summary>
    private async Task<(string? Error, string? Key)> FindLinkAsync(KalvatoContext context, ResourceView view, FieldDefinition field, string text)
    {
        var entity = field.Navigation!.Target;
        var target = Panel.Find(entity);
        var title = DataPath.Resolve(entity, target?.TitlePath ?? ResourceDefinition.DefaultTitle(entity));
        var filters = new List<Filter>();
        if (title.Property is not null && await CanSeeAsync(context, entity, title) && ValueCodec.TryRead(text, title.Property, out var name) && name is not null)
        {
            filters.Add(Filter.Where(title.Text, FilterOperator.Equal, name));
        }

        if (ValueCodec.ReadKey(entity, text) is { } key)
        {
            filters.Add(KeyFilter(entity, key));
        }

        foreach (var filter in filters)
        {
            var rows = await RunAsync(context, target ?? view.Resource, false, session => session.ListAsync(
                new EntityQuery(entity) { Select = entity.Key, Filter = Filter.All(filter, ScopeOf(context, entity)), Take = 2 }, context.CancellationToken));
            if (rows.Count > 1)
            {
                return (Text.Get("Several records are called '{text}'. Use the key instead.", ("text", text)), null);
            }

            if (rows.Count == 1)
            {
                return (null, ValueCodec.WriteKey(rows[0]));
            }
        }

        return (Text.Get("There is no '{text}'.", ("text", text)), null);
    }

    /// <summary>The fields that this user can fill from a file.</summary>
    private async Task<List<FieldDefinition>> ImportFieldsAsync(KalvatoContext context, ResourceView view)
    {
        var form = view.Resource.Form;
        var state = NewState(context, form, null);
        var fields = new List<FieldDefinition>();
        foreach (var field in form.Fields.Where(CanImport))
        {
            if (await IsVisibleAsync(view, field, state, always: true) && field.Only != FormMode.Edit && !field.IsReadOnly && (field.ReadOnlyWhen is not null || !await IsLockedAsync(view, field, state)))
            {
                fields.Add(field);
            }
        }

        return fields;
    }

    private static bool CanImport(FieldDefinition field) => !field.HoldsMany && !field.IsUpload && field.Kind is not (FieldKind.Repeater or FieldKind.Blocks or FieldKind.Password) && (field.Navigation is not null || field.Property is not null);

    /// <summary>A resource whose form needs something that a file cannot hold, such as a picture, cannot be imported.</summary>
    private static bool CanImport(ResourceDefinition resource) =>
        !resource.IsSingle && Supports(resource, Ability.Create) && resource.Form.Fields.Exists(CanImport)
        && !resource.Form.Fields.Exists(field => !CanImport(field) && field.Only != FormMode.Edit && field.VisibleWhen is null && (field.IsRequired || field.MinItems > 0));

    private static bool IsMatch(FieldDefinition field) => field is { Path.Navigations.Count: 0, Property: { } property } && (field.IsUnique || property.IsKey);

    private static bool IsBlank(IReadOnlyList<string> row) => row.All(string.IsNullOrWhiteSpace);

    private static string Simple(string name) => string.Concat(name.Where(char.IsLetterOrDigit)).ToUpperInvariant();

    private static TimeZoneInfo Zone(string? name) => name is not null && TimeZoneInfo.TryFindSystemTimeZoneById(name, out var zone) ? zone : TimeZoneInfo.Utc;

    /// <summary>The value as a person would type it into a sheet.</summary>
    private static object? Plain(ColumnDefinition column, object? value, TimeZoneInfo zone) => value switch
    {
        null => null,
        _ when column.Choices is { } choices && ValueCodec.ToJson(value)?.ToString() is { } text => choices.FirstOrDefault(choice => ValueCodec.ToJson(choice.Value)?.ToString() == text)?.Label is { } label ? Text.Get(label) : text,
        DateTime { Kind: DateTimeKind.Utc } utc => TimeZoneInfo.ConvertTimeFromUtc(utc, zone),
        DateTimeOffset moment => TimeZoneInfo.ConvertTime(moment, zone).DateTime,
        string html when column.Kind == DisplayKind.RichText => WebUtility.HtmlDecode(Tag().Replace(Break().Replace(html, "\n"), "")).Trim(),
        string tags when column.Kind is DisplayKind.Tags or DisplayKind.Files or DisplayKind.Images => string.Join(", ", FieldCodec.ReadTags(tags)),
        string or byte[] => value,
        System.Collections.IEnumerable list => string.Join(", ", list.Cast<object?>().Select(item => ValueCodec.ToJson(item)?.ToString())),
        _ => value,
    };

    [GeneratedRegex(@"<br\s*/?>|</(p|li|h[1-6]|blockquote)>", RegexOptions.IgnoreCase)]
    private static partial Regex Break();

    [GeneratedRegex("<[^>]*>")]
    private static partial Regex Tag();
}
