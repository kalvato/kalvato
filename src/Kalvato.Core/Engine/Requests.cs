using System.Text.Json;
using Kalvato.Data;

namespace Kalvato.Engine;

/// <summary>What a list should show.</summary>
public sealed record ListRequest
{
    /// <summary>Text to look for.</summary>
    public string? Search { get; init; }

    /// <summary>Values of the filters, by filter name.</summary>
    public IReadOnlyDictionary<string, JsonElement>? Filters { get; init; }

    /// <summary>A condition built by the user.</summary>
    public ConditionRequest? Where { get; init; }

    /// <summary>The order.</summary>
    public IReadOnlyList<Sort>? Sort { get; init; }

    /// <summary>True to show only deleted records.</summary>
    public bool Trashed { get; init; }

    /// <summary>A path to group by.</summary>
    public string? GroupBy { get; init; }

    /// <summary>The page, starting at 1.</summary>
    public int Page { get; init; } = 1;

    /// <summary>Rows on a page.</summary>
    public int? PageSize { get; init; }
}

/// <summary>One condition, or several joined by "and" or "or".</summary>
public sealed record ConditionRequest
{
    /// <summary>The conditions, when this is a group.</summary>
    public IReadOnlyList<ConditionRequest>? Items { get; init; }

    /// <summary>True to join the items by "or".</summary>
    public bool Any { get; init; }

    /// <summary>The path of the value.</summary>
    public string? Path { get; init; }

    /// <summary>How to compare.</summary>
    public FilterOperator Operator { get; init; }

    /// <summary>The value, or a list of values.</summary>
    public JsonElement? Value { get; init; }
}

/// <summary>One page of a list.</summary>
/// <param name="Rows">The records.</param>
/// <param name="Total">How many records there are.</param>
/// <param name="HasMore">True when there is another page.</param>
/// <param name="Totals">Totals by column and function.</param>
public sealed record ListResult(IReadOnlyList<RecordResult> Rows, TotalCount Total, bool HasMore, IReadOnlyDictionary<string, IReadOnlyDictionary<string, object?>> Totals);

/// <summary>A number of records.</summary>
/// <param name="Value">The number.</param>
/// <param name="IsExact">False when it is an estimate or the counting stopped early.</param>
public sealed record TotalCount(long Value, bool IsExact);

/// <summary>One record as the user may see it.</summary>
/// <param name="Key">The key, ready for an address.</param>
/// <param name="Title">The name of the record.</param>
/// <param name="Values">The values by column name.</param>
/// <param name="Links">Addresses by column name.</param>
/// <param name="Related">Keys of linked records by column name.</param>
/// <param name="Abilities">What the user can do with this record.</param>
public sealed record RecordResult(
    string Key, string Title, IReadOnlyDictionary<string, object?> Values, IReadOnlyDictionary<string, string>? Links,
    IReadOnlyDictionary<string, string>? Related, IReadOnlyList<string> Abilities)
{
    /// <summary>The value that the list is grouped by.</summary>
    public object? Group { get; init; }

    /// <summary>The color of the row.</summary>
    public Resources.Tone? Tone { get; init; }
}

/// <summary>A record to pick.</summary>
/// <param name="Value">The key.</param>
/// <param name="Label">The name.</param>
public sealed record OptionResult(string Value, string Label);
