using Kalvato.Data;
using Kalvato.Languages;
using Kalvato.Resources;

namespace Kalvato.Forms;

/// <summary>The control for a field.</summary>
public enum FieldKind
{
    /// <summary>One line of text.</summary>
    Text,

    /// <summary>Several lines of text.</summary>
    LongText,

    /// <summary>A number.</summary>
    Number,

    /// <summary>An amount of money.</summary>
    Money,

    /// <summary>Pick from a list.</summary>
    Select,

    /// <summary>One checkbox.</summary>
    Checkbox,

    /// <summary>An on-off switch.</summary>
    Toggle,

    /// <summary>Pick one of a few visible choices.</summary>
    Radio,

    /// <summary>Pick one of a few buttons.</summary>
    Buttons,

    /// <summary>A date.</summary>
    Date,

    /// <summary>A date and time.</summary>
    DateTime,

    /// <summary>A time of day.</summary>
    Time,

    /// <summary>Upload a file.</summary>
    File,

    /// <summary>Upload a picture.</summary>
    Image,

    /// <summary>Text with formatting, stored as HTML.</summary>
    RichText,

    /// <summary>Text with Markdown formatting.</summary>
    Markdown,

    /// <summary>A list of short texts.</summary>
    Tags,

    /// <summary>Names with values, stored as JSON.</summary>
    KeyValue,

    /// <summary>A color such as "#7c3aed".</summary>
    Color,

    /// <summary>Code or JSON.</summary>
    Code,

    /// <summary>A list of linked records that is edited inside the form.</summary>
    Repeater,

    /// <summary>Sent with the form but not shown.</summary>
    Hidden,

    /// <summary>A control that a plugin registered in the browser.</summary>
    Custom,
}

/// <summary>What a form does.</summary>
public enum FormMode
{
    /// <summary>Adds a record.</summary>
    Create,

    /// <summary>Changes a record.</summary>
    Edit,
}

/// <summary>One field of a form.</summary>
public sealed class FieldDefinition
{
    /// <summary>The property or link that the field sets.</summary>
    public required string Name { get; init; }

    /// <summary>The label.</summary>
    public required string Label { get; set; }

    /// <summary>The control.</summary>
    public required FieldKind Kind { get; set; }

    /// <summary>The property, unless the field sets a link.</summary>
    public PropertyModel? Property { get; init; }

    /// <summary>The path of the property. It has two parts for a value of an owned type.</summary>
    public DataPath? Path { get; init; }

    /// <summary>The link that the field sets.</summary>
    public NavigationModel? Navigation { get; init; }

    /// <summary>A short explanation below the field.</summary>
    public string? Help { get; internal set; }

    /// <summary>Example text in an empty field.</summary>
    public string? Placeholder { get; internal set; }

    /// <summary>Text before the value.</summary>
    public string? Prefix { get; internal set; }

    /// <summary>Text after the value.</summary>
    public string? Suffix { get; internal set; }

    /// <summary>The currency code of a money field.</summary>
    public string? Currency { get; internal set; }

    /// <summary>Digits after the decimal point.</summary>
    public int? Decimals { get; internal set; }

    /// <summary>The values to pick from.</summary>
    public IReadOnlyList<Choice>? Choices { get; internal set; }

    /// <summary>True when the field must have a value.</summary>
    public bool IsRequired { get; internal set; }

    /// <summary>The longest allowed text.</summary>
    public int? MaxLength { get; internal set; }

    /// <summary>The lowest allowed number.</summary>
    public decimal? Min { get; internal set; }

    /// <summary>The highest allowed number.</summary>
    public decimal? Max { get; internal set; }

    /// <summary>True when no other record may have the same value.</summary>
    public bool IsUnique { get; internal set; }

    /// <summary>True when the field is shown but cannot be changed.</summary>
    public bool IsReadOnly { get; internal set; }

    /// <summary>How many columns of the form the field takes. Zero for the whole width.</summary>
    public int Span { get; internal set; } = 1;

    /// <summary>The language of a code field, for example "json".</summary>
    public string? Language { get; internal set; }

    /// <summary>True when a new linked record can be added from the field.</summary>
    public bool CanCreate { get; internal set; }

    /// <summary>The largest upload in bytes.</summary>
    public long MaxBytes { get; internal set; } = 10 * 1024 * 1024;

    /// <summary>The file extensions that can be uploaded, for example ".pdf".</summary>
    public IReadOnlyList<string> Extensions { get; internal set; } = [];

    /// <summary>The folder for uploads.</summary>
    public string? Folder { get; internal set; }

    /// <summary>The name of a control that a plugin registered in the browser.</summary>
    public string? Component { get; internal set; }

    /// <summary>The form of each record in a repeater.</summary>
    public FormDefinition? Items { get; internal set; }

    /// <summary>The fewest records in a repeater.</summary>
    public int MinItems { get; internal set; }

    /// <summary>The most records in a repeater.</summary>
    public int MaxItems { get; internal set; } = 100;

    /// <summary>Limits the field to creating or editing.</summary>
    public FormMode? Only { get; internal set; }

    internal Func<KalvatoContext, object?>? Default { get; set; }

    internal Func<FormState, bool>? VisibleWhen { get; set; }

    internal Func<FormState, bool>? RequiredWhen { get; set; }

    internal Func<FormState, bool>? ReadOnlyWhen { get; set; }

    internal Func<FormState, IReadOnlyList<Choice>>? ChoicesWhen { get; set; }

    internal Func<FormState, Filter?>? OptionsWhere { get; set; }

    internal Func<FormState, Task>? Changed { get; set; }

    internal List<Func<FormState, Task<string?>>> Checks { get; } = [];

    internal bool HoldsMany => Navigation is { Kind: not NavigationKind.Reference };

    internal bool IsUpload => Kind is FieldKind.File or FieldKind.Image;

    /// <summary>The properties that the field writes on its own entity.</summary>
    internal IReadOnlyList<string> Writes => Property is not null ? [Path!.Text] : Navigation is { HoldsForeignKey: true } ? Navigation.LocalKey : [];
}

/// <summary>What a part of a form or record page is.</summary>
public enum LayoutKind
{
    /// <summary>One field.</summary>
    Field,

    /// <summary>A titled box.</summary>
    Section,

    /// <summary>Parts next to each other.</summary>
    Grid,

    /// <summary>Tabs.</summary>
    Tabs,

    /// <summary>One tab.</summary>
    Tab,

    /// <summary>Steps that are filled in one after another.</summary>
    Steps,

    /// <summary>One step.</summary>
    Step,

    /// <summary>A highlighted message.</summary>
    Callout,
}

/// <summary>One part of a form or record page.</summary>
public sealed class LayoutNode
{
    /// <summary>What it is.</summary>
    public required LayoutKind Kind { get; init; }

    /// <summary>The name of the field or value.</summary>
    public string? Field { get; init; }

    /// <summary>The title.</summary>
    [Translated]
    public string? Title { get; init; }

    /// <summary>A line of explanation, or the text of a callout.</summary>
    [Translated]
    public string? Text { get; init; }

    /// <summary>The name of a Lucide icon.</summary>
    public string? Icon { get; init; }

    /// <summary>The color of a callout.</summary>
    public Tone Tone { get; init; }

    /// <summary>How many columns the parts are placed in.</summary>
    public int Columns { get; internal set; } = 2;

    /// <summary>True when a section starts closed.</summary>
    public bool Collapsed { get; init; }

    /// <summary>The parts inside.</summary>
    public List<LayoutNode> Children { get; init; } = [];

    /// <summary>The same layout without the fields that a user cannot see, and without parts that end up empty.</summary>
    internal LayoutNode Only(IReadOnlySet<string> fields) => new()
    {
        Kind = Kind,
        Field = Field,
        Title = Title,
        Text = Text,
        Icon = Icon,
        Tone = Tone,
        Columns = Columns,
        Collapsed = Collapsed,
        Children = [.. Children.Where(child => child.Kind == LayoutKind.Callout || child.All.Any(node => node.Field is not null && fields.Contains(node.Field))).Select(child => child.Only(fields))],
    };

    internal IEnumerable<LayoutNode> All => Children.SelectMany(child => child.All).Prepend(this);
}

/// <summary>A form.</summary>
public sealed class FormDefinition
{
    internal FormDefinition(EntityModel entity, Type? type)
    {
        Entity = entity;
        Type = type;
    }

    /// <summary>The entity or input class that the form fills in.</summary>
    public EntityModel Entity { get; }

    /// <summary>The fields, in order.</summary>
    public List<FieldDefinition> Fields { get; } = [];

    /// <summary>How the fields are placed.</summary>
    public LayoutNode Layout { get; } = new() { Kind = LayoutKind.Grid };

    /// <summary>The class whose data annotations are checked.</summary>
    internal Type? Type { get; }

    internal FieldDefinition? Find(string name) => Fields.Find(field => field.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    internal FieldDefinition? FindWriter(string property) => Fields.Find(field => field.Writes.Contains(property, StringComparer.OrdinalIgnoreCase));
}
