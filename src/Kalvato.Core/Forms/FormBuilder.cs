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
    public FieldBuilder<T> Repeater<TItem>(Expression<Func<T, IEnumerable<TItem>?>> path, Action<FormBuilder<TItem>> configure) where TItem : class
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
        (field.Definition.Kind, field.Definition.Items, field.Definition.Span) = (FieldKind.Repeater, items, 0);
        return field;
    }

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

    /// <summary>Sets how many records a repeater can hold.</summary>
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
