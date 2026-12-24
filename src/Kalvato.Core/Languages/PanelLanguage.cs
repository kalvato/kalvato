using System.Text.Json;

namespace Kalvato.Languages;

/// <summary>A language of the panel and its translations.</summary>
public sealed class PanelLanguage
{
    private static readonly HashSet<string> RightToLeft = new(["ar", "arc", "ckb", "dv", "fa", "he", "ps", "sd", "ug", "ur", "yi"], StringComparer.OrdinalIgnoreCase);

    internal PanelLanguage(string code, string name, IReadOnlyDictionary<string, string> words) => (Code, Name, Words) = (code, name, words);

    /// <summary>The language tag, for example "fa" or "pt-BR". Dates and numbers follow it too.</summary>
    public string Code { get; }

    /// <summary>The name of the language in that language.</summary>
    public string Name { get; }

    /// <summary>The translations by English text.</summary>
    public IReadOnlyDictionary<string, string> Words { get; }

    /// <summary>True when the text runs from right to left.</summary>
    public bool IsRightToLeft => RightToLeft.Contains(Code.Split('-')[0]);

    internal static PanelLanguage English { get; } = new("en", "English", new Dictionary<string, string>());

    /// <summary>Reads a JSON file with one object: the English text on the left, the translation on the right.</summary>
    internal static PanelLanguage Read(string code, string name, string file)
    {
        var path = File.Exists(file) ? file : Path.Combine(AppContext.BaseDirectory, file);
        if (!File.Exists(path))
        {
            throw new KalvatoConfigurationException($"The translation file '{file}' was not found. Give its path from the folder of the app, and copy it to the output folder.");
        }

        try
        {
            using var stream = File.OpenRead(path);
            return new(code, name, JsonSerializer.Deserialize<Dictionary<string, string>>(stream, new JsonSerializerOptions { ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) ?? []);
        }
        catch (JsonException error)
        {
            throw new KalvatoConfigurationException($"The translation file '{file}' must hold one JSON object with texts. {error.Message}", error);
        }
    }
}
