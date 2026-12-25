using System.Globalization;
using System.Text;

namespace Kalvato.Languages;

/// <summary>Translates texts into the language of the person who sent the request. The English text is the key.</summary>
public static class Text
{
    private static readonly AsyncLocal<PanelLanguage?> Ambient = new();

    /// <summary>The language of the current request.</summary>
    public static PanelLanguage Language
    {
        get => Ambient.Value ?? PanelLanguage.English;
        internal set => Ambient.Value = value;
    }

    /// <summary>Returns the translation of a text, or the text itself when there is none.</summary>
    /// <param name="text">The English text. Names in braces stand for values, for example "Enter {count} or more."</param>
    /// <param name="values">The values by name.</param>
    public static string Get(string text, params (string Name, object? Value)[] values)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(values);
        var found = Language.Words.GetValueOrDefault(text) is { Length: > 0 } translated ? translated : text;
        if (values.Length == 0)
        {
            return found;
        }

        // Each place is filled once, so a value that holds braces stays as it is.
        var result = new StringBuilder();
        for (var index = 0; index < found.Length; index++)
        {
            var end = found[index] == '{' ? found.IndexOf('}', index) : -1;
            var place = end < 0 ? -1 : Array.FindIndex(values, value => found.AsSpan(index + 1, end - index - 1).SequenceEqual(value.Name));
            if (place < 0)
            {
                result.Append(found[index]);
                continue;
            }

            result.Append(Convert.ToString(values[place].Value, CultureInfo.InvariantCulture));
            index = end;
        }

        return result.ToString();
    }

    /// <summary>A label inside a sentence. Some languages use small letters there. German keeps the capital, and others have none.</summary>
    internal static string Inside(string label) => Language.Code.Split('-')[0].ToLowerInvariant() switch
    {
        "en" or "es" or "fr" or "pt" or "nl" or "pl" or "lt" or "uk" or "ru" => Get(label).ToLowerInvariant(),
        "tr" => Get(label).Replace('I', 'ı').Replace('İ', 'i').ToLowerInvariant(), // Turkish has an i with and one without a dot.
        _ => Get(label),
    };
}

/// <summary>Marks a text of the setup that the browser receives in the language of the user. Data never has this mark.</summary>
[AttributeUsage(AttributeTargets.Property)]
internal sealed class TranslatedAttribute : Attribute;
