using System.Text.Json;
using Kalvato.Data;
using Kalvato.Forms;
using Kalvato.Languages;
using Kalvato.Resources;

namespace Kalvato.Engine;

/// <summary>Asks for a form, or for its state after a change.</summary>
public sealed record FormRequest
{
    /// <summary>The record to change. Null to add one.</summary>
    public string? Key { get; init; }

    /// <summary>The record to copy into a new one.</summary>
    public string? CopyOf { get; init; }

    /// <summary>The action whose form is wanted, instead of the form of the resource.</summary>
    public string? Action { get; init; }

    /// <summary>The repeater whose inner form is wanted.</summary>
    public string? Nested { get; init; }

    /// <summary>The values that the user has filled in so far.</summary>
    public IReadOnlyDictionary<string, JsonElement>? Values { get; init; }

    /// <summary>The field that just changed.</summary>
    public string? Changed { get; init; }

    /// <summary>For options: the field.</summary>
    public string? Field { get; init; }

    /// <summary>For options: text to look for.</summary>
    public string? Search { get; init; }

    /// <summary>For options: returns only these, to show the names of picked records.</summary>
    public IReadOnlyList<string>? Keys { get; init; }
}

/// <summary>A field that a file is uploaded for.</summary>
/// <param name="Field">The field.</param>
/// <param name="Extensions">The allowed file extensions.</param>
/// <param name="Purpose">What the upload is signed for.</param>
public sealed record UploadTarget(FieldDefinition Field, IReadOnlyList<string> Extensions, string Purpose);

/// <summary>Values to save.</summary>
public sealed record SaveRequest
{
    /// <summary>The values that the user changed.</summary>
    public IReadOnlyDictionary<string, JsonElement> Values { get; init; } = new Dictionary<string, JsonElement>();

    /// <summary>The values that were in the form when it opened. They show whether someone else changed the same field.</summary>
    public IReadOnlyDictionary<string, JsonElement>? Original { get; init; }
}

/// <summary>Runs something on several records.</summary>
public sealed record BulkRequest
{
    /// <summary>The keys of the records.</summary>
    public IReadOnlyList<string>? Keys { get; init; }

    /// <summary>Runs on every record of this list instead.</summary>
    public ListRequest? All { get; init; }

    /// <summary>What the user filled in.</summary>
    public IReadOnlyDictionary<string, JsonElement>? Values { get; init; }
}

/// <summary>What happened to several records.</summary>
/// <param name="Changed">How many records were changed.</param>
/// <param name="Skipped">How many records the user may not change this way.</param>
/// <param name="Result">What the browser does next.</param>
public sealed record BulkResult(int Changed, int Skipped, Actions.ActionResult? Result = null);

/// <summary>A form as this user may see it, with its values.</summary>
public sealed record FormSchema
{
    /// <summary>How the fields are placed. Fields that are not in <see cref="Fields"/> are not shown.</summary>
    public required LayoutNode Layout { get; init; }

    /// <summary>The visible fields.</summary>
    public required IReadOnlyList<FieldSchema> Fields { get; init; }

    /// <summary>The values by field name.</summary>
    public required IReadOnlyDictionary<string, object?> Values { get; init; }

    /// <summary>The fields that other fields depend on. The browser asks for a new state when one of them changes.</summary>
    public required IReadOnlyList<string> Live { get; init; }
}

/// <summary>A kind of block that can be added to a page.</summary>
/// <param name="Name">The name that is stored.</param>
/// <param name="Label">The label.</param>
/// <param name="Icon">The name of a Lucide icon.</param>
/// <param name="Form">The fields, with the values of a new block.</param>
public sealed record BlockSchema(string Name, [property: Translated] string Label, string? Icon, FormSchema Form);

/// <summary>One field as this user may see it.</summary>
public sealed record FieldSchema
{
    /// <summary>The name.</summary>
    public required string Name { get; init; }

    /// <summary>The label.</summary>
    [Translated]
    public required string Label { get; init; }

    /// <summary>The control.</summary>
    public required FieldKind Kind { get; init; }

    /// <summary>The type of the value.</summary>
    public required string Type { get; init; }

    /// <summary>A short explanation.</summary>
    [Translated]
    public string? Help { get; init; }

    /// <summary>Example text.</summary>
    [Translated]
    public string? Placeholder { get; init; }

    /// <summary>Text before the value.</summary>
    [Translated]
    public string? Prefix { get; init; }

    /// <summary>Text after the value.</summary>
    [Translated]
    public string? Suffix { get; init; }

    /// <summary>The currency code.</summary>
    public string? Currency { get; init; }

    /// <summary>Digits after the decimal point.</summary>
    public int? Decimals { get; init; }

    /// <summary>The values to pick from.</summary>
    public IReadOnlyList<Choice>? Choices { get; init; }

    /// <summary>True when there must be a value.</summary>
    public bool Required { get; init; }

    /// <summary>True when the value cannot be changed.</summary>
    public bool ReadOnly { get; init; }

    /// <summary>The longest text.</summary>
    public int? MaxLength { get; init; }

    /// <summary>The shortest text.</summary>
    public int? MinLength { get; init; }

    /// <summary>The distance between two numbers.</summary>
    public decimal? Step { get; init; }

    /// <summary>The shape of the text.</summary>
    public string? Mask { get; init; }

    /// <summary>Texts to choose from while typing.</summary>
    public IReadOnlyList<string>? Suggestions { get; init; }

    /// <summary>True when a button copies the value.</summary>
    public bool Copyable { get; init; }

    /// <summary>True when the form opens with the cursor in this field.</summary>
    public bool Focus { get; init; }

    /// <summary>True when a password is stored already.</summary>
    public bool Saved { get; init; }

    /// <summary>The lowest number.</summary>
    public decimal? Min { get; init; }

    /// <summary>The highest number.</summary>
    public decimal? Max { get; init; }

    /// <summary>How many columns the field takes.</summary>
    public int Span { get; init; }

    /// <summary>The language of a code field.</summary>
    public string? Language { get; init; }

    /// <summary>True when several values can be picked.</summary>
    public bool Many { get; init; }

    /// <summary>True when the options come from the server.</summary>
    public bool Linked { get; init; }

    /// <summary>The resource whose form adds a new option.</summary>
    public string? CreatesIn { get; init; }

    /// <summary>The allowed file extensions.</summary>
    public IReadOnlyList<string>? Extensions { get; init; }

    /// <summary>The largest upload in bytes.</summary>
    public long? MaxBytes { get; init; }

    /// <summary>The name of a control that a plugin registered in the browser.</summary>
    public string? Component { get; init; }

    /// <summary>True when a date and time is a point in time, shown in the time zone of the reader.</summary>
    public bool Utc { get; init; }

    /// <summary>The form of each record in a repeater.</summary>
    public FormSchema? Items { get; init; }

    /// <summary>The kinds of blocks that can be added.</summary>
    public IReadOnlyList<BlockSchema>? Blocks { get; init; }

    /// <summary>True when the records of a repeater can be moved up and down.</summary>
    public bool Ordered { get; init; }

    /// <summary>The fewest records, files or choices.</summary>
    public int? MinItems { get; init; }

    /// <summary>The most records, files or choices.</summary>
    public int? MaxItems { get; init; }
}
