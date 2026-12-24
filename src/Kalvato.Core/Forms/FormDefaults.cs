using System.ComponentModel.DataAnnotations;
using System.Reflection;
using Kalvato.Data;
using Kalvato.Resources;

namespace Kalvato.Forms;

/// <summary>Chooses the fields and controls when the developer has not said.</summary>
internal static class FormDefaults
{
    private static readonly string[] CreatedNames = ["CreatedAt", "CreatedOn", "CreatedUtc", "CreatedDate", "DateCreated", "Created"];
    private static readonly string[] UpdatedNames = ["UpdatedAt", "UpdatedOn", "UpdatedUtc", "UpdatedDate", "DateUpdated", "Updated", "ModifiedAt", "ModifiedOn", "LastModified", "ModifiedDate"];

    public static bool IsCreated(PropertyModel property) => Defaults.IsDate(property.Type) && CreatedNames.Contains(property.Name, StringComparer.OrdinalIgnoreCase);

    public static bool IsUpdated(PropertyModel property) => Defaults.IsDate(property.Type) && UpdatedNames.Contains(property.Name, StringComparer.OrdinalIgnoreCase);

    public static FieldDefinition Add(FormDefinition form, LayoutNode parent, string name)
    {
        var field = Create(form, name);
        form.Fields.Add(field);
        parent.Children.Add(new LayoutNode { Kind = LayoutKind.Field, Field = field.Name });
        return field;
    }

    /// <summary>Adds the fields that a person can sensibly fill in.</summary>
    public static void Fill(FormDefinition form, PropertyModel? except = null)
    {
        var entity = form.Entity;
        var foreignKeys = entity.Navigations.Where(CanPick).SelectMany(n => n.LocalKey).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var names = entity.Properties
            .Where(p => p != except && !foreignKeys.Contains(p.Name) && !p.IsReadOnly && !p.IsConcurrencyToken && !(p.IsKey && (p.IsGenerated || p.Type == typeof(Guid)))
                && p.Type != typeof(byte[]) && !IsCreated(p) && !IsUpdated(p) && !Defaults.LooksSecret(p.Name))
            .Select(p => (p.Name, Order: Defaults.IsLongText(p) || Defaults.IsJson(p) ? 3 : p.Name == ResourceDefinition.DefaultTitle(entity) ? 0 : 2))
            .Concat(entity.Navigations.Where(CanPick).Select(n => (n.Name, Order: 1)))
            .Concat(entity.Navigations.Where(n => n.Kind == NavigationKind.ManyToMany).Select(n => (n.Name, Order: 2)))
            .Concat(entity.Navigations.Where(n => n.IsOwned).SelectMany(n => n.Target.Properties.Where(p => !p.IsReadOnly).Select(p => (Name: $"{n.Name}.{p.Name}", Order: 4))));
        foreach (var (name, _) in names.OrderBy(item => item.Order))
        {
            Add(form, form.Layout, name);
        }
    }

    /// <summary>True when picking a record can set the foreign key.</summary>
    private static bool CanPick(NavigationModel navigation) => navigation.HoldsForeignKey && navigation.TargetKey.SequenceEqual(navigation.Target.Key);

    private static FieldDefinition Create(FormDefinition form, string name)
    {
        var entity = form.Entity;
        if (entity.FindNavigation(name) is { IsOwned: false } navigation)
        {
            if (navigation.Kind == NavigationKind.Reference && !CanPick(navigation))
            {
                throw new KalvatoConfigurationException($"'{name}' cannot be picked in a form of {entity.Name}, because the link is stored on the other side or does not use the main key.");
            }

            return new FieldDefinition
            {
                Name = navigation.Name,
                Label = Names.Label(navigation.Name),
                Kind = FieldKind.Select,
                Navigation = navigation,
                IsRequired = navigation is { HoldsForeignKey: true, IsRequired: true }
                    || (navigation.HoldsForeignKey && navigation.LocalKey.All(key => !entity.FindProperty(key)!.IsNullable)),
            };
        }

        // A foreign key is set by picking the linked record.
        if (entity.Navigations.FirstOrDefault(n => CanPick(n) && n.LocalKey.Count == 1 && n.LocalKey[0].Equals(name, StringComparison.OrdinalIgnoreCase)) is { } link)
        {
            return Create(form, link.Name);
        }

        var path = DataPath.Resolve(entity, name);
        if (path.Property is not { } property || path.Navigations.Any(n => !n.IsOwned))
        {
            throw new KalvatoConfigurationException($"'{name}' belongs to another record, so a form of {entity.Name} cannot change it. Use the link itself, or a repeater.");
        }

        var member = Member(form, path);
        var isLong = Defaults.IsLongText(property);
        var kind = property.Type.IsEnum || property.EnumValues is not null ? FieldKind.Select
            : property.Type == typeof(bool) ? FieldKind.Toggle
            : property.Type == typeof(DateOnly) ? FieldKind.Date
            : property.Type == typeof(DateTime) || property.Type == typeof(DateTimeOffset) ? FieldKind.DateTime
            : property.Type == typeof(TimeOnly) || property.Type == typeof(TimeSpan) ? FieldKind.Time
            : Defaults.IsNumber(property.Type) ? FieldKind.Number
            : property.Type != typeof(string) && typeof(IEnumerable<string>).IsAssignableFrom(property.Type) ? FieldKind.Tags
            : Defaults.IsJson(property) ? FieldKind.Code
            : member?.GetCustomAttribute<EmailAddressAttribute>() is not null ? FieldKind.Email
            : member?.GetCustomAttribute<UrlAttribute>() is not null ? FieldKind.Url
            : member?.GetCustomAttribute<PhoneAttribute>() is not null ? FieldKind.Phone
            : isLong ? FieldKind.LongText
            : FieldKind.Text;
        var range = member?.GetCustomAttribute<RangeAttribute>();
        return new FieldDefinition
        {
            Name = path.Text,
            Label = member?.GetCustomAttribute<DisplayAttribute>()?.GetName() ?? (path.Navigations.Count > 0 ? Defaults.Label(path) : Names.Label(property.Name)),
            Kind = kind,
            Property = property,
            Path = path,
            Help = member?.GetCustomAttribute<DisplayAttribute>()?.GetDescription() ?? property.Comment,
            Choices = Choice.For(property),
            Language = Defaults.IsJson(property) ? "json" : null,
            Decimals = Defaults.IsWholeNumber(property.Type) ? 0 : Defaults.Decimals(property),
            IsRequired = member?.GetCustomAttribute<RequiredAttribute>() is not null || (!property.IsNullable && !property.IsGenerated && property.Type != typeof(bool)),
            MaxLength = property.MaxLength ?? member?.GetCustomAttribute<MaxLengthAttribute>()?.Length ?? member?.GetCustomAttribute<StringLengthAttribute>()?.MaximumLength,
            Min = Bound(range?.Minimum),
            Max = Bound(range?.Maximum),
            IsUnique = property.IsUnique || (property.IsKey && entity.Key.Count == 1),
            IsReadOnly = property.IsReadOnly && entity.Query is null,
            Only = property.IsKey ? FormMode.Create : null,
            Span = isLong || kind == FieldKind.Code ? 0 : 1,
        };
    }

    /// <summary>The property in C# that a path points to, when there is a class for it.</summary>
    internal static PropertyInfo? Member(FormDefinition form, DataPath path)
    {
        var type = form.Type;
        PropertyInfo? member = null;
        foreach (var part in path.Text.Split('.'))
        {
            member = type?.GetProperty(part, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.IgnoreCase);
            type = member?.PropertyType;
        }

        return member;
    }

    /// <summary>Describes an input class, so that the form of an action works like any other form.</summary>
    public static EntityModel Describe(Type type)
    {
        var nullability = new NullabilityInfoContext();
        return new EntityModel
        {
            Name = Names.Pascal(type.Name),
            ClrType = type,
            Properties = [.. type.GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.CanWrite && p.GetIndexParameters().Length == 0).Select(p => new PropertyModel
            {
                Name = p.Name,
                Type = Nullable.GetUnderlyingType(p.PropertyType) ?? p.PropertyType,
                IsNullable = Nullable.GetUnderlyingType(p.PropertyType) is not null || (!p.PropertyType.IsValueType && nullability.Create(p).WriteState != NullabilityState.NotNull),
                MaxLength = p.GetCustomAttribute<MaxLengthAttribute>()?.Length ?? p.GetCustomAttribute<StringLengthAttribute>()?.MaximumLength,
            })],
        };
    }

    private static decimal? Bound(object? value) => value switch
    {
        int number => number,
        double and (>= 1e20 or <= -1e20) => null,
        double number => (decimal)number,
        string text when decimal.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var number) => number,
        _ => null,
    };
}
