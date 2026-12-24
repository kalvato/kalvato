using Kalvato.Data;
using Kalvato.Forms;
using Kalvato.Languages;
using Kalvato.Resources;

namespace Kalvato.Actions;

/// <summary>Where the button of an action is shown.</summary>
[Flags]
public enum ActionPlace
{
    /// <summary>In the menu of a row.</summary>
    Row = 1,

    /// <summary>On the page of a record.</summary>
    Page = 2,

    /// <summary>Above the list, for the selected rows.</summary>
    Bulk = 4,

    /// <summary>Above the list. The action does not need a record.</summary>
    List = 8,
}

/// <summary>A button that runs C# code.</summary>
public sealed class ActionDefinition
{
    /// <summary>The name used in addresses.</summary>
    public required string Name { get; init; }

    /// <summary>The text on the button.</summary>
    public required string Label { get; set; }

    /// <summary>The name of a Lucide icon.</summary>
    public string? Icon { get; internal set; }

    /// <summary>The color of the button.</summary>
    public Tone Tone { get; internal set; }

    /// <summary>Where the button is shown.</summary>
    public ActionPlace Places { get; internal set; } = ActionPlace.Row | ActionPlace.Page | ActionPlace.Bulk;

    /// <summary>A question to answer before the action runs.</summary>
    public string? Confirm { get; internal set; }

    /// <summary>What the user fills in before the action runs.</summary>
    public FormDefinition? Form { get; internal set; }

    /// <summary>True when agents may run the action.</summary>
    public bool InAgents { get; internal set; }

    internal List<AccessRule> Rules { get; } = [];

    internal RecordRule? Condition { get; set; }

    internal Func<ActionRun, Task<ActionResult?>>? Run { get; set; }

    internal bool NeedsRecord => (Places & ActionPlace.List) == 0;
}

/// <summary>What the browser does after an action.</summary>
public sealed record ActionResult
{
    /// <summary>A message for the user.</summary>
    [Translated]
    public string? Message { get; init; }

    /// <summary>The color of the message.</summary>
    public Tone Tone { get; init; } = Tone.Success;

    /// <summary>A page to open. A path without a slash at the start is inside the panel, for example "orders/12".</summary>
    public string? Open { get; init; }

    /// <summary>A file to save.</summary>
    public ActionFile? File { get; init; }

    /// <summary>Shows a message.</summary>
    public static ActionResult Success(string message) => new() { Message = message };

    /// <summary>Shows a message that needs attention.</summary>
    public static ActionResult Warning(string message) => new() { Message = message, Tone = Tone.Warning };

    /// <summary>Opens a page.</summary>
    public static ActionResult OpenPage(string address) => new() { Open = address };

    /// <summary>Saves a file on the user's computer.</summary>
    public static ActionResult Download(string name, string contentType, byte[] content) => new() { File = new(name, contentType, content) };
}

/// <summary>A small file made by an action.</summary>
/// <param name="Name">The file name.</param>
/// <param name="ContentType">The type, for example "application/pdf".</param>
/// <param name="Content">The content.</param>
public sealed record ActionFile(string Name, string ContentType, byte[] Content);

/// <summary>One run of an action, before the types are known.</summary>
internal sealed record ActionRun(KalvatoContext Context, IDataSession Session, FormState? Input, IReadOnlyList<ActionRow> Rows);

/// <summary>One record that an action runs on.</summary>
internal sealed record ActionRow(string Key, FormState State, Func<Task> SaveAsync, Func<Task> DeleteAsync);
