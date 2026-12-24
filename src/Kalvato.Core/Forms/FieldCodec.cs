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
        switch (field.Kind)
        {
            case FieldKind.Tags:
                if (json.ValueKind != JsonValueKind.Array)
                {
                    return "This value does not fit.";
                }

                var tags = json.EnumerateArray().Take(1000).Select(item => item.ToString().Trim()).Where(item => item.Length > 0).Distinct().ToList();
                value = type != typeof(string) ? (type == typeof(string[]) ? tags.ToArray() : type.IsAssignableFrom(typeof(List<string>)) ? tags : Activator.CreateInstance(type, tags))
                    : tags.Count == 0 && field.Property.IsNullable ? null
                    : IsJson(field.Property) ? JsonSerializer.Serialize(tags) : string.Join(',', tags.Select(tag => tag.Replace(',', ' ')));
                return null;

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
                    line = field.Kind is FieldKind.Text ? line.Trim() : line;
                    value = line.Length == 0 ? null : line;
                }

                return null;
        }
    }

    /// <summary>Turns a stored value into what the control in the browser expects.</summary>
    public static object? Write(FieldDefinition field, object? value) => value switch
    {
        null => field.HoldsMany || field.Kind == FieldKind.Tags ? Array.Empty<string>() : null,
        IReadOnlyList<RepeaterItem> items => items.Select(item => new Dictionary<string, object?>
        {
            ["key"] = item.Key,
            ["values"] = field.Items!.Fields.ToDictionary(child => child.Name, child => Write(child, item.Values.GetValueOrDefault(child.Name))),
        }).ToList(),
        string text when field.Kind == FieldKind.Tags => ReadTags(text),
        string text when field.Kind == FieldKind.KeyValue => ReadObject(text),
        _ => ValueCodec.ToJson(value),
    };

    /// <summary>The JSON text of a value. Two values are the same when their texts are the same.</summary>
    public static string Text(FieldDefinition field, object? value) => JsonSerializer.Serialize(Write(field, value));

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
