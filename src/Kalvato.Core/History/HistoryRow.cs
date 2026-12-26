using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using Kalvato.Data;
using Kalvato.Resources;
using Kalvato.Storage;

namespace Kalvato.History;

/// <summary>What happened to a record.</summary>
public enum HistoryKind
{
    /// <summary>It was added.</summary>
    Created,

    /// <summary>Some of its values or links changed.</summary>
    Updated,

    /// <summary>It was marked as deleted. The row is still in the table.</summary>
    Deleted,

    /// <summary>It came back, or an earlier version of it did.</summary>
    Restored,

    /// <summary>Its row was removed from the table.</summary>
    Removed,
}

/// <summary>One record in one change.</summary>
internal sealed class HistoryRow
{
    /// <summary>The order of changes. The database fills it in.</summary>
    public long Id { get; init; }

    public Guid ChangeId { get; init; }

    /// <summary>The panel that recorded it. Another panel can name its records differently.</summary>
    public string? Panel { get; init; }

    public string? Tenant { get; init; }

    public required string Entity { get; init; }

    public required string Key { get; init; }

    public string? ParentEntity { get; set; }

    public string? ParentKey { get; set; }

    public string? Title { get; set; }

    public HistoryKind Kind { get; set; }

    public Origin Origin { get; init; }

    public string? UserName { get; init; }

    public DateTime CreatedAt { get; init; }

    /// <summary>False when the record had too many linked records to keep all of them.</summary>
    public bool IsComplete { get; set; } = true;

    public HistoryData Data { get; init; } = new();

    public static HistoryRow Read(StoreRow row) => new()
    {
        Id = Convert.ToInt64(row["id"], CultureInfo.InvariantCulture),
        ChangeId = (Guid)row["change_id"]!,
        Panel = row["panel"] as string,
        Tenant = row["tenant"] as string,
        Entity = row.Text("entity"),
        Key = row.Text("record_key"),
        ParentEntity = row["parent_entity"] as string,
        ParentKey = row["parent_key"] as string,
        Title = row["title"] as string,
        Kind = Enum.Parse<HistoryKind>(row.Text("kind")),
        Origin = Enum.TryParse<Origin>(row.Text("origin"), out var origin) ? origin : Origin.System,
        UserName = row["user_name"] as string,
        CreatedAt = row.Time("created_at")!.Value,
        IsComplete = (bool)row["is_complete"]!,
        Data = JsonSerializer.Deserialize<HistoryData>(row.Text("data"), HistoryData.Json)!,
    };

    /// <summary>A table keeps its history when a panel moves from SQL to EF Core, so the name comes from the database.</summary>
    public static string NameOf(EntityModel entity) => entity.Table is not { } table ? entity.Name
        : entity.Schema is null or "" or "public" or "dbo" ? table : $"{entity.Schema}.{table}";

    /// <summary>A key as it fits in an indexed column.</summary>
    public static string KeyOf(string key) => key.Length <= 450 ? key
        : key[..380] + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(key)));
}

/// <summary>The old and new values of a record. A value that is not kept, such as a password, has an empty list.</summary>
internal sealed class HistoryData
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>The old and the new value by path.</summary>
    public Dictionary<string, JsonElement[]> Values { get; init; } = [];

    /// <summary>Keys of linked records by the name of a many-to-many link: first the removed ones, then the added ones.</summary>
    public Dictionary<string, HashSet<string>[]> Links { get; init; } = [];

    public void Set(string path, object? before, object? after)
    {
        var (old, now) = (Element(before), Element(after));
        if (Values.TryGetValue(path, out var known) && known.Length == 2)
        {
            old = known[0];
        }

        if (old.GetRawText() == now.GetRawText())
        {
            Values.Remove(path);
        }
        else
        {
            Values[path] = [old, now];
        }
    }

    public void Hide(string path) => Values[path] = [];

    public void Link(string navigation, string key, bool isAdded)
    {
        if (!Links.TryGetValue(navigation, out var sides))
        {
            Links[navigation] = sides = [[], []];
        }

        // Adding what was just removed changes nothing.
        if (!sides[isAdded ? 0 : 1].Remove(key))
        {
            sides[isAdded ? 1 : 0].Add(key);
        }
    }

    public bool IsEmpty => Values.Count == 0 && Links.Values.All(sides => sides[0].Count + sides[1].Count == 0);

    private static JsonElement Element(object? value) => JsonSerializer.SerializeToElement(ValueCodec.ToJson(value), Json);

    /// <summary>Turns a kept value back into a .NET value.</summary>
    public static bool TryRead(JsonElement json, PropertyModel property, out object? value)
    {
        if (json.ValueKind != JsonValueKind.Array)
        {
            // Null and an empty text are different things for text.
            value = null;
            return json.ValueKind == JsonValueKind.Null || ValueCodec.TryRead(json, property, out value);
        }

        try
        {
            value = json.Deserialize(property.Type, Json);
            return true;
        }
        catch (Exception error) when (error is JsonException or NotSupportedException)
        {
            value = null;
            return false;
        }
    }
}

/// <summary>Decides which values are kept.</summary>
internal static class HistoryRules
{
    /// <summary>The paths of a record that belong in its history.</summary>
    public static IReadOnlyList<string> Paths(EntityModel entity) =>
    [
        .. entity.Properties.Where(property => !property.IsConcurrencyToken || property.IsKey).Select(property => property.Name),
        .. entity.Navigations.Where(navigation => navigation.IsOwned).SelectMany(navigation => navigation.Target.Properties.Select(property => $"{navigation.Name}.{property.Name}")),
    ];

    /// <summary>True for a value that must not be stored twice: a secret, or a file inside the table.</summary>
    public static bool IsHidden(EntityModel entity, ResourceDefinition? resource, string path) =>
        DataPath.TryResolve(entity, path)?.Property is not { } property
        || (!property.IsKey && (property.Type == typeof(byte[]) || Defaults.LooksSecret(property.Name) || resource?.HiddenHistory.Contains(path) == true));
}
