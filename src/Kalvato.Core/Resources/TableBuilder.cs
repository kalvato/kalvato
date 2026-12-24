using System.Linq.Expressions;
using Kalvato.Data;

namespace Kalvato.Resources;

/// <summary>Members shared by everything inside a table, so that calls can follow each other.</summary>
/// <typeparam name="T">The entity.</typeparam>
public class TableBuilder<T> where T : class
{
    internal TableBuilder(ResourceDefinition resource) => Resource = resource;

    internal ResourceDefinition Resource { get; }

    /// <summary>Adds a column. The way it is shown follows from the type.</summary>
    public ColumnBuilder<T> Column(Expression<Func<T, object?>> path) => Column(DataPath.FromExpression(path));

    /// <summary>Adds a column by path.</summary>
    public ColumnBuilder<T> Column(string path)
    {
        var column = Defaults.Column(Resource, DataPath.Resolve(Resource.Entity, path));
        Resource.Table.Columns.Add(column);
        return new(Resource, column);
    }

    /// <summary>Adds a column that is calculated in C# from other values.</summary>
    /// <param name="name">A short name, also used for the heading.</param>
    /// <param name="compute">Calculates the value.</param>
    /// <param name="needs">The values that the calculation reads.</param>
    public ColumnBuilder<T> Computed(string name, Func<RecordData, object?> compute, params Expression<Func<T, object?>>[] needs)
    {
        var column = new ColumnDefinition(name, null)
        {
            Label = Names.Label(name),
            Compute = compute,
            Needs = [.. needs.Select(need => DataPath.Resolve(Resource.Entity, DataPath.FromExpression(need)).Text)],
        };
        Resource.Table.Columns.Add(column);
        return new(Resource, column);
    }

    /// <summary>
    /// Adds a column that your own code fills for all rows of a page at once, for example from another service. The database cannot sort or search it.
    /// </summary>
    /// <param name="name">A unique name for the column.</param>
    /// <param name="load">Receives the rows, and returns one value for each of them in the same order.</param>
    /// <param name="needs">The properties the code reads.</param>
    public ColumnBuilder<T> Loaded(
        string name, Func<KalvatoContext, IReadOnlyList<RecordData>, Task<IReadOnlyList<object?>>> load, params Expression<Func<T, object?>>[] needs)
    {
        ArgumentNullException.ThrowIfNull(load);
        var column = new ColumnDefinition(name, null)
        {
            Label = Names.Label(name),
            Compute = _ => null,
            Load = load,
            Needs = [.. needs.Select(need => DataPath.Resolve(Resource.Entity, DataPath.FromExpression(need)).Text)],
        };
        Resource.Table.Columns.Add(column);
        return new(Resource, column);
    }

    /// <summary>Adds a filter. The control follows from the type.</summary>
    public TableBuilder<T> Filter(Expression<Func<T, object?>> path, string? label = null) => Filter(DataPath.FromExpression(path), label);

    /// <summary>Adds a filter by path.</summary>
    public TableBuilder<T> Filter(string path, string? label = null)
    {
        var filter = Defaults.Filter(Resource.Entity, path);
        filter.Label = label ?? filter.Label;
        Resource.Table.Filters.Add(filter);
        return this;
    }

    /// <summary>Adds an on-off filter with your own condition.</summary>
    /// <param name="label">The label.</param>
    /// <param name="condition">The condition when the filter is on.</param>
    public TableBuilder<T> Filter(string label, Func<KalvatoContext, Expression<Func<T, bool>>> condition)
    {
        Resource.Table.Filters.Add(new FilterDefinition
        {
            Name = Names.Slug(label),
            Label = label,
            Kind = FilterKind.Toggle,
            Condition = context => Data.Filter.From(condition(context)),
        });
        return this;
    }

    /// <summary>Lets the user group the list by a value.</summary>
    public TableBuilder<T> GroupBy(Expression<Func<T, object?>> path)
    {
        Resource.Table.Groups.Add(DataPath.Resolve(Resource.Entity, DataPath.FromExpression(path)).Text);
        return this;
    }

    /// <summary>Sets the order when the user has not picked one.</summary>
    public TableBuilder<T> DefaultSort(Expression<Func<T, object?>> path, bool descending = false) =>
        DefaultSort(DataPath.FromExpression(path), descending);

    /// <summary>Sets the order when the user has not picked one.</summary>
    public TableBuilder<T> DefaultSort(string path, bool descending = false)
    {
        Resource.Table.DefaultSort.Add(new(DataPath.Resolve(Resource.Entity, path).Text, descending));
        return this;
    }

    /// <summary>Sets how many rows a page has.</summary>
    public TableBuilder<T> PageSize(int rows)
    {
        Resource.Table.PageSize = Math.Clamp(rows, 1, 200);
        return this;
    }

    /// <summary>Gives a row a color, for example for an order that is late.</summary>
    /// <param name="tone">Returns the color, or null for none.</param>
    /// <param name="needs">The values that the code reads.</param>
    public TableBuilder<T> RowTone(Func<RecordData, Tone?> tone, params Expression<Func<T, object?>>[] needs)
    {
        Resource.Table.RowTone = tone;
        Resource.Table.RowNeeds = [.. needs.Select(need => DataPath.Resolve(Resource.Entity, DataPath.FromExpression(need)).Text)];
        return this;
    }

    /// <summary>Adds a tab above the list that shows a part of the records, with their number.</summary>
    /// <param name="label">The label.</param>
    /// <param name="condition">Which records it shows. Leave it out for a tab with all of them.</param>
    /// <param name="icon">The name of a Lucide icon.</param>
    /// <param name="tone">The color of the number.</param>
    public TableBuilder<T> Tab(string label, Func<KalvatoContext, Expression<Func<T, bool>>>? condition = null, string? icon = null, Tone tone = Tone.Neutral)
    {
        var name = Names.Slug(label);
        if (Resource.Table.Tabs.Exists(tab => tab.Name == name))
        {
            throw new KalvatoConfigurationException($"The list of {Resource.Entity.Name} has the tab '{label}' twice.");
        }

        Resource.Table.Tabs.Add(new TabDefinition
        {
            Name = name,
            Label = label,
            Icon = icon,
            Tone = tone,
            Condition = condition is null ? null : context => Data.Filter.From(condition(context)),
        });
        return this;
    }

    /// <summary>Lets the user see the records as cards. An image or avatar column becomes the picture of the card.</summary>
    public TableBuilder<T> Cards(bool first = false) => View(new(ListViewKind.Cards), first);

    /// <summary>Lets the user see the records on a board, with a column for every choice. A card can be dragged when the form has the value.</summary>
    /// <param name="path">A value with choices, such as a status.</param>
    /// <param name="first">True to open the list this way.</param>
    public TableBuilder<T> Board(Expression<Func<T, object?>> path, bool first = false)
    {
        var resolved = DataPath.Resolve(Resource.Entity, DataPath.FromExpression(path));
        var choices = Resource.Table.Columns.Find(column => column.Path?.Text == resolved.Text)?.Choices ?? Defaults.Column(Resource, resolved).Choices;
        return choices is { Count: > 0 } && resolved.Navigations.Count == 0
            ? View(new(ListViewKind.Board, resolved.Text) { Choices = choices }, first)
            : throw new KalvatoConfigurationException($"A board needs a value with choices, and '{resolved.Text}' of {Resource.Entity.Name} has none. Use an enum, or give the column a Badge with choices before the board.");
    }

    /// <summary>Lets the user see the records in a calendar.</summary>
    /// <param name="start">The day, or the first day.</param>
    /// <param name="end">The last day, for records that take longer.</param>
    /// <param name="first">True to open the list this way.</param>
    public TableBuilder<T> Calendar(Expression<Func<T, object?>> start, Expression<Func<T, object?>>? end = null, bool first = false)
    {
        return View(new(ListViewKind.Calendar, Day(start), end is null ? null : Day(end)), first);

        string Day(Expression<Func<T, object?>> path)
        {
            var resolved = DataPath.Resolve(Resource.Entity, DataPath.FromExpression(path));
            return Defaults.IsDate(resolved.Type) && resolved.Navigations.Count == 0
                ? resolved.Text : throw new KalvatoConfigurationException($"A calendar needs a date, and '{resolved.Text}' of {Resource.Entity.Name} is not one.");
        }
    }

    /// <summary>Lets the user see the records below the record they belong to.</summary>
    /// <param name="parent">The link to the record above, such as c => c.Parent.</param>
    /// <param name="first">True to open the list this way.</param>
    public TableBuilder<T> Tree(Expression<Func<T, object?>> parent, bool first = false)
    {
        var name = DataPath.FromExpression(parent);
        return Resource.Entity.FindNavigation(name) is { HoldsForeignKey: true, LocalKey.Count: 1 } navigation
            && navigation.Target == Resource.Entity && navigation.TargetKey.SequenceEqual(Resource.Entity.Key)
            ? View(new(ListViewKind.Tree, navigation.LocalKey[0]) { Parent = navigation }, first)
            : throw new KalvatoConfigurationException($"A tree needs a link from {Resource.Entity.Name} to itself, and '{name}' is not one.");
    }

    /// <summary>Lets the user drag the records into an order.</summary>
    /// <param name="position">A whole number that keeps the order. The list is sorted by it unless the user picks another order.</param>
    public TableBuilder<T> Reorder(Expression<Func<T, object?>> position)
    {
        var path = DataPath.Resolve(Resource.Entity, DataPath.FromExpression(position));
        if (path.Navigations.Count > 0 || path.Property is not { IsReadOnly: false } || !Defaults.IsWholeNumber(path.Type))
        {
            throw new KalvatoConfigurationException($"The order of a list is kept in a whole number, and '{path.Text}' of {Resource.Entity.Name} is not one.");
        }

        Resource.Table.OrderPath = path.Text;
        Resource.Table.DefaultSort.Clear();
        Resource.Table.DefaultSort.Add(new(path.Text));
        return this;
    }

    private TableBuilder<T> View(ListViewDefinition view, bool first)
    {
        Resource.Table.Views.RemoveAll(item => item.Kind == view.Kind);
        Resource.Table.Views.Add(view);
        Resource.Table.FirstView = first ? view.Kind : Resource.Table.FirstView;
        return this;
    }

    /// <summary>Sets the text for an empty list.</summary>
    public TableBuilder<T> Empty(string text)
    {
        Resource.Table.EmptyText = text;
        return this;
    }
}

/// <summary>Sets up one column. The next column, filter or option can follow directly.</summary>
/// <typeparam name="T">The entity.</typeparam>
public sealed class ColumnBuilder<T> : TableBuilder<T> where T : class
{
    private readonly ColumnDefinition _column;

    internal ColumnBuilder(ResourceDefinition resource, ColumnDefinition column)
        : base(resource) => _column = column;

    /// <summary>Sets the heading.</summary>
    public ColumnBuilder<T> Label(string label) => Set(column => column.Label = label);

    /// <summary>Lets the user sort by this column.</summary>
    public ColumnBuilder<T> Sortable() => Stored("sorted", column => column.IsSortable = true);

    /// <summary>Makes the search box look in this column.</summary>
    /// <param name="fromStart">
    /// Finds only texts that start with the search text. Use it on very large tables, for example for an order number: the database can then use
    /// an index, while a search inside of texts reads every row.
    /// </param>
    public ColumnBuilder<T> Searchable(bool fromStart = false)
    {
        if (_column.Path?.Property is not { } property || (property.Type != typeof(string) && !Defaults.IsWholeNumber(property.Type)))
        {
            throw new KalvatoConfigurationException($"Only text and whole numbers can be searched, not '{_column.Name}'.");
        }

        return Set(column => (column.IsSearchable, column.SearchesStart) = (true, fromStart && property.Type == typeof(string)));
    }

    /// <summary>Starts hidden. The user can turn the column on.</summary>
    public ColumnBuilder<T> Hidden() => Set(column => column.IsHidden = true);

    /// <summary>Shows a number with this many digits after the decimal point.</summary>
    public ColumnBuilder<T> Number(int decimals = 0) => Set(column => (column.Kind, column.Decimals) = (DisplayKind.Number, decimals));

    /// <summary>Shows an amount of money.</summary>
    /// <param name="currency">A three-letter currency code, for example "USD".</param>
    public ColumnBuilder<T> Money(string currency) => Set(column => (column.Kind, column.Currency) = (DisplayKind.Money, currency));

    /// <summary>Shows a number as a bar.</summary>
    /// <param name="max">The number that fills the bar.</param>
    public ColumnBuilder<T> Progress(decimal max = 100) => Set(column => (column.Kind, column.Max) = (DisplayKind.Progress, max > 0 ? max : throw new ArgumentOutOfRangeException(nameof(max))));

    /// <summary>Shows a number as stars.</summary>
    /// <param name="max">The most stars.</param>
    public ColumnBuilder<T> Rating(int max = 5) => Set(column => (column.Kind, column.Max) = (DisplayKind.Rating, Math.Clamp(max, 2, 10)));

    /// <summary>Shows a small round picture. Without a picture, it shows the first letters of the record's name.</summary>
    public ColumnBuilder<T> Avatar() => Set(column => column.Kind = DisplayKind.Avatar);

    /// <summary>Shows several pictures. The value holds their names.</summary>
    public ColumnBuilder<T> Images() => Set(column => column.Kind = DisplayKind.Images);

    /// <summary>Links to several uploaded files.</summary>
    public ColumnBuilder<T> Files() => Set(column => column.Kind = DisplayKind.Files);

    /// <summary>Shows a month and a year.</summary>
    public ColumnBuilder<T> Month() => Set(column => column.Kind = DisplayKind.Month);

    /// <summary>Shows how long ago a moment was, for example "3 hours ago". The exact time is in the tooltip.</summary>
    public ColumnBuilder<T> Ago() => Set(column => (column.Kind, column.IsRelative) = (DisplayKind.DateTime, true));

    /// <summary>Adds a button that copies the value.</summary>
    public ColumnBuilder<T> Copyable() => Set(column => column.IsCopyable = true);

    /// <summary>Shows a long text completely instead of two lines of it.</summary>
    public ColumnBuilder<T> Wrap() => Set(column => column.IsWrapped = true);

    /// <summary>Makes the value stand out.</summary>
    public ColumnBuilder<T> Strong() => Set(column => column.IsStrong = true);

    /// <summary>Shows text before the value.</summary>
    public ColumnBuilder<T> Prefix(string text) => Set(column => column.Prefix = text);

    /// <summary>Shows text after the value.</summary>
    public ColumnBuilder<T> Suffix(string text) => Set(column => column.Suffix = text);

    /// <summary>Places the column under a shared heading, together with its neighbors that have the same one.</summary>
    public ColumnBuilder<T> Under(string heading) => Set(column => column.Heading = heading);

    /// <summary>Shows only the date.</summary>
    public ColumnBuilder<T> Date() => Set(column => column.Kind = DisplayKind.Date);

    /// <summary>Shows the date and time.</summary>
    public ColumnBuilder<T> DateTime() => Set(column => column.Kind = DisplayKind.DateTime);

    /// <summary>Shows a colored label. Enum colors come from <see cref="ChoiceAttribute"/>.</summary>
    public ColumnBuilder<T> Badge() => Set(column => column.Kind = DisplayKind.Badge);

    /// <summary>Shows a colored label for each of these values.</summary>
    public ColumnBuilder<T> Badge(params Choice[] choices) => Set(column => (column.Kind, column.Choices) = (DisplayKind.Badge, choices));

    /// <summary>Shows the icon of the value. Icons come from <see cref="ChoiceAttribute"/>.</summary>
    public ColumnBuilder<T> Icon() => Set(column => column.Kind = DisplayKind.Icon);

    /// <summary>Shows a picture. The value is its address.</summary>
    public ColumnBuilder<T> Image() => Set(column => column.Kind = DisplayKind.Image);

    /// <summary>Shows a color sample. The value is a color such as "#7c3aed".</summary>
    public ColumnBuilder<T> Color() => Set(column => column.Kind = DisplayKind.Color);

    /// <summary>Links the value to its own address, for example a website or an email address.</summary>
    public ColumnBuilder<T> Link() => Set(column => column.Kind = DisplayKind.Link);

    /// <summary>Links the value to an address made in C#.</summary>
    /// <param name="address">Returns the address, or null for no link.</param>
    /// <param name="needs">The values that the code reads.</param>
    public ColumnBuilder<T> Link(Func<RecordData, string?> address, params Expression<Func<T, object?>>[] needs) => Set(column =>
    {
        column.Kind = DisplayKind.Link;
        column.Link = address;
        column.LinkNeeds = [.. needs.Select(need => DataPath.Resolve(Resource.Entity, DataPath.FromExpression(need)).Text)];
    });

    /// <summary>Shows formatted text that is stored as HTML. The server removes anything unsafe.</summary>
    public ColumnBuilder<T> RichText() => Set(column => column.Kind = DisplayKind.RichText);

    /// <summary>Shows formatted text that is stored as Markdown.</summary>
    public ColumnBuilder<T> Markdown() => Set(column => column.Kind = DisplayKind.Markdown);

    /// <summary>Shows a list of short texts.</summary>
    public ColumnBuilder<T> Tags() => Set(column => column.Kind = DisplayKind.Tags);

    /// <summary>Shows names with values, stored as a JSON object.</summary>
    public ColumnBuilder<T> KeyValue() => Set(column => column.Kind = DisplayKind.KeyValue);

    /// <summary>Links to an uploaded file.</summary>
    public ColumnBuilder<T> File() => Set(column => column.Kind = DisplayKind.File);

    /// <summary>Uses a display that a plugin registered in the browser.</summary>
    public ColumnBuilder<T> Custom(string component) => Set(column => (column.Kind, column.Component) = (DisplayKind.Custom, component));

    /// <summary>Lets the user change the value in the list. The control and its rules come from the form.</summary>
    public ColumnBuilder<T> Editable()
    {
        if (_column.Path is not { Navigations.Count: 0, Property: { IsReadOnly: false, IsKey: false } })
        {
            throw new KalvatoConfigurationException($"'{_column.Name}' cannot be changed in the list, because it is calculated or belongs to another record.");
        }

        return Set(column => column.IsEditable = true);
    }

    /// <summary>Shows a second value in smaller text below.</summary>
    public ColumnBuilder<T> Description(Expression<Func<T, object?>> path) =>
        Set(column => column.DescriptionPath = DataPath.Resolve(Resource.Entity, DataPath.FromExpression(path)).Text);

    /// <summary>Shows a total under the column.</summary>
    public ColumnBuilder<T> Total(AggregateFunction function = AggregateFunction.Sum) => Stored("totalled", column => column.Totals.Add(function));

    /// <summary>
    /// Shows the value only to users who meet a policy. The rule covers the value everywhere, not only in this column.
    /// </summary>
    public ColumnBuilder<T> VisibleTo(string policy)
    {
        new ResourceBuilder<T>(Resource).Restrict(_column.Name, ResourceBuilder<T>.Rule(policy));
        return this;
    }

    private ColumnBuilder<T> Set(Action<ColumnDefinition> change)
    {
        change(_column);
        return this;
    }

    private ColumnBuilder<T> Stored(string action, Action<ColumnDefinition> change) => _column.Path is null
        ? throw new KalvatoConfigurationException($"'{_column.Name}' is calculated in C#, so it cannot be {action} by the database.")
        : Set(change);
}
