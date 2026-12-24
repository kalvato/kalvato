using Kalvato.Data;

namespace Kalvato.Resources;

/// <summary>A way to look at a list.</summary>
public enum ListViewKind
{
    /// <summary>Rows and columns.</summary>
    Table,

    /// <summary>A card for every record.</summary>
    Cards,

    /// <summary>A column for every choice, with the records as cards.</summary>
    Board,

    /// <summary>A month with the records on their days.</summary>
    Calendar,

    /// <summary>Records below the record they belong to.</summary>
    Tree,
}

/// <summary>A way to look at a list, next to the table.</summary>
/// <param name="Kind">The way.</param>
/// <param name="Path">The value that places a record: the choice of a board, the first day in a calendar, or the parent in a tree.</param>
/// <param name="EndPath">The last day in a calendar.</param>
public sealed record ListViewDefinition(ListViewKind Kind, string? Path = null, string? EndPath = null)
{
    /// <summary>The choices of a board.</summary>
    public IReadOnlyList<Choice>? Choices { get; init; }

    /// <summary>The link to the parent in a tree.</summary>
    internal NavigationModel? Parent { get; init; }
}

/// <summary>A tab above a list, with a condition of its own.</summary>
public sealed class TabDefinition
{
    /// <summary>A short name, used in addresses.</summary>
    public required string Name { get; init; }

    /// <summary>The label.</summary>
    public required string Label { get; init; }

    /// <summary>The name of a Lucide icon.</summary>
    public string? Icon { get; init; }

    /// <summary>The color of the number.</summary>
    public Tone Tone { get; init; }

    /// <summary>Which records it shows. Null for all of them.</summary>
    public Func<KalvatoContext, Filter>? Condition { get; init; }
}
