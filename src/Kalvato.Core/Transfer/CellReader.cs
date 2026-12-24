using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Kalvato.Forms;
using Kalvato.Languages;
using Kalvato.Resources;

namespace Kalvato.Transfer;

/// <summary>The order of day, month and year in the dates of a file.</summary>
public enum DateOrder
{
    /// <summary>2026-12-31.</summary>
    YearFirst,

    /// <summary>31/12/2026.</summary>
    DayFirst,

    /// <summary>12/31/2026.</summary>
    MonthFirst,
}

/// <summary>Turns the text of a file into the values of a form.</summary>
/// <param name="order">How dates are written.</param>
/// <param name="decimalComma">True when 1.234,50 means one thousand two hundred thirty-four and a half.</param>
/// <param name="zone">The time zone of times that belong to a point in time.</param>
internal sealed partial class CellReader(DateOrder order, bool decimalComma, TimeZoneInfo zone)
{
    /// <summary>Reads one cell that is not empty. Links are looked up elsewhere.</summary>
    public (string? Error, JsonElement Value) Read(FieldDefinition field, string text)
    {
        text = Csv.Unprotect(text).Trim();
        var type = field.Property!.Type;
        if (field.Kind == FieldKind.Tags)
        {
            return (null, JsonSerializer.SerializeToElement(text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)));
        }

        if (field.Kind == FieldKind.KeyValue)
        {
            try
            {
                using var json = JsonDocument.Parse(text);
                return (null, json.RootElement.Clone());
            }
            catch (JsonException)
            {
                return ("This is not valid JSON.", default);
            }
        }

        if (type == typeof(bool))
        {
            return text.ToUpperInvariant() switch
            {
                "TRUE" or "YES" or "Y" or "1" => (null, JsonSerializer.SerializeToElement(true)),
                "FALSE" or "NO" or "N" or "0" => (null, JsonSerializer.SerializeToElement(false)),
                _ => ("Use yes or no.", default),
            };
        }

        if ((field.Choices ?? Choice.For(field.Property))?.FirstOrDefault(choice => choice.Label.Equals(text, StringComparison.CurrentCultureIgnoreCase) || Text.Get(choice.Label).Equals(text, StringComparison.CurrentCultureIgnoreCase)) is { } choice)
        {
            return (null, JsonSerializer.SerializeToElement(Data.ValueCodec.ToJson(choice.Value)?.ToString()));
        }

        if (Defaults.IsNumber(type))
        {
            if (Number(text) is not { } number)
            {
                return ("Enter a number.", default);
            }

            text = number;
        }
        else if (Defaults.IsDate(type))
        {
            var isMoment = type == typeof(DateTimeOffset) || field.Property.IsUtc;
            return Date(text, isMoment) is { } date
                ? (null, JsonSerializer.SerializeToElement(date))
                : (Text.Get("Enter a date such as {value}.", ("value", order switch { DateOrder.DayFirst => "31/12/2026", DateOrder.MonthFirst => "12/31/2026", _ => "2026-12-31" })), default);
        }

        return (null, JsonSerializer.SerializeToElement(text));
    }

    /// <summary>Finds out how the dates of a column are written. Returns null when they are not dates, or when both orders fit.</summary>
    public static DateOrder? Guess(IEnumerable<string> texts)
    {
        foreach (var text in texts)
        {
            if (Slashed().Match(text.Trim()) is { Success: true } match)
            {
                if (int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) > 12)
                {
                    return DateOrder.DayFirst;
                }

                if (int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture) > 12)
                {
                    return DateOrder.MonthFirst;
                }
            }
        }

        return null;
    }

    private string? Number(string text)
    {
        // "$ 1,234.50" and "EUR 12" are amounts. Anything else around a number is a mistake.
        var bare = Currency().Replace(text, "").Replace(" ", "", StringComparison.Ordinal).Replace("\u00a0", "", StringComparison.Ordinal).Replace("\u202f", "", StringComparison.Ordinal);
        if (decimalComma)
        {
            return Grouped('.').IsMatch(bare) || !bare.Contains('.', StringComparison.Ordinal) ? bare.Replace(".", "", StringComparison.Ordinal).Replace(',', '.') : null;
        }

        // 1,5 is not 15.
        return Grouped(',').IsMatch(bare) ? bare.Replace(",", "", StringComparison.Ordinal) : bare;
    }

    private string? Date(string text, bool isMoment)
    {
        var culture = CultureInfo.InvariantCulture;
        if (Slashed().Match(text) is { Success: true } match)
        {
            if (order == DateOrder.YearFirst)
            {
                return null;
            }

            var (first, second) = (match.Groups[1].Value.PadLeft(2, '0'), match.Groups[2].Value.PadLeft(2, '0'));
            var year = culture.Calendar.ToFourDigitYear(int.Parse(match.Groups[3].Value, culture)).ToString("0000", culture);
            text = $"{year}-{(order == DateOrder.DayFirst ? $"{second}-{first}" : $"{first}-{second}")}{match.Groups[4].Value}";
        }

        if (!Iso().IsMatch(text) || !DateTimeOffset.TryParse(text, culture, DateTimeStyles.AssumeUniversal, out var value))
        {
            return null;
        }

        var hasZone = Zoned().IsMatch(text);
        var local = value.DateTime;
        return !isMoment ? local.ToString("yyyy-MM-ddTHH:mm:ss.FFFFFFF", culture)
            : hasZone ? value.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.FFFFFFFZ", culture)

            // An hour that daylight saving skips does not exist, so it moves on by one.
            : TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(zone.IsInvalidTime(local) ? local.AddHours(1) : local, DateTimeKind.Unspecified), zone).ToString("yyyy-MM-ddTHH:mm:ss.FFFFFFFZ", culture);
    }

    private static Regex Grouped(char separator) => separator == ',' ? Commas() : Dots();

    [GeneratedRegex(@"^[-+]?\d{1,3}(,\d{3})+(\.\d+)?$")]
    private static partial Regex Commas();

    [GeneratedRegex(@"^[-+]?\d{1,3}(\.\d{3})+(,\d+)?$")]
    private static partial Regex Dots();

    [GeneratedRegex(@"^([A-Z]{3}\s|\p{Sc})|(\s[A-Z]{3}|\p{Sc})$")]
    private static partial Regex Currency();

    [GeneratedRegex(@"^(\d{1,2})[./-](\d{1,2})[./-](\d{4}|\d{2})((?:[ T].*)?)$")]
    private static partial Regex Slashed();

    [GeneratedRegex(@"^\d{4}-\d{1,2}-\d{1,2}([ T]|$)")]
    private static partial Regex Iso();

    [GeneratedRegex(@"\d{1,2}:\d{2}.*(Z|[+-]\d{2}:?\d{2})$")]
    private static partial Regex Zoned();
}
