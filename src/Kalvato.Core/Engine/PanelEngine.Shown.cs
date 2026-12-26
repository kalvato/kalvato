using Kalvato.Data;
using Kalvato.Forms;
using Kalvato.History;
using Kalvato.Resources;

namespace Kalvato.Engine;

/// <summary>
/// What the pages of a resource show. A table can hold more than that, for example because another panel uses it too,
/// so nothing may hand out a value only because it is there.
/// </summary>
public sealed partial class PanelEngine
{
    /// <summary>Values that a resource shows somewhere. Rules for single users come on top of this.</summary>
    private sealed class ShownValues
    {
        /// <summary>The paths of the values.</summary>
        public HashSet<string> Paths { get; } = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>The links whose records are shown by name.</summary>
        public HashSet<string> Links { get; } = new(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Collects what the table, the view and, for whoever can open it, the form of a resource show.</summary>
    private ShownValues ShownBy(ResourceDefinition resource, bool opensForm)
    {
        var shown = new ShownValues();
        var entity = resource.Entity;
        Add(resource.TitlePath);
        foreach (var column in resource.Table.Columns.Concat(resource.Entries))
        {
            Add(column.Path?.Text);
            Add(column.DescriptionPath);
        }

        foreach (var path in resource.Table.Groups.Concat(resource.Table.Views.SelectMany(way => new[] { way.Path, way.EndPath })))
        {
            Add(path);
        }

        shown.Links.UnionWith(resource.Relations.Select(relation => relation.Navigation.Name));
        if (opensForm)
        {
            AddForm(shown, resource.Form);
        }

        return shown;

        void Add(string? text)
        {
            if (text is null || DataPath.TryResolve(entity, text) is not { } path)
            {
                return;
            }

            shown.Paths.Add(path.Text);
            var link = path.Navigations.Count > 0 ? path.Navigations[0]
                : entity.Navigations.FirstOrDefault(navigation => navigation.HoldsForeignKey && path.Property is { } property && navigation.LocalKey.Contains(property.Name));

            // The key of a linked record is on the page, so its name is no secret to whoever can open that record.
            // Without a page of its own, only the name itself counts.
            if (link is { HoldsForeignKey: true } && (Panel.Find(link.Target) is not null
                || (path.Navigations.Count == 1 && path.Property?.Name == ResourceDefinition.DefaultTitle(link.Target))))
            {
                shown.Links.Add(link.Name);
                shown.Paths.UnionWith(link.LocalKey);
            }
        }
    }

    /// <summary>Adds the fields that are always there. A field that depends on something is left out, because nobody can tell whether it was on the page.</summary>
    private static void AddForm(ShownValues shown, FormDefinition form)
    {
        foreach (var field in form.Fields.Where(IsAlwaysShown))
        {
            shown.Paths.UnionWith(field.Writes);
            if (field.Navigation is { } link)
            {
                shown.Links.Add(link.Name);
            }
        }
    }

    private static bool IsAlwaysShown(FieldDefinition field) => field is { VisibleWhen: null, Kind: not FieldKind.Hidden, Only: not FormMode.Create };

    /// <summary>Finds out for which records this user can open a form that holds the stored values.</summary>
    /// <param name="context">Who is asking.</param>
    /// <param name="resource">The resource.</param>
    /// <param name="rows">The history of the records.</param>
    /// <param name="session">The open session, inside a transaction.</param>
    private async Task<Func<HistoryRow, bool>> FormReaderAsync(KalvatoContext context, ResourceDefinition resource, IEnumerable<HistoryRow> rows, IDataSession? session = null)
    {
        if (resource.CanDuplicate && Supports(resource, Ability.Create) && await CanAsync(context, resource, Ability.Create))
        {
            return _ => true;
        }

        if (!Supports(resource, Ability.Update) || !await CanAsync(context, resource, Ability.Update))
        {
            return _ => false;
        }

        if (RecordCondition(context, resource, Ability.Update) is not { } condition)
        {
            return _ => true;
        }

        var all = rows.ToList();
        var found = await KeysAsync(context, resource, all.Select(row => row.Key), condition, session);
        return row => found.Contains(row.Key) || (row.Kind == HistoryKind.Removed && Fits(resource, row, condition));
    }

    /// <summary>True when this user can open a form that holds the stored values of a record.</summary>
    private async Task<bool> OpensFormAsync(KalvatoContext context, ResourceDefinition resource, string key)
    {
        var row = new HistoryRow { Entity = HistoryRow.NameOf(resource.Entity), Key = key };
        return (await FormReaderAsync(context, resource, [row]))(row);
    }

    /// <summary>The keys of the records that meet a condition.</summary>
    private async Task<HashSet<string>> KeysAsync(KalvatoContext context, ResourceDefinition resource, IEnumerable<string> texts, Filter? condition, IDataSession? session = null)
    {
        var entity = resource.Entity;
        var keys = texts.Distinct().Select(key => ValueCodec.ReadKey(entity, key)).OfType<IReadOnlyList<object>>().ToList();
        if (keys.Count == 0)
        {
            return [];
        }

        var query = new EntityQuery(entity) { Select = entity.Key, Filter = Filter.All(Filter.Any(keys.Select(key => KeyFilter(entity, key))), condition), Take = keys.Count };
        var found = session is null
            ? await RunAsync(context, resource, false, own => own.ListAsync(query, context.CancellationToken))
            : await session.ListAsync(query, context.CancellationToken);
        return [.. found.Select(row => ValueCodec.WriteKey(row))];
    }
}
