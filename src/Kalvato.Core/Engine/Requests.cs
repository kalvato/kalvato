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

    /// <summary>The name of a tab.</summary>
    public string? Tab { get; init; }

    /// <summary>The part of a board, calendar or tree that is wanted.</summary>
    public ViewPart? Part { get; init; }

    /// <summary>A path to group by.</summary>
    public string? GroupBy { get; init; }

    /// <summary>The page, starting at 1.</summary>
    public int Page { get; init; } = 1;

    /// <summary>Rows on a page.</summary>
    public int? PageSize { get; init; }
}

/// <summary>A part of a list that is not shown as a table.</summary>
public sealed record ViewPart
{
    /// <summary>The way the list is shown.</summary>
    public Resources.ListViewKind Kind { get; init; }

    /// <summary>The choice of a column on a board, or the key of the parent in a tree. Null for records that have none.</summary>
    public JsonElement? Value { get; init; }

    /// <summary>The first day that a calendar shows.</summary>
    public string? From { get; init; }

    /// <summary>The day after the last one that a calendar shows.</summary>
    public string? To { get; init; }
}

/// <summary>Where a record goes in the order of a list.</summary>
public sealed record OrderRequest
{
    /// <summary>The record.</summary>
    public required string Key { get; init; }

    /// <summary>The record that comes right after it.</summary>
    public string? Before { get; init; }

    /// <summary>The record that comes right before it.</summary>
    public string? After { get; init; }

    /// <summary>How many places to move, instead of a neighbor. Below zero is up.</summary>
    public int Step { get; init; }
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

    /// <summary>The first day in a calendar.</summary>
    public object? Start { get; init; }

    /// <summary>The last day in a calendar.</summary>
    public object? End { get; init; }

    /// <summary>How many records are right below this one in a tree.</summary>
    public int? Children { get; init; }

    /// <summary>The color of the row.</summary>
    public Resources.Tone? Tone { get; init; }
}

/// <summary>A record to pick.</summary>
/// <param name="Value">The key.</param>
/// <param name="Label">The name.</param>
public sealed record OptionResult(string Value, string Label);
