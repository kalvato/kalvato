using System.Text;
using System.Text.Json;
using Kalvato.Engine;
using Kalvato.Resources;

namespace Kalvato.Testing;

/// <summary>
/// The list, the forms and the actions of one resource. Values are written like in the browser: an object with the names of the fields,
/// the key of a linked record, a list of keys for many of them, and for rows inside a form a list of <c>new { key, values = new { … } }</c>.
/// </summary>
public sealed class ResourceTest
{
    private readonly PanelTest _panel;
    private readonly string _name;
    private readonly string? _parent;
    private readonly string? _relation;

    internal ResourceTest(PanelTest panel, string name, string? parent, string? relation) => (_panel, _name, _parent, _relation) = (panel, name, parent, relation);

    /// <summary>The linked records of one record, for example the lines of an order.</summary>
    /// <param name="key">The key of the record.</param>
    /// <param name="relation">The name of the relation in the address, for example "lines".</param>
    public ResourceTest Related(string key, string relation) =>
        _relation is null ? new(_panel, _name, key, relation) : throw new InvalidOperationException("Linked records have no linked records of their own here. Open their own resource instead.");

    /// <summary>Loads a page of the list.</summary>
    public Task<ListResult> ListAsync(ListRequest? request = null, CancellationToken cancellationToken = default) =>
        RunAsync((engine, context, view) => engine.ListAsync(context, view, request ?? new()), cancellationToken);

    /// <summary>Loads the first page of the list for a text in the search box.</summary>
    public Task<ListResult> SearchAsync(string text, CancellationToken cancellationToken = default) => ListAsync(new() { Search = text }, cancellationToken);

    /// <summary>Loads the list with filters, for example <c>new { Status = "Paid" }</c>.</summary>
    public Task<ListResult> FilterAsync(object filters, CancellationToken cancellationToken = default) => ListAsync(new() { Filters = Values(filters) }, cancellationToken);

    /// <summary>Loads the page of one record.</summary>
    public Task<RecordResult> GetAsync(string key, CancellationToken cancellationToken = default) => RunAsync((engine, context, view) => engine.GetAsync(context, view, key), cancellationToken);

    /// <summary>Describes what this user gets: the columns, the filters, the actions and what the user may do.</summary>
    public Task<ResourceSchema> DescribeAsync(CancellationToken cancellationToken = default) => RunAsync((engine, context, view) => engine.DescribeAsync(context, view), cancellationToken);

    /// <summary>Says whether this user may do something with the records of this resource. Rules of single records are not part of the answer.</summary>
    public Task<bool> CanAsync(Ability ability, CancellationToken cancellationToken = default) =>
        RunAsync((engine, context, view) => engine.CanAsync(context, view.Resource, ability), cancellationToken);

    /// <summary>Opens the form, with the fields that this user sees and their values.</summary>
    /// <param name="key">The key of the record, or null for a new one.</param>
    /// <param name="values">What the user has typed so far. Fields that depend on it change with it.</param>
    /// <param name="cancellationToken">Stops the work.</param>
    public Task<FormSchema> FormAsync(string? key = null, object? values = null, CancellationToken cancellationToken = default) =>
        RunAsync((engine, context, view) => engine.FormAsync(context, view, new() { Key = key, Values = values is null ? null : Values(values) }), cancellationToken);

    /// <summary>Saves a new record and returns its key. When a value is wrong, <see cref="KalvatoException.Errors"/> names the fields.</summary>
    public Task<string> CreateAsync(object values, CancellationToken cancellationToken = default) => SaveAsync(null, values, cancellationToken);

    /// <summary>Changes the given values of a record.</summary>
    public Task UpdateAsync(string key, object values, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(key);
        return SaveAsync(key, values, cancellationToken);
    }

    /// <summary>Deletes records.</summary>
    public Task<BulkResult> DeleteAsync(params string[] keys) => ChangeAsync(Ability.Delete, keys);

    /// <summary>Brings back records from the trash.</summary>
    public Task<BulkResult> RestoreAsync(params string[] keys) => ChangeAsync(Ability.Restore, keys);

    /// <summary>Removes records from the trash for good.</summary>
    public Task<BulkResult> ForceDeleteAsync(params string[] keys) => ChangeAsync(Ability.ForceDelete, keys);

    /// <summary>Runs an action.</summary>
    /// <param name="action">The name of the action.</param>
    /// <param name="keys">The records that the user selected.</param>
    /// <param name="values">What the user typed into the form of the action.</param>
    /// <param name="cancellationToken">Stops the work.</param>
    public Task<BulkResult> RunAsync(string action, IReadOnlyList<string>? keys = null, object? values = null, CancellationToken cancellationToken = default) =>
        RunAsync((engine, context, view) => engine.RunActionAsync(context, view, action, new() { Keys = keys, Values = values is null ? null : Values(values) }), cancellationToken);

    /// <summary>Exports the list as CSV text.</summary>
    public Task<string> ExportAsync(ListRequest? request = null, CancellationToken cancellationToken = default) => RunAsync(async (engine, context, view) =>
    {
        using var output = new MemoryStream();
        await engine.ExportAsync(context, view, new() { List = request }, output);
        return Encoding.UTF8.GetString(output.ToArray()).TrimStart('\uFEFF');
    }, cancellationToken);

    private Task<BulkResult> ChangeAsync(Ability ability, string[] keys) => RunAsync((engine, context, view) => engine.ChangeAsync(context, view, ability, new() { Keys = keys }), default);

    private Task<string> SaveAsync(string? key, object values, CancellationToken cancellationToken) =>
        RunAsync((engine, context, view) => engine.SaveAsync(context, view, key, new() { Values = Values(values) }), cancellationToken);

    private Task<T> RunAsync<T>(Func<PanelEngine, KalvatoContext, ResourceView, Task<T>> work, CancellationToken cancellationToken) =>
        _panel.RunAsync(async (engine, context) => await work(engine, context, await engine.OpenAsync(context, _name, _parent, _relation)), cancellationToken);

    private static Dictionary<string, JsonElement> Values(object values)
    {
        ArgumentNullException.ThrowIfNull(values);
        return JsonSerializer.SerializeToElement(values).EnumerateObject().ToDictionary(item => item.Name, item => item.Value);
    }
}
