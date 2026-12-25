using System.Data.Common;
using Kalvato.Actions;
using Kalvato.Data;
using Kalvato.Languages;
using Kalvato.Resources;

namespace Kalvato.Engine;

/// <summary>A record that was found.</summary>
/// <param name="Key">The key.</param>
/// <param name="Title">The name of the record.</param>
/// <param name="Detail">Another value that matched, for example an email address.</param>
public sealed record SearchHit(string Key, string Title, string? Detail);

/// <summary>Records of one resource that were found.</summary>
public sealed record SearchGroup(string Resource, [property: Translated] string Label, string? Icon, IReadOnlyList<SearchHit> Hits);

/// <summary>What was found in every resource.</summary>
/// <param name="Groups">The records.</param>
/// <param name="IsComplete">False when a table took too long and was left out.</param>
public sealed record SearchResult(IReadOnlyList<SearchGroup> Groups, bool IsComplete);

/// <summary>Something that a user can start from anywhere.</summary>
/// <param name="Resource">The list that it belongs to.</param>
/// <param name="ResourceLabel">The label of the list.</param>
/// <param name="Name">The name of the action. Null adds a record.</param>
/// <param name="Label">The label of the action, or of one record.</param>
/// <param name="Icon">The name of a Lucide icon.</param>
public sealed record SearchCommand(string Resource, [property: Translated] string ResourceLabel, string? Name, [property: Translated] string Label, string? Icon);

public sealed partial class PanelEngine
{
    private const int HitsPerResource = 5;

    /// <summary>The longest time that one table may take.</summary>
    internal TimeSpan SearchTime { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>Finds records by the start of their name first, then by any searchable text of their own table.</summary>
    /// <param name="context">Who is asking.</param>
    /// <param name="text">What to look for.</param>
    public async Task<SearchResult> SearchAsync(KalvatoContext context, string? text)
    {
        ArgumentNullException.ThrowIfNull(context);
        text = text?.Trim() ?? "";
        if (text.Length == 0)
        {
            return new SearchResult([], true);
        }

        text = text[..Math.Min(text.Length, 200)];
        var groups = new List<SearchGroup>();
        var isComplete = true;
        foreach (var resource in (await ResourcesAsync(context)).Where(resource => resource is { InSearch: true, Entity.Key.Count: > 0 }))
        {
            using var limit = new CancellationTokenSource(SearchTime);
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(context.CancellationToken, limit.Token);
            try
            {
                var hits = await SearchAsync(context, resource, text, stop.Token);
                if (hits.Count > 0)
                {
                    groups.Add(new SearchGroup(resource.Name, resource.PluralLabel, resource.Icon ?? "table-2", hits));
                }
            }
            catch (Exception error) when (stop.IsCancellationRequested && !context.CancellationToken.IsCancellationRequested && error is OperationCanceledException or DbException or InvalidOperationException)
            {
                // One slow table must not hold up the others.
                isComplete = false;
            }
        }

        return new SearchResult(groups, isComplete);
    }

    /// <summary>Returns what a user can start from anywhere: adding a record, and the actions of a list.</summary>
    public async Task<IReadOnlyList<SearchCommand>> CommandsAsync(KalvatoContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var commands = new List<SearchCommand>();
        foreach (var resource in (await ResourcesAsync(context)).Where(resource => resource is { InSearch: true, IsSingle: false }))
        {
            if (Supports(resource, Ability.Create) && await CanAsync(context, resource, Ability.Create))
            {
                commands.Add(new SearchCommand(resource.Name, resource.PluralLabel, null, resource.Label, "plus"));
            }

            foreach (var action in resource.Actions.Where(action => action.Places.HasFlag(ActionPlace.List)))
            {
                if (await CanRunAsync(context, action))
                {
                    commands.Add(new SearchCommand(resource.Name, resource.PluralLabel, action.Name, action.Label, action.Icon));
                }
            }
        }

        return commands;
    }

    private async Task<IReadOnlyList<SearchHit>> SearchAsync(KalvatoContext context, ResourceDefinition resource, string text, CancellationToken stop)
    {
        var entity = resource.Entity;
        var title = DataPath.Resolve(entity, resource.TitlePath);
        var searched = new List<DataPath>();

        // Values of linked records have their own resource, and looking there from here is slow.
        foreach (var path in resource.Table.Columns.Where(column => column is { IsSearchable: true, Path.Navigations.Count: 0 }).Select(column => column.Path!).Prepend(title).DistinctBy(path => path.Text))
        {
            if (await CanSeeAsync(context, entity, path))
            {
                searched.Add(path);
            }
        }

        if (searched.Count == 0)
        {
            return [];
        }

        var scope = Scope(context, resource);
        var select = new List<string>([.. entity.Key, .. searched.Select(path => path.Text)]);
        var hits = new List<SearchHit>();

        // Without sorting by name, the database can stop at the first few matches.
        if (searched[0] == title && title.Type == typeof(string))
        {
            await FindAsync(Filter.Where(title.Text, FilterOperator.StartsWith, text));
        }

        if (hits.Count < HitsPerResource && Search(text, searched, resource) is { } anywhere)
        {
            await FindAsync(anywhere);
        }

        return hits;

        async Task FindAsync(Filter filter)
        {
            var query = new EntityQuery(entity) { Select = select, Filter = Filter.All(scope, filter), Sort = [.. entity.Key.Select(key => new Sort(key))], Take = HitsPerResource * 2 };
            foreach (var row in await resource.Provider.RunAsync(context.Services, false, session => session.ListAsync(query, stop), stop))
            {
                var key = row[..entity.Key.Count];
                var name = ValueCodec.WriteKey(key);
                if (hits.Count == HitsPerResource || hits.Exists(hit => hit.Key == name))
                {
                    continue;
                }

                var values = row[entity.Key.Count..];
                var first = searched[0] == title ? 1 : 0;
                hits.Add(new SearchHit(
                    name,
                    Title(first == 1 ? values[0] : null, key),
                    values.Skip(first).Select(value => ValueCodec.ToJson(value)?.ToString()).FirstOrDefault(value => value?.Contains(text, StringComparison.OrdinalIgnoreCase) == true)));
            }
        }
    }
}
