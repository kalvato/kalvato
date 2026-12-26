using Kalvato.Data;
using Kalvato.Forms;

namespace Kalvato.Resources;

/// <summary>Chooses how things look when the developer has not said.</summary>
internal static class Defaults
{
    private static readonly string[] MoneyWords = ["price", "total", "amount", "cost", "subtotal", "balance", "fee", "salary", "revenue", "tax", "discount"];

    public static bool IsWholeNumber(Type type) =>
        type == typeof(int) || type == typeof(long) || type == typeof(short) || type == typeof(byte) || type == typeof(uint) || type == typeof(ulong) || type == typeof(ushort) || type == typeof(sbyte);

    public static bool IsNumber(Type type) => IsWholeNumber(type) || type == typeof(decimal) || type == typeof(double) || type == typeof(float);

    public static bool IsDate(Type type) => type == typeof(DateTime) || type == typeof(DateTimeOffset) || type == typeof(DateOnly);

    public static bool IsJson(PropertyModel property) => property.ColumnType is { } type && type.StartsWith("json", StringComparison.OrdinalIgnoreCase);

    public static bool IsLongText(PropertyModel property) => property.Type == typeof(string) && property.EnumValues is null && !IsJson(property)
        && (property.MaxLength > 255 || (property.MaxLength is null && LongTextNames.Any(name => property.Name.Contains(name, StringComparison.OrdinalIgnoreCase))));

    private static readonly string[] LongTextNames = ["description", "notes", "body", "content", "comment", "summary", "bio", "message"];

    public static DisplayKind Kind(PropertyModel property)
    {
        var type = property.Type;
        return type.IsEnum || property.EnumValues is not null ? DisplayKind.Badge
            : type == typeof(bool) ? DisplayKind.Boolean
            : type == typeof(DateOnly) ? DisplayKind.Date
            : type == typeof(DateTime) || type == typeof(DateTimeOffset) ? DisplayKind.DateTime
            : type == typeof(TimeOnly) || type == typeof(TimeSpan) ? DisplayKind.Time
            : IsNumber(type) && !property.IsKey ? DisplayKind.Number
            : IsJson(property) ? DisplayKind.Json
            : DisplayKind.Text;
    }

    public static int? Decimals(PropertyModel property) =>
        IsWholeNumber(property.Type) ? 0
        : property.Type == typeof(decimal) && MoneyWords.Any(word => Names.Words(property.Name).Contains(word)) ? property.Scale is > 0 and < 5 ? property.Scale : 2
        : null;

    /// <summary>Finds an empty-by-default date that marks a deleted record.</summary>
    public static PropertyModel? SoftDelete(EntityModel entity) => entity.Properties.FirstOrDefault(p =>
        p.IsNullable && !p.IsReadOnly && (p.Type == typeof(DateTime) || p.Type == typeof(DateTimeOffset)) && p.Name is "DeletedAt" or "DeletedOn" or "DeletedUtc" or "DateDeleted");

    public static string Label(DataPath path)
    {
        if (path.Counted is not null)
        {
            return Names.Label(path.Counted.Name);
        }

        var name = path.Property!.Name;
        return path.Navigations.Count > 0 && path.Text.EndsWith("." + ResourceDefinition.DefaultTitle(path.Navigations[^1].Target), StringComparison.Ordinal)
            ? Names.Label(path.Navigations[^1].Name)
            : path.Navigations.Count > 0 ? $"{Names.Label(path.Navigations[^1].Name)} {Names.Label(name).ToLowerInvariant()}" : Names.Label(name);
    }

    public static ColumnDefinition Column(ResourceDefinition resource, DataPath path)
    {
        _ = resource;
        return new ColumnDefinition(path.Text, path)
        {
            Label = Label(path),
            Kind = path.Property is null ? DisplayKind.Number : Kind(path.Property),
            Decimals = path.Property is null ? 0 : Decimals(path.Property),
            Choices = path.Property is null ? null : Choice.For(path.Property),
        };
    }

    public static FilterDefinition Filter(EntityModel entity, string text)
    {
        if (entity.FindNavigation(text) is { } navigation)
        {
            return new FilterDefinition { Name = navigation.Name, Label = Names.Label(navigation.Name), Kind = FilterKind.Select, Navigation = navigation };
        }

        var path = DataPath.Resolve(entity, text);
        var choices = path.Property is null ? null : Choice.For(path.Property);
        var kind = choices is not null ? FilterKind.Select
            : path.Type == typeof(bool) ? FilterKind.Boolean
            : IsDate(path.Type) ? FilterKind.DateRange
            : IsNumber(path.Type) ? FilterKind.NumberRange
            : FilterKind.Text;
        return new FilterDefinition { Name = path.Text, Label = Label(path), Kind = kind, Path = path, Choices = choices };
    }

    /// <summary>Fills in the parts of a resource that were left out.</summary>
    public static void Complete(ResourceDefinition resource)
    {
        var entity = resource.Entity;
        var table = resource.Table;
        if (table.Columns.Count == 0)
        {
            AddColumns(resource);
        }

        if (resource.Form.Fields.Count == 0)
        {
            FormDefaults.Fill(resource.Form, except: resource.SoftDelete);
        }

        foreach (var field in resource.Form.Fields)
        {
            if (field.Navigation is { Kind: NavigationKind.Collection } && field.Kind != FieldKind.Repeater)
            {
                throw new KalvatoConfigurationException($"'{field.Name}' on the form of {entity.Name} is a one-to-many link. Use form.Repeater to edit its records.");
            }

            if (field.Kind == FieldKind.Password)
            {
                resource.HiddenHistory.Add(field.Path!.Text);
            }

            if (field.Items?.Fields.Exists(item => item.Kind is FieldKind.Password or FieldKind.Blocks) == true)
            {
                throw new KalvatoConfigurationException($"The repeater '{field.Name}' holds a password or blocks. Give {field.Navigation!.Target.Name} its own resource instead.");
            }

            if (field.Kind == FieldKind.Rating && !IsNumber(field.Property!.Type) || field.Kind == FieldKind.Slider && !IsNumber(field.Property!.Type))
            {
                throw new KalvatoConfigurationException($"'{field.Name}' on the form of {entity.Name} is not a number, so it cannot be a slider or a rating.");
            }

            if (field.Items?.Fields.Exists(item => item.HoldsMany) == true)
            {
                throw new KalvatoConfigurationException($"The repeater '{field.Name}' holds another list. Give {field.Navigation!.Target.Name} its own resource instead.");
            }

            if (field.Items is { Fields.Count: 0 })
            {
                FormDefaults.Fill(field.Items);
            }
        }

        if (resource.Entries.Count == 0)
        {
            AddEntries(resource);
        }

        foreach (var column in table.Columns.Concat(resource.Entries))
        {
            MatchField(resource, column);
        }

        foreach (var action in resource.Actions.Where(action => action.Form is { Fields.Count: 0 }))
        {
            FormDefaults.Fill(action.Form!);
        }

        if (table.DefaultSort.Count == 0 && entity.Key.Count > 0)
        {
            var created = entity.Properties.FirstOrDefault(p => IsDate(p.Type) && p.IsIndexed && p.Name.StartsWith("Created", StringComparison.OrdinalIgnoreCase));
            table.DefaultSort.Add(new(created?.Name ?? entity.Key[0], Descending: true));
        }
    }

    /// <summary>A value that is entered as Markdown or uploaded as a file should also be shown that way.</summary>
    private static void MatchField(ResourceDefinition resource, ColumnDefinition column)
    {
        if (column.Path is not { Navigations.Count: 0 } || resource.Form.Find(column.Name) is not { } field)
        {
            return;
        }

        if (column.Kind is DisplayKind.Text or DisplayKind.Json)
        {
            column.Kind = field.Kind switch
            {
                FieldKind.RichText => DisplayKind.RichText,
                FieldKind.Markdown => DisplayKind.Markdown,
                FieldKind.Tags => DisplayKind.Tags,
                FieldKind.KeyValue => DisplayKind.KeyValue,
                FieldKind.File => DisplayKind.File,
                FieldKind.Image => DisplayKind.Image,
                FieldKind.Color => DisplayKind.Color,
                FieldKind.Files => DisplayKind.Files,
                FieldKind.Images => DisplayKind.Images,
                FieldKind.Blocks => DisplayKind.Blocks,
                FieldKind.CheckboxList => DisplayKind.Tags,
                FieldKind.Select or FieldKind.Buttons when field.IsMultiple => DisplayKind.Tags,
                FieldKind.Month => DisplayKind.Month,
                FieldKind.Email or FieldKind.Url or FieldKind.Phone => DisplayKind.Link,
                _ => column.Kind,
            };
        }

        if (column.Kind == DisplayKind.Date && field.Kind == FieldKind.Month)
        {
            column.Kind = DisplayKind.Month;
        }

        if (column.Kind == DisplayKind.Link && column.Link is null)
        {
            column.IsPhone = field.Kind == FieldKind.Phone;
        }

        if (column.Kind == DisplayKind.Number && field.Kind == FieldKind.Rating)
        {
            (column.Kind, column.Max) = (DisplayKind.Rating, field.Max);
        }

        column.Blocks = field.Blocks;
        if (field.Kind == FieldKind.Money && column.Kind == DisplayKind.Number)
        {
            (column.Kind, column.Currency) = (DisplayKind.Money, field.Currency);
        }

        column.Choices ??= field.Choices;
    }

    private static void AddEntries(ResourceDefinition resource)
    {
        var entity = resource.Entity;
        var foreignKeys = entity.Navigations.Where(n => n.HoldsForeignKey).SelectMany(n => n.LocalKey).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var paths = entity.Navigations.Where(n => n.HoldsForeignKey).Select(n => $"{n.Name}.{ResourceDefinition.DefaultTitle(n.Target)}")
            .Prepend(resource.TitlePath)
            .Concat(entity.Properties.Where(p => !foreignKeys.Contains(p.Name) && p.Type != typeof(byte[]) && !IsSecret(resource, p.Name)).Select(p => p.Name))
            .Concat(entity.Navigations.Where(n => n.IsOwned).SelectMany(n => n.Target.Properties.Select(p => $"{n.Name}.{p.Name}")));
        foreach (var path in paths.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            // A column that was already set up knows best how its value looks.
            resource.ViewLayout.Children.Add(new LayoutNode { Kind = LayoutKind.Field, Field = path });
            resource.Entries.Add(resource.Table.Columns.Find(column => column.Name == path) ?? Column(resource, DataPath.Resolve(entity, path)));
        }

        foreach (var column in resource.Table.Columns.Where(column => column.Path is null))
        {
            resource.ViewLayout.Children.Add(new LayoutNode { Kind = LayoutKind.Field, Field = column.Name });
            resource.Entries.Add(column);
        }
    }

    private static void AddColumns(ResourceDefinition resource)
    {
        var entity = resource.Entity;
        var table = resource.Table;
        var foreignKeys = entity.Navigations.Where(n => n.HoldsForeignKey).SelectMany(n => n.LocalKey).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var paths = new List<string> { resource.TitlePath };
        paths.AddRange(entity.Navigations.Where(n => n.HoldsForeignKey).Select(n => $"{n.Name}.{ResourceDefinition.DefaultTitle(n.Target)}"));
        paths.AddRange(entity.Properties
            .Where(p => p != resource.SoftDelete && !foreignKeys.Contains(p.Name) && p.Type != typeof(byte[]) && !p.IsConcurrencyToken && !IsSecret(resource, p.Name))
            .OrderBy(p => IsLongText(p) || IsJson(p) ? 1 : 0)
            .Select(p => p.Name));

        foreach (var path in paths.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var column = Column(resource, DataPath.Resolve(entity, path));
            var property = column.Path!.Property!;
            column.IsSortable = !IsJson(property);
            column.IsSearchable = property.Type == typeof(string) && property.EnumValues is null && !IsJson(property) && property.ColumnType != "objectId" && column.Path.Navigations.Count == 0;
            column.IsHidden = table.Columns.Count(c => !c.IsHidden) >= 7 || (property.IsKey && path != resource.TitlePath) || IsLongText(property) || IsJson(property);
            table.Columns.Add(column);
        }

        if (table.Filters.Count == 0)
        {
            foreach (var navigation in entity.Navigations.Where(n => n.HoldsForeignKey).Take(4))
            {
                table.Filters.Add(Filter(entity, navigation.Name));
            }

            foreach (var property in entity.Properties.Where(p => p != resource.SoftDelete).Where(p => Choice.For(p) is not null || p.Type == typeof(bool) || IsDate(p.Type)).Take(6))
            {
                table.Filters.Add(Filter(entity, property.Name));
            }
        }
    }

    private static bool IsSecret(ResourceDefinition resource, string name) => LooksSecret(name) || resource.Form.Find(name)?.Kind == FieldKind.Password;

    /// <summary>Passwords and tokens are never shown unless the developer asks for them.</summary>
    public static bool LooksSecret(string name)
    {
        string[] words = ["password", "passwd", "secret", "token", "apikey", "privatekey", "securitystamp", "salt"];
        var plain = string.Concat(Names.Words(name)).ToLowerInvariant();
        return words.Any(word => plain.Contains(word, StringComparison.Ordinal));
    }
}
