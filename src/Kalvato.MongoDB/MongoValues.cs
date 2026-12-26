using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using Kalvato.Data;
using MongoDB.Bson;

namespace Kalvato.Mongo;

/// <summary>Moves values between .NET and BSON. The column type of a property says how the documents keep it.</summary>
internal static class MongoValues
{
    public const string Array = "json array";
    public const string Json = "json";

    private static readonly JsonSerializerOptions Plain = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>The name of a type, in the words of MongoDB.</summary>
    public static string Kind(BsonValue value) => value.BsonType switch
    {
        BsonType.ObjectId => "objectId",
        BsonType.String => "string",
        BsonType.Int32 => "int",
        BsonType.Int64 => "long",
        BsonType.Double => "double",
        BsonType.Decimal128 => "decimal",
        BsonType.Boolean => "bool",
        BsonType.DateTime => "date",
        BsonType.Binary => value.AsBsonBinaryData.SubType switch
        {
            BsonBinarySubType.UuidStandard => "uuid",
            BsonBinarySubType.UuidLegacy => "legacy uuid",
            _ => "binData",
        },
        _ => Json,
    };

    public static Type? ClrType(string kind) => kind switch
    {
        "objectId" or "string" or Array or Json => typeof(string),
        "int" => typeof(int),
        "long" => typeof(long),
        "double" => typeof(double),
        "decimal" => typeof(decimal),
        "bool" => typeof(bool),
        "date" => typeof(DateTime),
        "uuid" or "legacy uuid" => typeof(Guid),
        "binData" => typeof(byte[]),
        _ => null,
    };

    /// <summary>Turns a value into the type that the documents use.</summary>
    /// <param name="value">The value.</param>
    /// <param name="property">The field. Null for a count.</param>
    /// <param name="isStored">True when the value will be saved, so that one of the wrong type must be refused.</param>
    public static BsonValue ToBson(object? value, PropertyModel? property, bool isStored = false)
    {
        if (value is null)
        {
            return BsonNull.Value;
        }

        var kind = property?.ColumnType;
        if (value is Enum choice)
        {
            value = kind is "int" or "long" or "double" or "decimal" ? Convert.ToInt64(choice, CultureInfo.InvariantCulture) : choice.ToString();
        }

        try
        {
            return kind switch
            {
                "objectId" => ObjectId.TryParse(value.ToString(), out var id) ? id : isStored ? throw new FormatException() : BsonString.Create(value.ToString()),
                "string" => value as string ?? ValueCodec.ToJson(value)?.ToString() ?? "",
                "int" or "long" when value is TimeOnly time => time.Ticks,
                "int" or "long" when value is TimeSpan span => span.Ticks,
                "int" when Convert.ToInt64(value, CultureInfo.InvariantCulture) is var number => number is >= int.MinValue and <= int.MaxValue ? new BsonInt32((int)number) : new BsonInt64(number),
                "long" => Convert.ToInt64(value, CultureInfo.InvariantCulture),
                "double" => Convert.ToDouble(value, CultureInfo.InvariantCulture),
                "decimal" => new BsonDecimal128(Convert.ToDecimal(value, CultureInfo.InvariantCulture)),
                "uuid" when value is Guid id => new BsonBinaryData(id, GuidRepresentation.Standard),
                "legacy uuid" when value is Guid id => new BsonBinaryData(id, GuidRepresentation.CSharpLegacy),
                Array when isStored => new BsonArray(JsonSerializer.Deserialize<List<JsonElement>>((string)value)!.Select(FromJson)),
                _ => FromClr(value),
            };
        }
        catch (Exception error) when (error is FormatException or OverflowException or InvalidCastException or JsonException)
        {
            throw new KalvatoException(FailureReason.Invalid, "The database refused a value.");
        }
    }

    /// <summary>Turns a .NET value into BSON when nothing says how the documents keep it.</summary>
    public static BsonValue FromClr(object? value) => value switch
    {
        null => BsonNull.Value,
        BsonValue bson => bson,
        string text => text,
        bool flag => flag,
        int or short or byte => Convert.ToInt32(value, CultureInfo.InvariantCulture),
        long number => number,
        double or float => Convert.ToDouble(value, CultureInfo.InvariantCulture),
        decimal number => new BsonDecimal128(number),
        Guid id => new BsonBinaryData(id, GuidRepresentation.Standard),
        byte[] bytes => new BsonBinaryData(bytes),
        DateTime { Kind: DateTimeKind.Local } time => new BsonDateTime(time.ToUniversalTime()),
        DateTime time => new BsonDateTime(DateTime.SpecifyKind(time, DateTimeKind.Utc)),
        DateTimeOffset time => new BsonDateTime(time.UtcDateTime),
        DateOnly date => new BsonDateTime(date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc)),
        _ => ValueCodec.ToJson(value)?.ToString() ?? "",
    };

    /// <summary>Reads a value as the type of its property.</summary>
    public static object? Read(BsonValue? value, Type type)
    {
        var plain = ToClr(value);
        return plain switch
        {
            long ticks when type == typeof(TimeOnly) => ticks is >= 0 and < TimeSpan.TicksPerDay ? new TimeOnly(ticks) : null,
            long ticks when type == typeof(TimeSpan) => new TimeSpan(ticks),
            string text when type == typeof(TimeSpan) => TimeSpan.TryParse(text, CultureInfo.InvariantCulture, out var span) ? span : null,
            bool flag when type == typeof(string) => flag ? "true" : "false",
            DateTime time when type == typeof(string) => ValueCodec.ToJson(time),
            _ when plain is not null && !type.IsInstanceOfType(plain) && plain is byte[] && type != typeof(Guid) => null,
            Guid when type != typeof(Guid) && type != typeof(string) && type != typeof(object) => null,
            _ => DatabaseValue.Read(plain, type),
        };
    }

    public static object? ToClr(BsonValue? value) => value switch
    {
        null or BsonNull or BsonUndefined => null,
        BsonString text => text.Value,
        BsonObjectId id => id.Value.ToString(),
        BsonInt32 number => number.Value,
        BsonInt64 number => number.Value,
        BsonDouble number => number.Value,
        BsonDecimal128 number => ToDecimal(number.Value),
        BsonBoolean flag => flag.Value,
        BsonDateTime { IsValidDateTime: true } time => time.ToUniversalTime(),
        BsonBinaryData { SubType: BsonBinarySubType.UuidStandard } id => id.ToGuid(GuidRepresentation.Standard),
        BsonBinaryData { SubType: BsonBinarySubType.UuidLegacy } id => id.ToGuid(GuidRepresentation.CSharpLegacy),
        BsonBinaryData bytes => bytes.Bytes,
        _ => JsonSerializer.Serialize(ToPlain(value), Plain),
    };

    /// <summary>MongoDB can hold more digits than .NET, for example in an average.</summary>
    private static object? ToDecimal(Decimal128 value) =>
        decimal.TryParse(value.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var number) ? number : null;

    private static object? ToPlain(BsonValue value) => value switch
    {
        BsonDocument document => document.Elements.GroupBy(element => element.Name).ToDictionary(group => group.Key, group => ToPlain(group.Last().Value)),
        BsonArray list => list.Select(ToPlain).ToList(),
        BsonNull or BsonString or BsonObjectId or BsonInt32 or BsonInt64 or BsonBoolean or BsonDateTime { IsValidDateTime: true } or BsonBinaryData => ToClr(value),
        BsonDouble number => double.IsFinite(number.Value) ? number.Value : number.ToString(),
        BsonDecimal128 number => ToDecimal(number.Value) ?? number.ToString(),
        _ => value.ToString(),
    };

    private static BsonValue FromJson(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString()!,
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.Null => BsonNull.Value,
        JsonValueKind.Number when value.TryGetInt32(out var number) => number,
        JsonValueKind.Number when value.TryGetInt64(out var number) => number,
        JsonValueKind.Number => value.GetDouble(),
        _ => throw new FormatException(),
    };
}
