using System.Linq.Expressions;
using Kalvato.Actions;
using Kalvato.Data;
using Kalvato.Forms;

namespace Kalvato.Resources;

public sealed partial class ResourceBuilder<T>
{
    /// <summary>Sets up the form for adding and changing records.</summary>
    public ResourceBuilder<T> Form(Action<FormBuilder<T>> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        configure(new(Definition.Form, Definition.Form.Layout));
        return this;
    }

    /// <summary>Sets up the page of a record. Without this, it shows every value.</summary>
    public ResourceBuilder<T> View(Action<ViewBuilder<T>> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        configure(new(Definition, Definition.ViewLayout));
        return this;
    }

    /// <summary>Opens the form in a panel beside the list instead of on its own page.</summary>
    public ResourceBuilder<T> EditInPanel()
    {
        Definition.EditInPanel = true;
        return this;
    }

    /// <summary>The table holds one record, for example settings. The menu opens that record directly.</summary>
    public ResourceBuilder<T> SingleRecord()
    {
        Definition.IsSingle = true;
        return this;
    }

    /// <summary>Turns off adding, changing and deleting.</summary>
    public ResourceBuilder<T> ReadOnly()
    {
        foreach (var ability in new[] { Ability.Create, Ability.Update, Ability.Delete, Ability.Restore, Ability.ForceDelete, Ability.Import })
        {
            Allow(ability, _ => false);
        }

        return this;
    }

    /// <summary>Lets the user start a new record as a copy of another one.</summary>
    public ResourceBuilder<T> CanDuplicate()
    {
        Definition.CanDuplicate = true;
        return this;
    }

    /// <summary>
    /// Deleting sets this date or flag instead of removing the row. Deleted records are hidden, and can be restored or deleted permanently.
    /// </summary>
    /// <param name="path">A date that can be empty, or a true or false value.</param>
    public ResourceBuilder<T> SoftDelete(Expression<Func<T, object?>> path)
    {
        var property = DataPath.Resolve(Definition.Entity, DataPath.FromExpression(path)).Property;
        if (property is null || !(property.Type == typeof(bool) || (Defaults.IsDate(property.Type) && property.IsNullable)))
        {
            throw new KalvatoConfigurationException("SoftDelete needs a date that can be empty, or a true or false value.");
        }

        Definition.SoftDelete = property;
        return this;
    }

    /// <summary>
    /// Lets agents change records of this resource. Agents only read unless this is called, and every rule of the user still holds.
    /// Name <see cref="Ability.Delete"/> yourself: it is never part of the others.
    /// </summary>
    /// <param name="abilities"><see cref="Ability.Create"/>, <see cref="Ability.Update"/> or <see cref="Ability.Delete"/>.</param>
    /// <example><c>r.AllowAgents(Ability.Create, Ability.Update)</c></example>
    public ResourceBuilder<T> AllowAgents(params Ability[] abilities)
    {
        ArgumentNullException.ThrowIfNull(abilities);
        if (abilities.Length == 0 || abilities.Any(ability => ability is not (Ability.Create or Ability.Update or Ability.Delete)))
        {
            throw new KalvatoConfigurationException($"AllowAgents on '{Definition.Name}' needs Ability.Create, Ability.Update or Ability.Delete.");
        }

        Definition.AgentAbilities.UnionWith(abilities);
        return this;
    }

    /// <summary>Hides the resource from agents. Values that other resources show from it stay visible there.</summary>
    public ResourceBuilder<T> HideFromAgents()
    {
        Definition.InAgents = false;
        return this;
    }

    /// <summary>
    /// Lets people write comments on the page of a record. Everyone who can open the record can read and write them.
    /// Use Policy with <see cref="Ability.Comment"/> to change that.
    /// </summary>
    public ResourceBuilder<T> Comments()
    {
        Definition.KeepsComments = true;
        return this;
    }

    /// <summary>Does not record who changes these records. Earlier versions and removed records can then not come back.</summary>
    public ResourceBuilder<T> NoHistory()
    {
        Definition.KeepsHistory = false;
        return this;
    }

    /// <summary>
    /// Leaves a value out of the history, for example the number of an identity card. The history then only says that it changed.
    /// Passwords, tokens and files inside the table are always left out.
    /// </summary>
    public ResourceBuilder<T> HideFromHistory(Expression<Func<T, object?>> path)
    {
        Definition.HiddenHistory.Add(DataPath.Resolve(Definition.Entity, DataPath.FromExpression(path)).Text);
        return this;
    }

    /// <summary>Shows a value to everyone, but lets only users who meet a policy change it.</summary>
    public ResourceBuilder<T> RestrictEdit(Expression<Func<T, object?>> path, string policy)
    {
        var name = DataPath.FromExpression(path);
        if (!Definition.EditRestrictions.TryGetValue(name, out var rules))
        {
            Definition.EditRestrictions[name] = rules = [];
        }

        rules.Add(Rule(policy));
        return this;
    }

    /// <summary>Checks the whole record before it is saved. Return messages by property name, or null when everything is fine.</summary>
    /// <example><c>r.Validate(async (order, ctx) => (await ctx.Get&lt;IValidator&lt;Order>>().ValidateAsync(order)).ToDictionary())</c></example>
    public ResourceBuilder<T> Validate(Func<T, KalvatoContext, Task<IDictionary<string, string[]>?>> check)
    {
        if (typeof(T) == typeof(Row))
        {
            throw new KalvatoConfigurationException("Validate needs a class for the record. Use Check on a field instead.");
        }

        Definition.Validators.Add((record, context) => check((T)record, context));
        return this;
    }

    /// <summary>Runs before a record is saved, in the same transaction.</summary>
    public ResourceBuilder<T> BeforeSave(Func<RecordChange<T>, Task> run)
    {
        Definition.BeforeSave.Add((state, session, key) => run(new(state, session, key)));
        return this;
    }

    /// <summary>Runs after a record is saved, in the same transaction.</summary>
    public ResourceBuilder<T> AfterSave(Func<RecordChange<T>, Task> run)
    {
        Definition.AfterSave.Add((state, session, key) => run(new(state, session, key)));
        return this;
    }

    /// <summary>Runs before a record is deleted, in the same transaction.</summary>
    public ResourceBuilder<T> BeforeDelete(Func<RecordChange<T>, Task> run)
    {
        Definition.BeforeDelete.Add((state, session, key) => run(new(state, session, key)));
        return this;
    }

    /// <summary>Makes a resource with its own SELECT statement writable. Leave out what is not possible.</summary>
    /// <param name="create">Adds a record and returns its key.</param>
    /// <param name="update">Changes a record.</param>
    /// <param name="delete">Deletes a record.</param>
    public ResourceBuilder<T> Writes(
        Func<RecordChange<T>, Task<object>>? create = null, Func<RecordChange<T>, Task>? update = null, Func<RecordChange<T>, Task>? delete = null)
    {
        Definition.Writer = new(
            create is null ? null : (state, session, key) => create(new(state, session, key)),
            update is null ? null : (state, session, key) => update(new(state, session, key)),
            delete is null ? null : (state, session, key) => delete(new(state, session, key)));
        return this;
    }

    /// <summary>Adds a button that runs C# code.</summary>
    /// <param name="label">The text on the button.</param>
    /// <param name="configure">Sets up the action.</param>
    public ResourceBuilder<T> Action(string label, Action<ActionBuilder<T>> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        configure(new(AddAction(label)));
        return this;
    }

    /// <summary>Adds a button that asks for input and then runs C# code.</summary>
    /// <typeparam name="TInput">A class with the values to fill in.</typeparam>
    /// <param name="label">The text on the button.</param>
    /// <param name="configure">Sets up the action.</param>
    public ResourceBuilder<T> Action<TInput>(string label, Action<ActionBuilder<T, TInput>> configure) where TInput : class, new()
    {
        ArgumentNullException.ThrowIfNull(configure);
        configure(new(AddAction(label)));
        return this;
    }

    private ActionDefinition AddAction(string label)
    {
        var action = new ActionDefinition { Name = Names.Slug(label), Label = label };
        if (Definition.Actions.Exists(item => item.Name == action.Name))
        {
            throw new KalvatoConfigurationException($"{Definition.Name} has two actions called '{label}'.");
        }

        Definition.Actions.Add(action);
        return action;
    }
}

/// <summary>Sets up the page of a record.</summary>
/// <typeparam name="T">The entity.</typeparam>
public sealed class ViewBuilder<T> where T : class
{
    private readonly ResourceDefinition _resource;
    private readonly LayoutNode _parent;

    internal ViewBuilder(ResourceDefinition resource, LayoutNode parent) => (_resource, _parent) = (resource, parent);

    /// <summary>Shows a value. A column of the list with the same path is used as the starting point.</summary>
    public ViewBuilder<T> Entry(Expression<Func<T, object?>> path, Action<ColumnBuilder<T>>? configure = null) => Entry(DataPath.FromExpression(path), configure);

    /// <summary>Shows a value by path, or a calculated column of the list by name.</summary>
    public ViewBuilder<T> Entry(string path, Action<ColumnBuilder<T>>? configure = null)
    {
        var column = _resource.Table.Columns.Find(column => column.Path is null && column.Name == path) ?? Defaults.Column(_resource, DataPath.Resolve(_resource.Entity, path));
        configure?.Invoke(new(_resource, column));
        _resource.Entries.Add(column);
        _parent.Children.Add(new LayoutNode { Kind = LayoutKind.Field, Field = column.Name });
        return this;
    }

    /// <summary>Groups values in a titled box.</summary>
    public ViewBuilder<T> Section(string title, Action<ViewBuilder<T>> configure, string? text = null, string? icon = null, int columns = 3, bool collapsed = false) =>
        Add(new() { Kind = LayoutKind.Section, Title = title, Text = text, Icon = icon, Columns = columns, Collapsed = collapsed }, configure);

    /// <summary>Places values next to each other.</summary>
    public ViewBuilder<T> Grid(int columns, Action<ViewBuilder<T>> configure) => Add(new() { Kind = LayoutKind.Grid, Columns = columns }, configure);

    /// <summary>Adds a tab. Tabs that follow each other are shown together.</summary>
    public ViewBuilder<T> Tab(string title, Action<ViewBuilder<T>> configure, string? icon = null, int columns = 3)
    {
        ArgumentNullException.ThrowIfNull(configure);
        var tabs = _parent.Children.LastOrDefault();
        if (tabs?.Kind != LayoutKind.Tabs)
        {
            _parent.Children.Add(tabs = new LayoutNode { Kind = LayoutKind.Tabs });
        }

        var tab = new LayoutNode { Kind = LayoutKind.Tab, Title = title, Icon = icon, Columns = columns };
        tabs.Children.Add(tab);
        configure(new(_resource, tab));
        return this;
    }

    /// <summary>Shows a highlighted message.</summary>
    public ViewBuilder<T> Callout(string text, Tone tone = Tone.Info, string? title = null, string? icon = null) =>
        Add(new() { Kind = LayoutKind.Callout, Text = text, Title = title, Tone = tone, Icon = icon }, null);

    private ViewBuilder<T> Add(LayoutNode node, Action<ViewBuilder<T>>? configure)
    {
        _parent.Children.Add(node);
        configure?.Invoke(new(_resource, node));
        return this;
    }
}
