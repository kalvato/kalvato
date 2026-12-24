using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Kalvato.Data;

/// <summary>Moves values between the browser and .NET.</summary>
public static class ValueCodec
{
    /// <summary>
    /// Prepares a value for JSON. Large whole numbers and decimals become text, because a browser would round them.
    /// </summary>
    public static object? ToJson(object? value) => value switch
    {
        null or string or bool or int or short or byte or double or float => value,
        DateTime { Kind: DateTimeKind.Utc } utc => utc.ToString("yyyy-MM-ddTHH:mm:ss.FFFFFFFZ", CultureInfo.InvariantCulture),
        DateTime time => time.ToString("yyyy-MM-ddTHH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture),
        DateTimeOffset offset => offset.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.FFFFFFFZ", CultureInfo.InvariantCulture),
        DateOnly date => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        TimeOnly time => time.ToString("HH:mm:ss", CultureInfo.InvariantCulture),
        TimeSpan span => span.ToString("c", CultureInfo.InvariantCulture),
        byte[] bytes => Convert.ToBase64String(bytes),
        Enum => value.ToString(),
        System.Collections.IEnumerable list => list.Cast<object?>().Select(ToJson).ToList(),
        IFormattable number => number.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString(),
    };

    /// <summary>Reads a value sent by a browser. Returns false when it does not fit the property.</summary>
    /// <param name="input">Text or a JSON value.</param>
    /// <param name="property">The property the value is for.</param>
    /// <param name="value">The .NET value.</param>
    public static bool TryRead(object? input, PropertyModel property, out object? value)
    {
        ArgumentNullException.ThrowIfNull(property);
        value = null;
        if (input is JsonElement json)
        {
            input = json.ValueKind switch
            {
                JsonValueKind.Null or JsonValueKind.Undefined => null,
                JsonValueKind.String => json.GetString(),
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                _ => json.GetRawText(),
            };
        }

        if (input is null || (input is string { Length: 0 } && property.Type != typeof(string)))
        {
            return true;
        }

        var type = property.Type;
        if (type.IsInstanceOfType(input))
        {
            value = input is DateTime time ? WithKind(time, property) : input;
            return property.EnumValues is null || property.EnumValues.Contains(input);
        }

        var text = input as string ?? Convert.ToString(input, CultureInfo.InvariantCulture)!;
        var culture = CultureInfo.InvariantCulture;
        if (type == typeof(string))
        {
            value = text;
        }
        else if (type.IsEnum)
        {
            value = Enum.TryParse(type, text, ignoreCase: true, out var parsed) && (Enum.IsDefined(type, parsed) || IsFlags(type)) ? parsed : null;
        }
        else if (type == typeof(bool))
        {
            value = bool.TryParse(text, out var flag) ? flag : text switch { "1" => true, "0" => false, _ => null };
        }
        else if (type == typeof(Guid))
        {
            value = Guid.TryParse(text, out var guid) ? guid : null;
        }
        else if (type == typeof(DateOnly))
        {
            value = DateOnly.TryParse(text, culture, out var date) ? date
                : DateTime.TryParse(text, culture, DateTimeStyles.None, out var withTime) ? DateOnly.FromDateTime(withTime) : null;
        }
        else if (type == typeof(TimeOnly))
        {
            value = TimeOnly.TryParse(text, culture, out var clock) ? clock : null;
        }
        else if (type == typeof(TimeSpan))
        {
            value = TimeSpan.TryParse(text, culture, out var span) ? span : null;
        }
        else if (type == typeof(DateTimeOffset))
        {
            value = DateTimeOffset.TryParse(text, culture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var offset) ? offset : null;
        }
        else if (type == typeof(DateTime))
        {
            var style = property.IsUtc ? DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal : DateTimeStyles.RoundtripKind;
            value = DateTime.TryParse(text, culture, style, out var moment) ? WithKind(moment, property) : null;
        }
        else if (type == typeof(decimal))
        {
            value = decimal.TryParse(text, NumberStyles.Float, culture, out var number) ? number : null;
        }
        else if (type == typeof(double) || type == typeof(float))
        {
            value = double.TryParse(text, NumberStyles.Float, culture, out var number) && double.IsFinite(number) ? Convert.ChangeType(number, type, culture) : null;
        }
        else if (type == typeof(byte[]))
        {
            var buffer = new byte[text.Length];
            value = Convert.TryFromBase64String(text, buffer, out var length) ? buffer[..length] : null;
        }
        else if (typeof(IConvertible).IsAssignableFrom(type))
        {
            try
            {
                value = Convert.ChangeType(text, type, culture);
            }
            catch (Exception error) when (error is FormatException or OverflowException or InvalidCastException)
            {
                return false;
            }
        }

        return value is not null;
    }

    /// <summary>Turns a key into one piece of text that is safe in an address.</summary>
    public static string WriteKey(IEnumerable<object?> key) => string.Join(',', key.Select(part =>
    {
        var text = ToJson(part)?.ToString() ?? "";
        return text.Length == 0 ? "~e" : text.Replace("~", "~0", StringComparison.Ordinal).Replace("/", "~1", StringComparison.Ordinal)
            .Replace(",", "~2", StringComparison.Ordinal).Replace("\\", "~3", StringComparison.Ordinal).Replace(".", "~4", StringComparison.Ordinal);
    }));

    /// <summary>Reads a key written by <see cref="WriteKey"/>. Returns null when it does not fit the entity.</summary>
    public static IReadOnlyList<object>? ReadKey(EntityModel entity, string text)
    {
        ArgumentNullException.ThrowIfNull(entity);
        ArgumentNullException.ThrowIfNull(text);
        var parts = text.Split(',');
        if (entity.Key.Count == 0 || parts.Length != entity.Key.Count)
        {
            return null;
        }

        var key = new List<object>();
        foreach (var (part, name) in parts.Zip(entity.Key))
        {
            var raw = new StringBuilder(part == "~e" ? "" : part)
                .Replace("~4", ".").Replace("~3", "\\").Replace("~2", ",").Replace("~1", "/").Replace("~0", "~").ToString();
            if (!TryRead(raw, entity.FindProperty(name)!, out var value) || value is null)
            {
                return null;
            }

            key.Add(value);
        }

        return key;
    }

    private static DateTime WithKind(DateTime value, PropertyModel property) => property.IsUtc
        ? value.Kind == DateTimeKind.Local ? value.ToUniversalTime() : DateTime.SpecifyKind(value, DateTimeKind.Utc)
        : DateTime.SpecifyKind(value, DateTimeKind.Unspecified);

    private static bool IsFlags(Type type) => type.IsDefined(typeof(FlagsAttribute), false);
}
