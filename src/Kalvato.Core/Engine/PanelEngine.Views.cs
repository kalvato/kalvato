using System.Globalization;
using System.Text.Json;
using Kalvato.Data;
using Kalvato.Languages;
using Kalvato.Resources;

namespace Kalvato.Engine;

/// <summary>Tabs, boards, calendars, trees and the order of a list.</summary>
public sealed partial class PanelEngine
{
    /// <summary>The longest list that can be put in order by hand.</summary>
    internal const int OrderLimit = 2000;

    /// <summary>Counts the records behind every tab.</summary>
    /// <param name="context">Who is asking.</param>
    /// <param name="view">The list.</param>
    public async Task<IReadOnlyDictionary<string, TotalCount>> TabsAsync(KalvatoContext context, ResourceView view)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(view);
        var resource = view.Resource;
        var counts = new Dictionary<string, TotalCount>();
        if (resource.Table.Tabs.Count == 0)
        {
            return counts;
        }

        var scope = Scope(context, resource);
        return await RunAsync(context, resource, false, async session =>
        {
            foreach (var tab in resource.Table.Tabs)
            {
                var query = new EntityQuery(resource.Entity) { Filter = Filter.All(scope, tab.Condition?.Invoke(context)), Via = view.Via };
                var count = await session.CountAsync(query, CountLimit + 1, context.CancellationToken);
                counts[tab.Name] = new(Math.Min(count, CountLimit), count <= CountLimit);
            }

            return counts;
        });
    }

    /// <summary>Moves a record to another place in the order of its list.</summary>
    /// <param name="context">Who is asking.</param>
    /// <param name="view">The list.</param>
    /// <param name="request">The record and its new place.</param>
    public async Task OrderAsync(KalvatoContext context, ResourceView view, OrderRequest request)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(view);
        ArgumentNullException.ThrowIfNull(request);
        var resource = view.Resource;
        await RequireAsync(context, resource, Ability.Update);
        if (!await CanOrderAsync(context, view))
        {
            throw KalvatoException.Forbidden();
        }

        var entity = resource.Entity;
        var path = resource.Table.OrderPath!;
        var type = entity.FindProperty(path)!.Type;
        var above = resource.Table.Views.Find(item => item.Kind == ListViewKind.Tree)?.Path;
        var rule = RecordCondition(context, resource, Ability.Update);
        var key = ValueCodec.ReadKey(entity, request.Key) ?? throw KalvatoException.NotFound();
        await RunAsync(context, resource, true, async session =>
        {
            await session.LockAsync(entity, key, context.CancellationToken);
            var scope = Scope(context, resource);
            var found = await session.ListAsync(
                new EntityQuery(entity) { Select = above is null ? entity.Key : [.. entity.Key, above], Filter = Filter.All(KeyFilter(entity, key), scope, rule), Via = view.Via, Take = 1 },
                context.CancellationToken);
            if (found.Count == 0)
            {
                throw KalvatoException.NotFound();
            }

            // In a tree, only the records below the same parent have an order.
            var beside = above is null ? null : Filter.Where(above, found[0][^1] is null ? FilterOperator.IsNull : FilterOperator.Equal, found[0][^1]);
            var rows = await session.ListAsync(
                new EntityQuery(entity)
                {
                    Select = [.. entity.Key, path],
                    Filter = Filter.All(scope, beside),
                    Sort = [new(path), .. entity.Key.Select(name => new Sort(name))],
                    Via = view.Via,
                    Take = OrderLimit + 1,
                },
                context.CancellationToken);
            if (rows.Count > OrderLimit)
            {
                throw KalvatoException.Invalid("This list is too long to put in order by hand.");
            }

            var keys = rows.Select(row => ValueCodec.WriteKey(row[..^1])).ToList();
            var numbers = rows.Select(row => Convert.ToInt64(row[^1] ?? 0, CultureInfo.InvariantCulture)).ToList();
            var from = keys.IndexOf(ValueCodec.WriteKey(key));
            var order = Enumerable.Range(0, rows.Count).ToList();
            order.RemoveAt(from);
            var to = request.Before is { } next ? order.FindIndex(index => keys[index] == next)
                : request.After is { } last ? order.FindIndex(index => keys[index] == last) is var place and >= 0 ? place + 1 : -1
                : Math.Clamp(from + request.Step, 0, order.Count);
            if (to < 0)
            {
                throw KalvatoException.Invalid("The list has changed. Load it again.");
            }

            order.Insert(to, from);

            // The numbers stay as they are and only change hands. Two that are the same say nothing about the order, so then all are given again.
            var isClear = numbers.Zip(numbers.Skip(1)).All(pair => pair.First < pair.Second);
            for (var index = 0; index < order.Count; index++)
            {
                var number = isClear ? numbers[index] : index + 1;
                if (numbers[order[index]] != number)
                {
                    await session.UpdateAsync(
                        entity, ValueCodec.ReadKey(entity, keys[order[index]])!, new Dictionary<string, object?> { [path] = Convert.ChangeType(number, type, CultureInfo.InvariantCulture) }, context.CancellationToken);
                }
            }

            return true;
        });
    }

    /// <summary>The records in one column of a board, on the days of a calendar, or below one record of a tree.</summary>
    private async Task<Filter?> PartAsync(KalvatoContext context, ResourceDefinition resource, ViewPart part)
    {
        if (part.Kind is ListViewKind.Table or ListViewKind.Cards)
        {
            return null;
        }

        var way = resource.Table.Views.Find(item => item.Kind == part.Kind);
        if (way?.Path is not { } path || !await AllVisibleAsync(context, resource.Entity, new[] { path, way.EndPath }.OfType<string>()))
        {
            throw KalvatoException.Invalid("This list cannot be shown that way.");
        }

        var property = resource.Entity.FindProperty(path)!;
        if (way.Kind == ListViewKind.Calendar)
        {
            var (from, to) = (Read(property, part.From), Read(property, part.To));
            var starts = Filter.All(Filter.Where(path, FilterOperator.GreaterOrEqual, from), Filter.Where(path, FilterOperator.Less, to));
            return way.EndPath is not { } end ? starts : Filter.Any(
                starts,
                Filter.All(Filter.Where(path, FilterOperator.Less, from), Filter.Where(end, FilterOperator.GreaterOrEqual, Read(resource.Entity.FindProperty(end)!, part.From))));
        }

        return part.Value is not { ValueKind: not (JsonValueKind.Null or JsonValueKind.Undefined) } value
            ? Filter.Where(path, FilterOperator.IsNull)
            : ValueCodec.TryRead(value, property, out var read) ? Filter.Where(path, FilterOperator.Equal, read)
            : throw KalvatoException.Invalid("This list cannot be shown that way.");

        static object Read(PropertyModel property, string? text) =>
            text is not null && ValueCodec.TryRead(text, property, out var day) && day is not null ? day : throw KalvatoException.Invalid("A calendar needs a first and a last day.");
    }

    private async Task<List<RecordResult>> CountChildrenAsync(
        KalvatoContext context, IDataSession session, ResourceDefinition resource, string above, List<RecordResult> records)
    {
        var entity = resource.Entity;
        var keys = records.Select(record => ValueCodec.ReadKey(entity, record.Key)![0]).ToList();
        var rows = await session.AggregateAsync(
            new EntityQuery(entity) { Filter = Filter.All(Scope(context, resource), Filter.Where(above, FilterOperator.In, keys)) },
            [new Grouping(above)], [new Aggregate(AggregateFunction.Count)], context.CancellationToken);
        var counts = rows.ToDictionary(row => ValueCodec.WriteKey([row[0]]), row => Convert.ToInt32(row[1], CultureInfo.InvariantCulture));
        return [.. records.Select(record => record with { Children = counts.GetValueOrDefault(record.Key) })];
    }

    /// <summary>A new record goes to the end of its list.</summary>
    private static async Task<object> LastPlaceAsync(KalvatoContext context, IDataSession session, ResourceView view, string path)
    {
        var entity = view.Resource.Entity;
        var rows = await session.AggregateAsync(
            new EntityQuery(entity) { Via = view.Via }, [], [new Aggregate(AggregateFunction.Max, path)], context.CancellationToken);
        return Convert.ChangeType(Convert.ToInt64(rows[0][0] ?? 0, CultureInfo.InvariantCulture) + 1, entity.FindProperty(path)!.Type, CultureInfo.InvariantCulture);
    }

    /// <summary>A record cannot be below itself, also not further down.</summary>
    private static async Task<bool> IsLoopAsync(KalvatoContext context, IDataSession session, ResourceDefinition resource, string above, string key, object? parent)
    {
        for (var steps = 0; parent is not null && steps < 1000; steps++)
        {
            if (ValueCodec.WriteKey([parent]) == key)
            {
                return true;
            }

            var rows = await session.ListAsync(
                new EntityQuery(resource.Entity) { Select = [above], Filter = KeyFilter(resource.Entity, [parent]), Take = 1 }, context.CancellationToken);
            parent = rows.Count == 0 ? null : rows[0][0];
        }

        return false;
    }
}
