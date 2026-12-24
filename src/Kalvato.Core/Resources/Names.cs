using System.Text;

namespace Kalvato.Resources;

/// <summary>Turns code and database names into text for people.</summary>
public static class Names
{
    /// <summary>Turns "OrderLine", "order_line" or "HTMLPage" into separate lower-case words.</summary>
    public static IReadOnlyList<string> Words(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        var words = new List<string>();
        var word = new StringBuilder();
        for (var index = 0; index < name.Length; index++)
        {
            var letter = name[index];
            if (!char.IsLetterOrDigit(letter))
            {
                Flush();
                continue;
            }

            var startsWord = char.IsUpper(letter) && index > 0
                && (!char.IsUpper(name[index - 1]) || (index + 1 < name.Length && char.IsLower(name[index + 1])));
            if (startsWord)
            {
                Flush();
            }

            word.Append(letter);
        }

        Flush();
        return words;

        void Flush()
        {
            if (word.Length > 0)
            {
                var text = word.ToString();
                words.Add(text.Length > 1 && text.All(char.IsUpper) && text.Length <= 4 && name.Any(char.IsLower) ? text : text.ToLowerInvariant());
                word.Clear();
            }
        }
    }

    /// <summary>Turns "OrderLine" into "Order line". A trailing "Id" is dropped.</summary>
    public static string Label(string name)
    {
        var words = Words(name).ToList();
        if (words.Count > 1 && words[^1].Equals("id", StringComparison.OrdinalIgnoreCase))
        {
            words.RemoveAt(words.Count - 1);
        }

        var text = string.Join(' ', words);
        return text.Equals("id", StringComparison.OrdinalIgnoreCase) ? "ID" : text.Length == 0 ? name : char.ToUpperInvariant(text[0]) + text[1..];
    }

    /// <summary>Turns "OrderLines" into "order-lines".</summary>
    public static string Slug(string name) => string.Join('-', Words(name)).ToLowerInvariant();

    /// <summary>Turns "order_line" into "OrderLine".</summary>
    public static string Pascal(string name)
    {
        var text = string.Concat(Words(name).Select(word => char.ToUpperInvariant(word[0]) + word[1..].ToLowerInvariant()));
        return text.Length == 0 ? "Value" : char.IsDigit(text[0]) ? "_" + text : text;
    }

    /// <summary>Returns the English plural of the last word.</summary>
    public static string Plural(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Length < 2 || !char.IsLetter(text[^1]))
        {
            return text;
        }

        if (Irregular.FirstOrDefault(pair => text.EndsWith(pair.One, StringComparison.OrdinalIgnoreCase)) is { One: not null } irregular)
        {
            return text[..^(irregular.One.Length - 1)] + irregular.Many[1..];
        }

        if (Unchanged.Any(word => text.EndsWith(word, StringComparison.OrdinalIgnoreCase)))
        {
            return text;
        }

        if (text[^1] == 'y' && !"aeiou".Contains(char.ToLowerInvariant(text[^2])))
        {
            return text[..^1] + "ies";
        }

        return text.EndsWith('s') || text.EndsWith('x') || text.EndsWith('z') || text.EndsWith("ch", StringComparison.Ordinal) || text.EndsWith("sh", StringComparison.Ordinal)
            ? text + "es"
            : text + "s";
    }

    /// <summary>Returns the English singular of the last word.</summary>
    public static string Singular(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (Irregular.FirstOrDefault(pair => text.EndsWith(pair.Many, StringComparison.OrdinalIgnoreCase)) is { Many: not null } irregular)
        {
            return text[..^(irregular.Many.Length - 1)] + irregular.One[1..];
        }

        if (text.Length < 4 || !text.EndsWith('s') || Unchanged.Any(word => text.EndsWith(word, StringComparison.OrdinalIgnoreCase))
            || text.EndsWith("ss", StringComparison.Ordinal) || text.EndsWith("us", StringComparison.Ordinal) || text.EndsWith("is", StringComparison.Ordinal))
        {
            return text;
        }

        if (text.EndsWith("ies", StringComparison.Ordinal))
        {
            return text[..^3] + "y";
        }

        string[] endings = ["sses", "xes", "ches", "shes", "zzes", "uses"];
        return endings.Any(ending => text.EndsWith(ending, StringComparison.Ordinal)) ? text[..^2] : text[..^1];
    }

    private static readonly (string One, string Many)[] Irregular =
        [("person", "people"), ("child", "children"), ("woman", "women"), ("man", "men")];

    private static readonly string[] Unchanged = ["news", "series", "species", "equipment", "information", "data", "settings", "status history"];
}
