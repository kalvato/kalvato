using System.Linq.Expressions;
using Kalvato.Data;
using Kalvato.Resources;

namespace Kalvato.Forms;

/// <summary>Sets up a form. Fields and layout parts follow each other in the order you write them.</summary>
/// <typeparam name="T">The entity or input class.</typeparam>
public class FormBuilder<T> where T : class
{
    internal FormBuilder(FormDefinition form, LayoutNode parent) => (Form, Parent) = (form, parent);

    internal FormDefinition Form { get; }

    internal LayoutNode Parent { get; }

    /// <summary>Adds a field. The control follows from the type.</summary>
    /// <param name="path">A property, a link to another record, or a many-to-many link.</param>
    public FieldBuilder<T> Field(Expression<Func<T, object?>> path) => Field(DataPath.FromExpression(path));

    /// <summary>Adds a field by name.</summary>
    public FieldBuilder<T> Field(string name)
    {
        if (Form.Find(name) is not null)
        {
            throw new KalvatoConfigurationException($"The form of {Form.Entity.Name} has the field '{name}' twice.");
        }

        return new(Form, Parent, FormDefaults.Add(Form, Parent, name));
    }

    /// <summary>Adds a list of linked records that is edited inside this form.</summary>
    /// <typeparam name="TItem">The linked entity.</typeparam>
    /// <param name="path">A one-to-many link.</param>
    /// <param name="configure">Sets up the form of each linked record.</param>
    /// <param name="orderBy">A whole number that keeps the order. With it, the user can move the records up and down.</param>
    public FieldBuilder<T> Repeater<TItem>(
        Expression<Func<T, IEnumerable<TItem>?>> path, Action<FormBuilder<TItem>> configure, Expression<Func<TItem, object?>>? orderBy = null) where TItem : class
    {
        ArgumentNullException.ThrowIfNull(configure);
        var field = Field(DataPath.FromExpression(path));
        if (field.Definition.Navigation is not { Kind: NavigationKind.Collection } navigation)
        {
            throw new KalvatoConfigurationException($"'{field.Definition.Name}' is not a one-to-many link, so it cannot be a repeater.");
        }

        var items = new FormDefinition(navigation.Target, typeof(TItem));
        items.Layout.Columns = 4;
        configure(new FormBuilder<TItem>(items, items.Layout));
        if (orderBy is not null)
        {
            field.Definition.OrderPath = Order(navigation.Target, DataPath.FromExpression(orderBy));
        }

        (field.Definition.Kind, field.Definition.Items, field.Definition.Span) = (FieldKind.Repeater, items, 0);
        return field;
    }

    /// <summary>Adds two dates that belong together. The second one cannot be before the first.</summary>
    /// <param name="from">The first day or moment.</param>
    /// <param name="to">The last day or moment.</param>
    /// <param name="label">The title above both fields.</param>
    public FormBuilder<T> DateRange(Expression<Func<T, object?>> from, Expression<Func<T, object?>> to, string label)
    {
        var (start, end) = (DataPath.FromExpression(from), DataPath.FromExpression(to));
        return Fieldset(label, set => set
            .Field(from).Label("From")
            .Field(to).Label("To").Check(form => form[start] is IComparable first && form[end] is { } last && first.GetType() == last.GetType() && first.CompareTo(last) > 0
                ? "The end cannot be before the start." : null));
    }

    /// <summary>Puts a thin border and a small title around fields that belong together.</summary>
    /// <param name="title">The title.</param>
    /// <param name="configure">Adds the fields.</param>
    /// <param name="columns">How many columns the fields are placed in.</param>
    public FormBuilder<T> Fieldset(string title, Action<FormBuilder<T>> configure, int columns = 2) =>
        Add(new() { Kind = LayoutKind.Fieldset, Title = title, Columns = columns }, configure);

    /// <summary>Places a narrow part beside a wide one. On a small screen, the narrow part comes last.</summary>
    /// <param name="main">Adds the fields of the wide part.</param>
    /// <param name="side">Adds the fields of the narrow part.</param>
    public FormBuilder<T> Split(Action<FormBuilder<T>> main, Action<FormBuilder<T>> side)
    {
        ArgumentNullException.ThrowIfNull(main);
        ArgumentNullException.ThrowIfNull(side);
        return Add(new() { Kind = LayoutKind.Split }, split => split.Grid(2, main).Grid(1, side));
    }

    /// <summary>Shows plain text between the fields.</summary>
    public FormBuilder<T> Text(string text) => Add(new() { Kind = LayoutKind.Text, Text = text }, null);

    /// <summary>Draws a line between two parts.</summary>
    public FormBuilder<T> Divider() => Add(new() { Kind = LayoutKind.Divider }, null);

    /// <summary>Groups fields in a titled box.</summary>
    /// <param name="title">The title.</param>
    /// <param name="configure">Adds the fields.</param>
    /// <param name="text">A line of explanation.</param>
    /// <param name="icon">The name of a Lucide icon.</param>
    /// <param name="columns">How many columns the fields are placed in.</param>
    /// <param name="collapsed">True to start closed.</param>
    public FormBuilder<T> Section(string title, Action<FormBuilder<T>> configure, string? text = null, string? icon = null, int columns = 2, bool collapsed = false) =>
        Add(new() { Kind = LayoutKind.Section, Title = title, Text = text, Icon = icon, Columns = columns, Collapsed = collapsed }, configure);

    /// <summary>Places fields next to each other.</summary>
    public FormBuilder<T> Grid(int columns, Action<FormBuilder<T>> configure) => Add(new() { Kind = LayoutKind.Grid, Columns = columns }, configure);

    /// <summary>Splits the form into tabs.</summary>
    public FormBuilder<T> Tabs(Action<PartsBuilder<T>> configure) => AddParts(LayoutKind.Tabs, configure);

    /// <summary>Splits the form into steps that are filled in one after another.</summary>
    public FormBuilder<T> Steps(Action<PartsBuilder<T>> configure) => AddParts(LayoutKind.Steps, configure);

    /// <summary>Shows a highlighted message.</summary>
    public FormBuilder<T> Callout(string text, Tone tone = Tone.Info, string? title = null, string? icon = null) =>
        Add(new() { Kind = LayoutKind.Callout, Text = text, Title = title, Tone = tone, Icon = icon }, null);

    /// <summary>Sets how many columns the fields are placed in.</summary>
    public FormBuilder<T> Columns(int columns)
    {
        Parent.Columns = Math.Clamp(columns, 1, 4);
        return this;
    }

    private static string Order(EntityModel entity, string name) =>
        entity.FindProperty(name) is { IsReadOnly: false } property && Defaults.IsWholeNumber(property.Type) ? property.Name
            : throw new KalvatoConfigurationException($"The order of a list is kept in a whole number, and '{name}' of {entity.Name} is not one.");

    private FormBuilder<T> AddParts(LayoutKind kind, Action<PartsBuilder<T>> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        var node = new LayoutNode { Kind = kind };
        Parent.Children.Add(node);
        configure(new PartsBuilder<T>(Form, node));
        return new(Form, Parent);
    }

    private FormBuilder<T> Add(LayoutNode node, Action<FormBuilder<T>>? configure)
    {
        Parent.Children.Add(node);
        configure?.Invoke(new FormBuilder<T>(Form, node));
        return new(Form, Parent);
    }
}

/// <summary>Adds tabs or steps.</summary>
/// <typeparam name="T">The entity or input class.</typeparam>
public sealed class PartsBuilder<T> where T : class
{
    private readonly FormDefinition _form;
    private readonly LayoutNode _node;

    internal PartsBuilder(FormDefinition form, LayoutNode node) => (_form, _node) = (form, node);

    /// <summary>Adds a tab or step.</summary>
    /// <param name="title">The title.</param>
    /// <param name="configure">Adds the fields.</param>
    /// <param name="icon">The name of a Lucide icon.</param>
    /// <param name="columns">How many columns the fields are placed in.</param>
    public PartsBuilder<T> Add(string title, Action<FormBuilder<T>> configure, string? icon = null, int columns = 2)
    {
        ArgumentNullException.ThrowIfNull(configure);
        var part = new LayoutNode { Kind = _node.Kind == LayoutKind.Tabs ? LayoutKind.Tab : LayoutKind.Step, Title = title, Icon = icon, Columns = columns };
        _node.Children.Add(part);
        configure(new FormBuilder<T>(_form, part));
        return this;
    }
}

/// <summary>Adds the kinds of blocks that a page can be put together from.</summary>
public sealed class BlocksBuilder
{
    internal List<BlockDefinition> Blocks { get; } = [];

    /// <summary>Adds a kind of block.</summary>
    /// <typeparam name="TBlock">A class with the values of the block.</typeparam>
    /// <param name="label">The label.</param>
    /// <param name="icon">The name of a Lucide icon.</param>
    /// <param name="configure">Sets up the fields. Leave out to use every property of the class.</param>
    public BlocksBuilder Add<TBlock>(string label, string? icon = null, Action<FormBuilder<TBlock>>? configure = null) where TBlock : class
    {
        var form = new FormDefinition(FormDefaults.Describe(typeof(TBlock)), typeof(TBlock));
        configure?.Invoke(new FormBuilder<TBlock>(form, form.Layout));
        if (form.Fields.Count == 0)
        {
            FormDefaults.Fill(form);
        }

        if (form.Fields.Find(field => field.Kind is FieldKind.Password or FieldKind.Blocks) is { } wrong)
        {
            throw new KalvatoConfigurationException($"A block cannot hold a password or other blocks, so '{wrong.Name}' does not fit in '{label}'.");
        }

        var name = Names.Slug(label);
        if (Blocks.Exists(block => block.Name == name))
        {
            throw new KalvatoConfigurationException($"There are two blocks called '{label}'.");
        }

        Blocks.Add(new(name, label, icon, form));
        return this;
    }
}

/// <summary>Sets up one field. The next field or option can follow directly.</summary>
/// <typeparam name="T">The entity or input class.</typeparam>
public sealed class FieldBuilder<T> : FormBuilder<T> where T : class
{
    internal FieldBuilder(FormDefinition form, LayoutNode parent, FieldDefinition field)
        : base(form, parent) => Definition = field;

    internal FieldDefinition Definition { get; }

    /// <summary>Sets the label.</summary>
    public FieldBuilder<T> Label(string label) => Set(field => field.Label = label);

    /// <summary>Shows a short explanation below the field.</summary>
    public FieldBuilder<T> Help(string text) => Set(field => field.Help = text);

    /// <summary>Shows example text in the empty field.</summary>
    public FieldBuilder<T> Placeholder(string text) => Set(field => field.Placeholder = text);

    /// <summary>Shows text before the value.</summary>
    public FieldBuilder<T> Prefix(string text) => Set(field => field.Prefix = text);

    /// <summary>Shows text after the value.</summary>
    public FieldBuilder<T> Suffix(string text) => Set(field => field.Suffix = text);

    /// <summary>Makes the field as wide as the form.</summary>
    public FieldBuilder<T> FullWidth() => Span(0);

    /// <summary>Sets how many columns the field takes. Zero is the whole width.</summary>
    public FieldBuilder<T> Span(int columns) => Set(field => field.Span = columns);

    /// <summary>Requires a value. This is already so when the property cannot be empty.</summary>
    public FieldBuilder<T> Required(bool required = true) => Set(field => field.IsRequired = required);

    /// <summary>Requires a value when the condition is true.</summary>
    public FieldBuilder<T> RequiredWhen(Func<FormState<T>, bool> condition) => Set(field => field.RequiredWhen = state => condition(new(state)));

    /// <summary>Shows the field only when the condition is true.</summary>
    /// <example><c>.Field(o => o.PaidAt).VisibleWhen(form => form.Get(o => o.Status) == OrderStatus.Paid)</c></example>
    public FieldBuilder<T> VisibleWhen(Func<FormState<T>, bool> condition) => Set(field => field.VisibleWhen = state => condition(new(state)));

    /// <summary>Shows the field without letting anyone change it.</summary>
    public FieldBuilder<T> ReadOnly() => Set(field => field.IsReadOnly = true);

    /// <summary>Locks the field when the condition is true.</summary>
    public FieldBuilder<T> ReadOnlyWhen(Func<FormState<T>, bool> condition) => Set(field => field.ReadOnlyWhen = state => condition(new(state)));

    /// <summary>Uses the field only when adding a record.</summary>
    public FieldBuilder<T> OnlyOnCreate() => Set(field => field.Only = FormMode.Create);

    /// <summary>Uses the field only when changing a record.</summary>
    public FieldBuilder<T> OnlyOnEdit() => Set(field => field.Only = FormMode.Edit);

    /// <summary>Sets the value of a new record.</summary>
    public FieldBuilder<T> Default(object? value) => Set(field => field.Default = _ => value);

    /// <summary>Sets the value of a new record.</summary>
    public FieldBuilder<T> Default(Func<KalvatoContext, object?> value) => Set(field => field.Default = value);

    /// <summary>Runs when the user changes the field. The code can set other fields.</summary>
    /// <example><c>.Field(p => p.Name).OnChange(form => form.Set(p => p.Slug, Slug(form.Get(p => p.Name))))</c></example>
    public FieldBuilder<T> OnChange(Action<FormState<T>> change) => OnChange(state =>
    {
        change(state);
        return Task.CompletedTask;
    });

    /// <summary>Runs when the user changes the field. The code can set other fields.</summary>
    public FieldBuilder<T> OnChange(Func<FormState<T>, Task> change) => Set(field => field.Changed = state => change(new(state)));

    /// <summary>Checks the value when the form is saved. Return a message, or null when the value is fine.</summary>
    public FieldBuilder<T> Check(Func<FormState<T>, string?> check) => Check(state => Task.FromResult(check(state)));

    /// <summary>Checks the value when the form is saved. Return a message, or null when the value is fine.</summary>
    public FieldBuilder<T> Check(Func<FormState<T>, Task<string?>> check) => Set(field => field.Checks.Add(state => check(new(state))));

    /// <summary>Refuses a value that another record already has.</summary>
    public FieldBuilder<T> Unique() => Set(field => field.IsUnique = true);

    /// <summary>Sets the lowest and highest number.</summary>
    public FieldBuilder<T> Range(decimal? min, decimal? max) => Set(field => (field.Min, field.Max) = (min, max));

    /// <summary>Sets the longest text.</summary>
    public FieldBuilder<T> MaxLength(int length) => Set(field => field.MaxLength = length);

    /// <summary>Sets the shortest text.</summary>
    public FieldBuilder<T> MinLength(int length) => Set(field => field.MinLength = length);

    /// <summary>Sets the distance between two numbers, for example 0.5.</summary>
    public FieldBuilder<T> Step(decimal step) => Set(field => field.Step = step > 0 ? step : throw new ArgumentOutOfRangeException(nameof(step)));

    /// <summary>Gives the text a fixed shape while the user types.</summary>
    /// <param name="mask">9 is a digit, a is a letter and * is either. Everything else is filled in by itself, for example "(999) 999-9999".</param>
    public FieldBuilder<T> Mask(string mask) => Set(field => field.Mask = mask);

    /// <summary>Offers texts while the user types. Any other text is fine too.</summary>
    public FieldBuilder<T> Suggestions(params string[] texts) => Set(field => field.Suggestions = texts);

    /// <summary>Adds a button that copies the value.</summary>
    public FieldBuilder<T> Copyable() => Set(field => field.IsCopyable = true);

    /// <summary>Opens the form with the cursor in this field.</summary>
    public FieldBuilder<T> Focus() => Set(field => field.HasFocus = true);

    /// <summary>Lets the user pick several of the choices. The property holds a list of texts, or one text with commas or JSON.</summary>
    public FieldBuilder<T> Multiple() => Set(field => field.IsMultiple = true);

    /// <summary>
    /// A password or key. The stored value is never sent to the browser, and an empty field keeps it. Give a function that turns the text into what is stored.
    /// </summary>
    /// <param name="protect">Makes the stored text, for example a hash.</param>
    /// <example><c>.Field(u => u.PasswordHash).Label("Password").Password(text => hasher.Hash(text))</c></example>
    public FieldBuilder<T> Password(Func<string, string> protect)
    {
        ArgumentNullException.ThrowIfNull(protect);
        Definition.Protect = protect;
        return Kind(FieldKind.Password);
    }

    /// <summary>An email address.</summary>
    public FieldBuilder<T> Email() => Kind(FieldKind.Email);

    /// <summary>The address of a website.</summary>
    public FieldBuilder<T> Url() => Kind(FieldKind.Url);

    /// <summary>A phone number.</summary>
    public FieldBuilder<T> Phone() => Kind(FieldKind.Phone);

    /// <summary>A number that is picked by dragging.</summary>
    public FieldBuilder<T> Slider(decimal min = 0, decimal max = 100, decimal step = 1)
    {
        Range(min, max).Step(step);
        return Kind(FieldKind.Slider);
    }

    /// <summary>A number of stars.</summary>
    public FieldBuilder<T> Rating(int max = 5)
    {
        Range(Definition.IsRequired ? 1 : 0, Math.Clamp(max, 2, 10));
        return Kind(FieldKind.Rating);
    }

    /// <summary>A month of a year. A date gets the first day, and a text looks like "2026-12".</summary>
    public FieldBuilder<T> Month() => Kind(FieldKind.Month);

    /// <summary>Several choices that are all visible, for a many-to-many link or a list of texts.</summary>
    public FieldBuilder<T> CheckboxList(params Choice[] choices)
    {
        Definition.Choices = choices.Length > 0 ? choices : Definition.Choices;
        return Kind(FieldKind.CheckboxList, 0);
    }

    /// <summary>Uploads several files, in the order the user wants. The property holds a list of names, or one text.</summary>
    /// <param name="maxMegabytes">The largest size of one file.</param>
    /// <param name="folder">The folder in the file store.</param>
    /// <param name="extensions">The allowed extensions, for example ".pdf".</param>
    public FieldBuilder<T> Files(int maxMegabytes = 10, string? folder = null, params string[] extensions) => Upload(FieldKind.Files, maxMegabytes, folder, extensions).FullWidth();

    /// <summary>Uploads several pictures, in the order the user wants. The property holds a list of names, or one text.</summary>
    /// <param name="maxMegabytes">The largest size of one picture.</param>
    /// <param name="folder">The folder in the file store.</param>
    public FieldBuilder<T> Images(int maxMegabytes = 5, string? folder = null) => Upload(FieldKind.Images, maxMegabytes, folder, []).FullWidth();

    /// <summary>A page that is put together from blocks, such as text, pictures and quotes. The property holds JSON.</summary>
    /// <example><c>.Field(p => p.Page).Blocks(b => b.Add&lt;Quote>("Quote", "quote").Add&lt;Photo>("Photo", "image", f => f.Field(p => p.File).Image()))</c></example>
    public FieldBuilder<T> Blocks(Action<BlocksBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        var blocks = new BlocksBuilder();
        configure(blocks);
        Definition.Blocks = blocks.Blocks;
        return Kind(FieldKind.Blocks, 0);
    }

    /// <summary>Several lines of text.</summary>
    public FieldBuilder<T> LongText() => Kind(FieldKind.LongText, 0);

    /// <summary>Text with formatting, stored as HTML. The server removes anything unsafe.</summary>
    public FieldBuilder<T> RichText() => Kind(FieldKind.RichText, 0);

    /// <summary>Text with Markdown formatting and a preview.</summary>
    public FieldBuilder<T> Markdown() => Kind(FieldKind.Markdown, 0);

    /// <summary>Code with highlighting.</summary>
    /// <param name="language">"json", "html", "css", "javascript", "sql" or "xml".</param>
    public FieldBuilder<T> Code(string language = "json")
    {
        Definition.Language = language;
        return Kind(FieldKind.Code, 0);
    }

    /// <summary>A color picker.</summary>
    public FieldBuilder<T> Color() => Kind(FieldKind.Color);

    /// <summary>A list of short texts.</summary>
    public FieldBuilder<T> Tags() => Kind(FieldKind.Tags);

    /// <summary>Names with values, stored as a JSON object.</summary>
    public FieldBuilder<T> KeyValue() => Kind(FieldKind.KeyValue, 0);

    /// <summary>An amount of money.</summary>
    /// <param name="currency">A three-letter currency code, for example "USD".</param>
    public FieldBuilder<T> Money(string currency)
    {
        Definition.Currency = currency;
        Definition.Decimals ??= 2;
        return Kind(FieldKind.Money);
    }

    /// <summary>A checkbox.</summary>
    public FieldBuilder<T> Checkbox() => Kind(FieldKind.Checkbox);

    /// <summary>An on-off switch.</summary>
    public FieldBuilder<T> Toggle() => Kind(FieldKind.Toggle);

    /// <summary>All choices are visible at once.</summary>
    public FieldBuilder<T> Radio() => Kind(FieldKind.Radio);

    /// <summary>All choices are visible as buttons.</summary>
    public FieldBuilder<T> Buttons() => Kind(FieldKind.Buttons);

    /// <summary>Only the date.</summary>
    public FieldBuilder<T> Date() => Kind(FieldKind.Date);

    /// <summary>Sends the value with the form without showing it.</summary>
    public FieldBuilder<T> Hidden() => Kind(FieldKind.Hidden);

    /// <summary>A list to pick from.</summary>
    /// <param name="canCreate">True to let the user add a linked record without leaving the form.</param>
    public FieldBuilder<T> Select(bool canCreate = false)
    {
        Definition.CanCreate = canCreate;
        return Kind(FieldKind.Select);
    }

    /// <summary>A list to pick from, with your own choices.</summary>
    public FieldBuilder<T> Select(params Choice[] choices)
    {
        Definition.Choices = choices;
        return Kind(FieldKind.Select);
    }

    /// <summary>A list to pick from. The choices depend on the rest of the form.</summary>
    public FieldBuilder<T> Select(Func<FormState<T>, IReadOnlyList<Choice>> choices)
    {
        Definition.ChoicesWhen = state => choices(new(state));
        return Kind(FieldKind.Select);
    }

    /// <summary>Limits which linked records can be picked. The condition can depend on the rest of the form.</summary>
    /// <typeparam name="TTarget">The linked entity.</typeparam>
    /// <example><c>.Field(o => o.Address).Options&lt;Address>(form => a => a.CustomerId == form.Get(o => o.CustomerId))</c></example>
    public FieldBuilder<T> Options<TTarget>(Func<FormState<T>, Expression<Func<TTarget, bool>>> condition) where TTarget : class =>
        Set(field => field.OptionsWhere = state => Filter.From(condition(new(state))));

    /// <summary>Uploads a file. The property stores its name.</summary>
    /// <param name="maxMegabytes">The largest size.</param>
    /// <param name="folder">The folder in the file store.</param>
    /// <param name="extensions">The allowed extensions, for example ".pdf". Leave out for common documents and pictures.</param>
    public FieldBuilder<T> File(int maxMegabytes = 10, string? folder = null, params string[] extensions) => Upload(FieldKind.File, maxMegabytes, folder, extensions);

    /// <summary>Uploads a picture. The property stores its name.</summary>
    /// <param name="maxMegabytes">The largest size.</param>
    /// <param name="folder">The folder in the file store.</param>
    public FieldBuilder<T> Image(int maxMegabytes = 5, string? folder = null) => Upload(FieldKind.Image, maxMegabytes, folder, []);

    /// <summary>Uses a control that a plugin registered in the browser.</summary>
    public FieldBuilder<T> Custom(string component)
    {
        Definition.Component = component;
        return Kind(FieldKind.Custom);
    }

    /// <summary>Sets how many records, files, choices or blocks the field can hold.</summary>
    public FieldBuilder<T> Items(int min = 0, int max = 100) => Set(field => (field.MinItems, field.MaxItems) = (min, max));

    private FieldBuilder<T> Upload(FieldKind kind, int maxMegabytes, string? folder, string[] extensions)
    {
        Definition.MaxBytes = maxMegabytes * 1024L * 1024L;
        Definition.Folder = folder;
        Definition.Extensions = [.. extensions.Select(extension => "." + extension.TrimStart('.').ToLowerInvariant())];
        return Kind(kind);
    }

    private FieldBuilder<T> Kind(FieldKind kind, int? span = null) => Set(field => (field.Kind, field.Span) = (kind, span ?? field.Span));

    private FieldBuilder<T> Set(Action<FieldDefinition> change)
    {
        change(Definition);
        return this;
    }
}
