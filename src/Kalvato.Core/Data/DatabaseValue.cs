using System.Globalization;

namespace Kalvato.Data;

/// <summary>Turns what a driver returns into the .NET type of a property. Some databases have few types and keep dates, GUIDs or decimals as text or numbers.</summary>
internal static class DatabaseValue
{
    private const DateTimeStyles Style = DateTimeStyles.AllowWhiteSpaces | DateTimeStyles.RoundtripKind;

    /// <summary>Returns a value as the type that the code asks for. A class can say int where the column is a bigint, as CockroachDB makes them.</summary>
    public static T? As<T>(object? value) =>
        value is T found ? found : Read(value, Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T)) is T read ? read : default;

    /// <summary>Returns null for a value that does not fit, because a column of SQLite can hold anything and one odd row must not close the list.</summary>
    public static object? Read(object? value, Type type)
    {
        if (value is null or DBNull)
        {
            return null;
        }

        if (type.IsInstanceOfType(value))
        {
            return value;
        }

        try
        {
            return value switch
            {
                string text when type.IsEnum => Enum.TryParse(type, text.Replace("_", "", StringComparison.Ordinal), ignoreCase: true, out var choice) ? choice : null,
                _ when type.IsEnum => Enum.ToObject(type, value),
                string text => FromText(text, type),
                DateTime date when type == typeof(DateOnly) => DateOnly.FromDateTime(date),
                DateTime date when type == typeof(TimeOnly) => TimeOnly.FromDateTime(date),
                DateTime date when type == typeof(DateTimeOffset) => new DateTimeOffset(DateTime.SpecifyKind(date, DateTimeKind.Utc)),
                DateTimeOffset time when type == typeof(DateTime) => time.UtcDateTime,
                TimeSpan time when type == typeof(TimeOnly) => time >= TimeSpan.Zero && time < TimeSpan.FromDays(1) ? TimeOnly.FromTimeSpan(time) : null,
                Guid id when type == typeof(string) => id.ToString(),
                byte[] { Length: 16 } bytes when type == typeof(Guid) => new Guid(bytes),
                IConvertible when typeof(IConvertible).IsAssignableFrom(type) => Convert.ChangeType(value, type, CultureInfo.InvariantCulture),
                _ => value,
            };
        }
        catch (Exception error) when (error is FormatException or OverflowException or InvalidCastException)
        {
            return null;
        }
    }

    private static object? FromText(string text, Type type)
    {
        var culture = CultureInfo.InvariantCulture;
        return type switch
        {
            _ when type == typeof(Guid) => Guid.TryParse(text, out var id) ? id : null,
            _ when type == typeof(DateTime) => DateTime.TryParse(text, culture, Style, out var time) ? time : null,
            _ when type == typeof(DateTimeOffset) => DateTimeOffset.TryParse(text, culture, DateTimeStyles.AssumeUniversal, out var time) ? time : null,
            _ when type == typeof(DateOnly) => DateTime.TryParse(text, culture, Style, out var date) ? DateOnly.FromDateTime(date) : null,
            _ when type == typeof(TimeOnly) => TimeOnly.TryParse(text, culture, out var time) ? time : null,
            _ when type == typeof(TimeSpan) => TimeSpan.TryParse(text, culture, out var span) ? span : null,
            _ when type == typeof(bool) => text == "1" ? true : text == "0" ? false : bool.TryParse(text, out var isTrue) ? isTrue : null,
            _ when type == typeof(byte[]) => System.Text.Encoding.UTF8.GetBytes(text),
            _ when type == typeof(decimal) => decimal.TryParse(text, NumberStyles.Float, culture, out var number) ? number : null,
            _ => Convert.ChangeType(text, type, culture),
        };
    }

    /// <summary>Reads the values of a MySQL type such as enum('new','it''s sent').</summary>
    public static List<string> EnumValues(string type)
    {
        var values = new List<string>();
        for (var index = type.IndexOf('\'', StringComparison.Ordinal); index >= 0 && index < type.Length; index++)
        {
            if (type[index] != '\'')
            {
                continue;
            }

            var value = new System.Text.StringBuilder();
            for (index++; index < type.Length && (type[index] != '\'' || (index + 1 < type.Length && type[index + 1] == '\'')); index++)
            {
                value.Append(type[index]);
                index += type[index] == '\'' ? 1 : 0;
            }

            values.Add(value.ToString());
        }

        return values;
    }
}
