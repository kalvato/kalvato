using Kalvato.Actions;
using Kalvato.Data;
using Kalvato.Forms;
using Kalvato.Languages;

namespace Kalvato.Resources;

/// <summary>What a user can do with a resource.</summary>
public enum Ability
{
    /// <summary>See the list and open records.</summary>
    View,

    /// <summary>Add records.</summary>
    Create,

    /// <summary>Change records.</summary>
    Update,

    /// <summary>Delete records. With soft delete, the record can be restored.</summary>
    Delete,

    /// <summary>Restore deleted records and earlier versions.</summary>
    Restore,

    /// <summary>Permanently delete soft-deleted records.</summary>
    ForceDelete,

    /// <summary>Download records as a file.</summary>
    Export,

    /// <summary>Upload records from a file.</summary>
    Import,

    /// <summary>See who changed a record, and when.</summary>
    History,

    /// <summary>Read what others wrote about a record, and write yourself.</summary>
    Comment,
}

/// <summary>Color names that work in light and dark mode.</summary>
public enum Tone
{
    /// <summary>No meaning.</summary>
    Neutral,

    /// <summary>The brand color.</summary>
    Primary,

    /// <summary>Good.</summary>
    Success,

    /// <summary>Needs attention.</summary>
    Warning,

    /// <summary>Bad.</summary>
    Danger,

    /// <summary>For information.</summary>
    Info,
}

/// <summary>Sets the label, color and icon of an enum value.</summary>
[AttributeUsage(AttributeTargets.Field)]
public sealed class ChoiceAttribute : Attribute
{
    /// <summary>The text to show. By default it comes from the name.</summary>
    public string? Label { get; set; }

    /// <summary>The color.</summary>
    public Tone Tone { get; set; }

    /// <summary>The name of a Lucide icon, for example "truck".</summary>
    public string? Icon { get; set; }
}

/// <summary>A value to pick, with its label.</summary>
/// <param name="Value">The value, ready for JSON.</param>
/// <param name="Label">The text to show.</param>
/// <param name="Tone">The color.</param>
/// <param name="Icon">The name of a Lucide icon.</param>
public sealed record Choice(object Value, [property: Translated] string Label, Tone Tone = Tone.Neutral, string? Icon = null)
{
    /// <summary>Returns the values of an enum type.</summary>
    public static IReadOnlyList<Choice> FromEnum(Type type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return [.. type.GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static).Select(field =>
        {
            var attribute = field.GetCustomAttributes(typeof(ChoiceAttribute), false).OfType<ChoiceAttribute>().FirstOrDefault();
            var display = field.GetCustomAttributes(typeof(System.ComponentModel.DataAnnotations.DisplayAttribute), false)
                .OfType<System.ComponentModel.DataAnnotations.DisplayAttribute>().FirstOrDefault();
            return new Choice(field.Name, attribute?.Label ?? display?.GetName() ?? Names.Label(field.Name), attribute?.Tone ?? Tone.Neutral, attribute?.Icon);
        })];
    }

    internal static IReadOnlyList<Choice>? For(PropertyModel property) =>
        property.Type.IsEnum ? FromEnum(property.Type)
        : property.EnumValues is { } values ? [.. values.Select(value => new Choice(value, Names.Label(value)))]
        : null;
}

/// <summary>A rule that depends on who is asking.</summary>
public delegate ValueTask<bool> AccessRule(KalvatoContext context);

/// <summary>A condition on records that depends on who is asking.</summary>
public delegate Filter? RecordRule(KalvatoContext context);

internal delegate Task ChangeHook(FormState state, IDataSession session, string? key);

/// <summary>Code that writes the records of a custom SELECT statement.</summary>
internal sealed record WriteHandlers(Func<FormState, IDataSession, string?, Task<object>>? Create, ChangeHook? Update, ChangeHook? Delete);

/// <summary>A resource after setup: one entity with its pages and rules.</summary>
public sealed class ResourceDefinition
{
    internal ResourceDefinition(EntityModel entity, IDataProvider provider, string name, Type? type = null)
    {
        Entity = entity;
        Provider = provider;
        Name = name;
        Label = Names.Label(entity.Name);
        PluralLabel = Names.Plural(Label);
        TitlePath = DefaultTitle(entity);
        Form = new(entity, type == typeof(Row) ? null : type ?? entity.ClrType);
    }

    /// <summary>The name used in addresses, for example "orders".</summary>
    public string Name { get; internal set; }

    /// <summary>The entity behind the resource.</summary>
    public EntityModel Entity { get; }

    /// <summary>The label of one record.</summary>
    public string Label { get; internal set; }

    /// <summary>The label of the list.</summary>
    public string PluralLabel { get; internal set; }

    /// <summary>The name of a Lucide icon.</summary>
    public string? Icon { get; internal set; }

    /// <summary>The group in the menu.</summary>
    public string? Group { get; internal set; }

    /// <summary>The position in the menu. Lower comes first.</summary>
    public int Order { get; internal set; }

    /// <summary>False when the resource is not in the menu.</summary>
    public bool InMenu { get; internal set; } = true;

    /// <summary>False when the search for the whole panel leaves the resource out.</summary>
    public bool InSearch { get; internal set; } = true;

    /// <summary>The path of the value that names a record.</summary>
    public string TitlePath { get; internal set; }

    /// <summary>The list page.</summary>
    public TableDefinition Table { get; } = new();

    /// <summary>Lists of linked records on the page of a record.</summary>
    public List<RelationDefinition> Relations { get; } = [];

    /// <summary>The values on the page of a record.</summary>
    public List<ColumnDefinition> Entries { get; } = [];

    /// <summary>How the values on the page of a record are placed.</summary>
    public LayoutNode ViewLayout { get; } = new() { Kind = LayoutKind.Grid, Columns = 3 };

    /// <summary>The form for adding and changing records.</summary>
    public FormDefinition Form { get; }

    /// <summary>The buttons that run C# code.</summary>
    public List<ActionDefinition> Actions { get; } = [];

    /// <summary>True when the form opens beside the list.</summary>
    public bool EditInPanel { get; internal set; }

    /// <summary>True when the table holds one record.</summary>
    public bool IsSingle { get; internal set; }

    /// <summary>True when a record can be copied.</summary>
    public bool CanDuplicate { get; internal set; }

    /// <summary>The date or flag that marks a deleted record.</summary>
    public PropertyModel? SoftDelete { get; internal set; }

    /// <summary>The set of pages that this one belongs to. The set has one entry in the menu.</summary>
    public string? PageGroup { get; internal set; }

    /// <summary>True when changes to the records are recorded.</summary>
    public bool KeepsHistory { get; internal set; } = true;

    /// <summary>True when people can write comments on a record.</summary>
    public bool KeepsComments { get; internal set; }

    /// <summary>Paths whose values are left out of the history.</summary>
    internal HashSet<string> HiddenHistory { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>False when questions cannot be about the resource.</summary>
    public bool InQuestions { get; internal set; } = true;

    /// <summary>The paths whose values a language model may see.</summary>
    internal List<string> SharedValues { get; } = [];

    /// <summary>False when agents cannot see the resource.</summary>
    public bool InAgents { get; internal set; } = true;

    /// <summary>What agents may do besides reading. Nothing by default.</summary>
    internal HashSet<Ability> AgentAbilities { get; } = [];

    internal (RecordRule Condition, Tone Tone)? Badge { get; set; }

    internal IDataProvider Provider { get; }

    internal Dictionary<string, List<AccessRule>> EditRestrictions { get; } = new(StringComparer.OrdinalIgnoreCase);

    internal List<Func<object, KalvatoContext, Task<IDictionary<string, string[]>?>>> Validators { get; } = [];

    internal List<ChangeHook> BeforeSave { get; } = [];

    internal List<ChangeHook> AfterSave { get; } = [];

    internal List<ChangeHook> BeforeDelete { get; } = [];

    internal WriteHandlers? Writer { get; set; }

    /// <summary>For a list on another page: the resource whose rules also apply.</summary>
    internal ResourceDefinition? Primary { get; init; }

    internal List<(Ability? Ability, AccessRule Rule)> Rules { get; } = [];

    internal List<(Ability Ability, RecordRule Rule)> RecordRules { get; } = [];

    internal List<RecordRule> Scopes { get; } = [];

    internal Dictionary<string, List<AccessRule>> Restrictions { get; } = new(StringComparer.OrdinalIgnoreCase);

    internal static string DefaultTitle(EntityModel entity)
    {
        string[] names = ["Name", "Title", "FullName", "DisplayName", "Label", "Number", "Code", "Subject", "Email", "UserName", "Reference", "Sku", "Slug"];
        var texts = entity.Properties.Where(p => p.Type == typeof(string) && p.EnumValues is null && !p.ReadAsText && p.ColumnType != "objectId").ToList();
        return names.Select(name => texts.Find(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase))).FirstOrDefault(p => p is not null)?.Name
            ?? texts.Find(p => names.Any(name => p.Name.EndsWith(name, StringComparison.OrdinalIgnoreCase)))?.Name
            ?? texts.Find(p => p.MaxLength is null or <= 200)?.Name
            ?? entity.Key.FirstOrDefault()
            ?? (entity.Properties.FirstOrDefault(p => !p.ReadAsText) ?? entity.Properties[0]).Name;
    }
}

/// <summary>The list page of a resource.</summary>
public sealed class TableDefinition
{
    /// <summary>The columns, in order.</summary>
    public List<ColumnDefinition> Columns { get; } = [];

    /// <summary>The filters, in order.</summary>
    public List<FilterDefinition> Filters { get; } = [];

    /// <summary>The paths a user can group by.</summary>
    public List<string> Groups { get; } = [];

    /// <summary>The order when the user has not picked one.</summary>
    public List<Sort> DefaultSort { get; } = [];

    /// <summary>Rows on a page.</summary>
    public int PageSize { get; internal set; } = 25;

    /// <summary>Text for an empty list.</summary>
    public string? EmptyText { get; internal set; }

    /// <summary>The tabs above the list, in order.</summary>
    public List<TabDefinition> Tabs { get; } = [];

    /// <summary>The other ways to look at the list.</summary>
    public List<ListViewDefinition> Views { get; } = [];

    /// <summary>The way that opens first.</summary>
    public ListViewKind FirstView { get; internal set; }

    /// <summary>The number that keeps the order of the records, when the user can change it.</summary>
    public string? OrderPath { get; internal set; }

    internal Func<RecordData, Tone?>? RowTone { get; set; }

    internal IReadOnlyList<string> RowNeeds { get; set; } = [];
}

/// <summary>How a value is shown.</summary>
public enum DisplayKind
{
    /// <summary>Plain text.</summary>
    Text,

    /// <summary>A number.</summary>
    Number,

    /// <summary>An amount of money.</summary>
    Money,

    /// <summary>A date.</summary>
    Date,

    /// <summary>A date and time.</summary>
    DateTime,

    /// <summary>A time of day.</summary>
    Time,

    /// <summary>Yes or no.</summary>
    Boolean,

    /// <summary>A colored label.</summary>
    Badge,

    /// <summary>An icon.</summary>
    Icon,

    /// <summary>A picture.</summary>
    Image,

    /// <summary>A color sample.</summary>
    Color,

    /// <summary>A link to another address.</summary>
    Link,

    /// <summary>Structured data.</summary>
    Json,

    /// <summary>Formatted text, stored as HTML.</summary>
    RichText,

    /// <summary>Formatted text, stored as Markdown.</summary>
    Markdown,

    /// <summary>A list of short texts.</summary>
    Tags,

    /// <summary>Names with values.</summary>
    KeyValue,

    /// <summary>An uploaded file.</summary>
    File,

    /// <summary>A display that a plugin registered in the browser.</summary>
    Custom,

    /// <summary>A number as a bar.</summary>
    Progress,

    /// <summary>A number as stars.</summary>
    Rating,

    /// <summary>A small round picture, or the first letters of the record's name.</summary>
    Avatar,

    /// <summary>Several pictures.</summary>
    Images,

    /// <summary>Several uploaded files.</summary>
    Files,

    /// <summary>A month and a year.</summary>
    Month,

    /// <summary>A page that is put together from blocks.</summary>
    Blocks,
}

/// <summary>One column of a list.</summary>
public sealed class ColumnDefinition
{
    internal ColumnDefinition(string name, DataPath? path)
    {
        Name = name;
        Path = path;
    }

    /// <summary>The path, or the chosen name of a computed column.</summary>
    public string Name { get; }

    /// <summary>The path of the value. Null for a computed column.</summary>
    public DataPath? Path { get; }

    /// <summary>The heading.</summary>
    public string Label { get; internal set; } = "";

    /// <summary>How the value is shown.</summary>
    public DisplayKind Kind { get; internal set; }

    /// <summary>True when the user can sort by this column.</summary>
    public bool IsSortable { get; internal set; }

    /// <summary>True when the search box looks in this column.</summary>
    public bool IsSearchable { get; internal set; }

    /// <summary>True when the search only finds texts that start with the search text.</summary>
    public bool SearchesStart { get; internal set; }

    /// <summary>True when the column starts hidden and the user can turn it on.</summary>
    public bool IsHidden { get; internal set; }

    /// <summary>The currency code of a money column.</summary>
    public string? Currency { get; internal set; }

    /// <summary>Digits after the decimal point.</summary>
    public int? Decimals { get; internal set; }

    /// <summary>The path of a second, smaller line of text.</summary>
    public string? DescriptionPath { get; internal set; }

    /// <summary>The values with their labels and colors.</summary>
    public IReadOnlyList<Choice>? Choices { get; internal set; }

    /// <summary>The totals under the column.</summary>
    public List<AggregateFunction> Totals { get; } = [];

    /// <summary>True when the value can be changed in the list.</summary>
    public bool IsEditable { get; internal set; }

    /// <summary>The name of a display that a plugin registered in the browser.</summary>
    public string? Component { get; internal set; }

    /// <summary>The number that fills a progress bar or a row of stars.</summary>
    public decimal? Max { get; internal set; }

    /// <summary>True when a date is shown as the time that has passed.</summary>
    public bool IsRelative { get; internal set; }

    /// <summary>True when a button copies the value.</summary>
    public bool IsCopyable { get; internal set; }

    /// <summary>True when a long text is shown completely.</summary>
    public bool IsWrapped { get; internal set; }

    /// <summary>True when the value stands out.</summary>
    public bool IsStrong { get; internal set; }

    /// <summary>Text before the value.</summary>
    public string? Prefix { get; internal set; }

    /// <summary>Text after the value.</summary>
    public string? Suffix { get; internal set; }

    /// <summary>A shared heading above this column and its neighbors.</summary>
    public string? Heading { get; internal set; }

    /// <summary>True when the link of the value starts a call.</summary>
    internal bool IsPhone { get; set; }

    /// <summary>The kinds of blocks in the value.</summary>
    internal IReadOnlyList<Forms.BlockDefinition> Blocks { get; set; } = [];

    internal Func<RecordData, object?>? Compute { get; init; }

    /// <summary>Fills the column for all rows of a page at once.</summary>
    internal Func<KalvatoContext, IReadOnlyList<RecordData>, Task<IReadOnlyList<object?>>>? Load { get; init; }

    internal IReadOnlyList<string> Needs { get; init; } = [];

    internal Func<RecordData, string?>? Link { get; set; }

    internal IReadOnlyList<string> LinkNeeds { get; set; } = [];

    /// <summary>The same column for a user who may not see the second line.</summary>
    internal ColumnDefinition WithoutDescription()
    {
        var copy = (ColumnDefinition)MemberwiseClone();
        copy.DescriptionPath = null;
        return copy;
    }
}

/// <summary>What kind of filter control is shown.</summary>
public enum FilterKind
{
    /// <summary>Pick one or more values.</summary>
    Select,

    /// <summary>Yes, no or any.</summary>
    Boolean,

    /// <summary>From one date to another.</summary>
    DateRange,

    /// <summary>From one number to another.</summary>
    NumberRange,

    /// <summary>Contains text.</summary>
    Text,

    /// <summary>On or off, with a condition written in C#.</summary>
    Toggle,
}

/// <summary>One filter of a list.</summary>
public sealed class FilterDefinition
{
    /// <summary>The name used in addresses.</summary>
    public required string Name { get; init; }

    /// <summary>The label.</summary>
    public required string Label { get; set; }

    /// <summary>The control.</summary>
    public required FilterKind Kind { get; init; }

    /// <summary>The path of the value.</summary>
    public DataPath? Path { get; init; }

    /// <summary>The link, for a filter on another entity.</summary>
    public NavigationModel? Navigation { get; init; }

    /// <summary>The values to pick from.</summary>
    public IReadOnlyList<Choice>? Choices { get; init; }

    internal RecordRule? Condition { get; init; }
}

/// <summary>The values of one record, read by path.</summary>
/// <param name="values">The values by path.</param>
public sealed class RecordData(IReadOnlyDictionary<string, object?> values)
{
    /// <summary>The values by path.</summary>
    public IReadOnlyDictionary<string, object?> Values { get; } = values;

    /// <summary>Returns the value at a path.</summary>
    public object? this[string path] => Values.TryGetValue(path, out var value)
        ? value
        : throw new KalvatoConfigurationException($"The value '{path}' was not loaded. Add it to the list of paths that this code needs.");

    /// <summary>Returns the value at a path as a type.</summary>
    /// <typeparam name="T">The type of the value.</typeparam>
    public T? Get<T>(string path) => this[path] is T value ? value : default;
}
