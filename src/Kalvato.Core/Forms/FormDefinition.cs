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

    /// <summary>A password or key. The stored value never leaves the server.</summary>
    Password,

    /// <summary>An email address.</summary>
    Email,

    /// <summary>The address of a website.</summary>
    Url,

    /// <summary>A phone number.</summary>
    Phone,

    /// <summary>A number that is picked by dragging.</summary>
    Slider,

    /// <summary>A number of stars.</summary>
    Rating,

    /// <summary>Pick several of a few visible choices.</summary>
    CheckboxList,

    /// <summary>A month of a year.</summary>
    Month,

    /// <summary>Upload several files.</summary>
    Files,

    /// <summary>Upload several pictures.</summary>
    Images,

    /// <summary>A page that is put together from blocks, stored as JSON.</summary>
    Blocks,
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

    /// <summary>The shortest allowed text.</summary>
    public int? MinLength { get; internal set; }

    /// <summary>The distance between two numbers that can be picked.</summary>
    public decimal? Step { get; internal set; }

    /// <summary>The shape of the text: 9 is a digit, a is a letter and * is either.</summary>
    public string? Mask { get; internal set; }

    /// <summary>Texts to choose from while typing. Any other text is fine too.</summary>
    public IReadOnlyList<string> Suggestions { get; internal set; } = [];

    /// <summary>True when a button copies the value.</summary>
    public bool IsCopyable { get; internal set; }

    /// <summary>True when the form opens with the cursor in this field.</summary>
    public bool HasFocus { get; internal set; }

    /// <summary>True when several of the choices can be picked.</summary>
    public bool IsMultiple { get; internal set; }

    /// <summary>The kinds of blocks that can be added.</summary>
    public IReadOnlyList<BlockDefinition> Blocks { get; internal set; } = [];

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

    /// <summary>Turns a password into what is stored.</summary>
    internal Func<string, string>? Protect { get; set; }

    /// <summary>The property of an inner record that keeps the order of a repeater.</summary>
    internal string? OrderPath { get; set; }

    /// <summary>True when the property holds a list of texts.</summary>
    internal bool HoldsTexts => Property is not null && Kind is not (FieldKind.Blocks or FieldKind.KeyValue or FieldKind.Code or FieldKind.Custom)
        && (IsMultiple || Kind is FieldKind.Tags or FieldKind.CheckboxList or FieldKind.Files or FieldKind.Images);

    internal bool HasChoices => Kind is FieldKind.Select or FieldKind.Radio or FieldKind.Buttons or FieldKind.CheckboxList;

    internal bool HoldsMany => Navigation is { Kind: not NavigationKind.Reference };

    internal bool IsUpload => Kind is FieldKind.File or FieldKind.Image or FieldKind.Files or FieldKind.Images;

    /// <summary>True when stored files can be opened through this field.</summary>
    internal bool HoldsFiles => IsUpload || Blocks.Any(block => block.Form.Fields.Exists(item => item.IsUpload));

    /// <summary>The properties that the field writes on its own entity.</summary>
    internal IReadOnlyList<string> Writes => Property is not null ? [Path!.Text] : Navigation is { HoldsForeignKey: true } ? Navigation.LocalKey : [];
}

/// <summary>A kind of block in a <see cref="FieldKind.Blocks"/> field.</summary>
/// <param name="Name">The name that is stored.</param>
/// <param name="Label">The label.</param>
/// <param name="Icon">The name of a Lucide icon.</param>
/// <param name="Form">The fields of the block.</param>
public sealed record BlockDefinition(string Name, [property: Translated] string Label, string? Icon, FormDefinition Form);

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

    /// <summary>Fields that belong together, with a small title and a border.</summary>
    Fieldset,

    /// <summary>A wide part with a narrow part beside it.</summary>
    Split,

    /// <summary>Plain text between the fields.</summary>
    Text,

    /// <summary>A line between two parts.</summary>
    Divider,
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
        Children = [.. Children.Where(child => child.HasContent(fields)).Select(child => child.Only(fields))],
    };

    /// <summary>A part with fields needs one that the user sees. A part without any field, such as a tab with a text, always stays.</summary>
    private bool HasContent(IReadOnlySet<string> fields)
    {
        var names = All.Where(node => node.Field is not null).Select(node => node.Field!).ToList();
        return names.Count > 0 ? names.Any(fields.Contains) : All.Any(node => node.Kind is LayoutKind.Callout or LayoutKind.Text or LayoutKind.Divider);
    }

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
