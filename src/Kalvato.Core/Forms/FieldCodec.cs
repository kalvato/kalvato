using System.Text.Json;
using System.Text.Json.Nodes;
using Kalvato.Data;

namespace Kalvato.Forms;

/// <summary>Turns field values into JSON and back.</summary>
internal static class FieldCodec
{
    /// <summary>A value that the browser received for a finished upload starts with this.</summary>
    public const string UploadPrefix = "upload:";

    /// <summary>Reads a value. Returns a message when it does not fit.</summary>
    public static string? Read(FieldDefinition field, JsonElement json, out object? value)
    {
        value = null;
        if (json.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            value = field.HoldsMany ? Array.Empty<string>() : null;
            return null;
        }

        if (field.Navigation is { } navigation)
        {
            if (field.HoldsMany)
            {
                if (json.ValueKind != JsonValueKind.Array)
                {
                    return "Pick from the list.";
                }

                var keys = json.EnumerateArray().Take(1000).Select(item => item.ToString()).Distinct().ToList();
                value = keys;
                return keys.TrueForAll(key => ValueCodec.ReadKey(navigation.Target, key) is not null) ? null : "Pick from the list.";
            }

            var text = json.ToString();
            value = text.Length == 0 ? null : text;
            return text.Length == 0 || ValueCodec.ReadKey(navigation.Target, text) is not null ? null : "Pick from the list.";
        }

        var type = field.Property!.Type;
        if (field.HoldsTexts)
        {
            if (json.ValueKind != JsonValueKind.Array)
            {
                return "This value does not fit.";
            }

            value = StoreTexts(field, [.. json.EnumerateArray().Take(1000).Select(item => item.ToString().Trim()).Where(item => item.Length > 0).Distinct()]);
            return null;
        }

        switch (field.Kind)
        {
            case FieldKind.Month:
                if (json.ToString() is not { Length: >= 7 } month
                    || !DateOnly.TryParseExact(month[..7] + "-01", "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out _))
                {
                    return json.ToString().Length == 0 ? null : "Pick a month and a year.";
                }

                return ValueCodec.TryRead(type == typeof(string) ? month[..7] : month[..7] + "-01", field.Property, out value) ? null : "Pick a month and a year.";

            case FieldKind.KeyValue:
                if (json.ValueKind != JsonValueKind.Object)
                {
                    return "This value does not fit.";
                }

                value = json.EnumerateObject().Any() || !field.Property.IsNullable ? json.GetRawText() : null;
                return null;

            case FieldKind.Code when field.Language == "json" && json.ValueKind == JsonValueKind.String && json.GetString() is { Length: > 0 } code:
                try
                {
                    using var parsed = JsonDocument.Parse(code);
                    value = code;
                    return null;
                }
                catch (JsonException)
                {
                    return "This is not valid JSON.";
                }

            default:
                if (!ValueCodec.TryRead(json, field.Property, out value))
                {
                    return Defaults(type);
                }

                if (value is string line)
                {
                    line = field.Kind is FieldKind.Text or FieldKind.Email or FieldKind.Url or FieldKind.Phone ? line.Trim() : line;
                    value = line.Length == 0 ? null : line;
                }

                return null;
        }
    }

    /// <summary>Turns a stored value into what the control in the browser expects.</summary>
    public static object? Write(FieldDefinition field, object? value) => value switch
    {
        // Not even the stored form of a password leaves the server.
        _ when field.Kind == FieldKind.Password => null,
        null => field.HoldsMany || field.HoldsTexts || field.Kind == FieldKind.Blocks ? Array.Empty<string>() : null,
        IReadOnlyList<RepeaterItem> items => items.Select(item => new Dictionary<string, object?>
        {
            ["key"] = item.Key,
            ["values"] = field.Items!.Fields.ToDictionary(child => child.Name, child => Write(child, item.Values.GetValueOrDefault(child.Name))),
        }).ToList(),
        string text when field.HoldsTexts => ReadTags(text),
        string text when field.Kind == FieldKind.Blocks => ReadBlocks(text),
        string text when field.Kind == FieldKind.KeyValue => ReadObject(text),
        _ => ValueCodec.ToJson(value),
    };

    /// <summary>The JSON text of a value. Two values are the same when their texts are the same.</summary>
    public static string Text(FieldDefinition field, object? value) => JsonSerializer.Serialize(field.Kind == FieldKind.Password ? value : Write(field, value));

    /// <summary>The texts in a stored value.</summary>
    public static IReadOnlyList<string> Texts(object? value) => value switch
    {
        null => [],
        string text => ReadTags(text),
        IEnumerable<string> list => [.. list],
        _ => [],
    };

    /// <summary>Turns texts into what the property holds.</summary>
    public static object? StoreTexts(FieldDefinition field, List<string> texts)
    {
        var type = field.Property!.Type;
        return type != typeof(string) ? (type == typeof(string[]) ? texts.ToArray() : type.IsAssignableFrom(typeof(List<string>)) ? texts : Activator.CreateInstance(type, texts))
            : texts.Count == 0 && field.Property.IsNullable ? null
            : IsJson(field.Property) ? JsonSerializer.Serialize(texts) : string.Join(',', texts.Select(text => text.Replace(',', ' ')));
    }

    internal static JsonArray ReadBlocks(string text)
    {
        try
        {
            return JsonNode.Parse(text) as JsonArray ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    internal static IReadOnlyList<string> ReadTags(string text)
    {
        if (text.StartsWith('['))
        {
            try
            {
                return JsonSerializer.Deserialize<List<string>>(text) ?? [];
            }
            catch (JsonException)
            {
                // It is ordinary text that starts with a bracket.
            }
        }

        return text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    internal static JsonNode ReadObject(string text)
    {
        try
        {
            return JsonNode.Parse(text) as JsonObject ?? [];
        }
        catch (JsonException)
        {
            return new JsonObject();
        }
    }

    private static bool IsJson(PropertyModel property) => Resources.Defaults.IsJson(property);

    private static string Defaults(Type type) =>
        Resources.Defaults.IsWholeNumber(type) ? "Enter a whole number."
        : Resources.Defaults.IsNumber(type) ? "Enter a number."
        : Resources.Defaults.IsDate(type) ? "Enter a date."
        : type == typeof(TimeOnly) || type == typeof(TimeSpan) ? "Enter a time."
        : type.IsEnum ? "Pick from the list."
        : "This value does not fit.";
}
