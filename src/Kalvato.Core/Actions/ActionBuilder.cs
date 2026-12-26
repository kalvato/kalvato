using System.Data.Common;
using System.Linq.Expressions;
using System.Reflection;
using Kalvato.Data;
using Kalvato.Forms;
using Kalvato.Resources;

namespace Kalvato.Actions;

/// <summary>Sets up an action without input.</summary>
/// <typeparam name="T">The entity.</typeparam>
public sealed class ActionBuilder<T> : ActionOptions<T, ActionBuilder<T>> where T : class
{
    internal ActionBuilder(ActionDefinition definition)
        : base(definition)
    {
    }

    /// <summary>Sets the code to run.</summary>
    public ActionBuilder<T> Run(Func<ActionRun<T>, Task<ActionResult?>> run)
    {
        Definition.Run = item => run(new(item));
        return this;
    }

    /// <summary>Sets the code to run.</summary>
    public ActionBuilder<T> Run(Func<ActionRun<T>, Task> run) => Run(async item =>
    {
        await run(item);
        return (ActionResult?)null;
    });
}

/// <summary>Sets up an action that asks for input first.</summary>
/// <typeparam name="T">The entity.</typeparam>
/// <typeparam name="TInput">A class with the values to fill in. Its data annotations are checked.</typeparam>
public sealed class ActionBuilder<T, TInput> : ActionOptions<T, ActionBuilder<T, TInput>> where T : class where TInput : class, new()
{
    internal ActionBuilder(ActionDefinition definition)
        : base(definition) => definition.Form = new FormDefinition(FormDefaults.Describe(typeof(TInput)), typeof(TInput));

    /// <summary>Sets up the form. Without this, every property of the input class is a field.</summary>
    public ActionBuilder<T, TInput> Form(Action<FormBuilder<TInput>> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        configure(new(Definition.Form!, Definition.Form!.Layout));
        return this;
    }

    /// <summary>Sets the code to run.</summary>
    public ActionBuilder<T, TInput> Run(Func<ActionRun<T>, TInput, Task<ActionResult?>> run)
    {
        Definition.Run = item => run(new(item), Create(item.Input!));
        return this;
    }

    /// <summary>Sets the code to run.</summary>
    public ActionBuilder<T, TInput> Run(Func<ActionRun<T>, TInput, Task> run) => Run(async (item, input) =>
    {
        await run(item, input);
        return (ActionResult?)null;
    });

    private static TInput Create(FormState state)
    {
        var input = new TInput();
        foreach (var field in state.Form.Fields)
        {
            var property = typeof(TInput).GetProperty(field.Name, BindingFlags.Public | BindingFlags.Instance);
            if (state.Peek(field.Name) is { } value || property?.PropertyType.IsValueType == false || Nullable.GetUnderlyingType(property!.PropertyType) is not null)
            {
                property?.SetValue(input, state.Peek(field.Name));
            }
        }

        return input;
    }
}

/// <summary>Options that every action has.</summary>
/// <typeparam name="T">The entity.</typeparam>
/// <typeparam name="TSelf">The builder itself, so that calls can follow each other.</typeparam>
public abstract class ActionOptions<T, TSelf> where T : class where TSelf : ActionOptions<T, TSelf>
{
    private protected ActionOptions(ActionDefinition definition) => Definition = definition;

    internal ActionDefinition Definition { get; }

    /// <summary>Sets the text on the button.</summary>
    public TSelf Label(string label) => Set(action => action.Label = label);

    /// <summary>Sets the icon.</summary>
    /// <param name="lucideIcon">The name of a Lucide icon.</param>
    public TSelf Icon(string lucideIcon) => Set(action => action.Icon = lucideIcon);

    /// <summary>Sets the color.</summary>
    public TSelf Tone(Tone tone) => Set(action => action.Tone = tone);

    /// <summary>Asks a question before the action runs.</summary>
    public TSelf Confirm(string question) => Set(action => action.Confirm = question);

    /// <summary>Chooses where the button is shown.</summary>
    public TSelf On(ActionPlace places) => Set(action => action.Places = places);

    /// <summary>Lets agents run the action too. They do not see the question of Confirm.</summary>
    public TSelf AllowAgents() => Set(action => action.InAgents = true);

    /// <summary>Requires a policy of the host app.</summary>
    public TSelf Policy(string policy) => Set(action => action.Rules.Add(ResourceBuilder<T>.Rule(policy)));

    /// <summary>Allows the action only when the check passes.</summary>
    public TSelf Allow(Func<KalvatoContext, bool> check) => Set(action => action.Rules.Add(context => new(check(context))));

    /// <summary>Allows the action only on records that meet a condition.</summary>
    public TSelf When(Func<KalvatoContext, Expression<Func<T, bool>>> condition) => Set(action => action.Condition = context => Filter.From(condition(context)));

    private TSelf Set(Action<ActionDefinition> change)
    {
        change(Definition);
        return (TSelf)this;
    }
}

/// <summary>One run of an action. Everything happens in one transaction.</summary>
/// <typeparam name="T">The entity.</typeparam>
public sealed class ActionRun<T> where T : class
{
    private readonly ActionRun _run;

    internal ActionRun(ActionRun run)
    {
        _run = run;
        Records = [.. run.Rows.Select(row => new ActionRecord<T>(row))];
    }

    /// <summary>Who runs the action.</summary>
    public KalvatoContext Context => _run.Context;

    /// <summary>The records the action runs on. Empty for an action above the list.</summary>
    public IReadOnlyList<ActionRecord<T>> Records { get; }

    internal Data.IDataSession Session => _run.Session;

    /// <summary>The open connection, for your own SQL.</summary>
    public DbConnection Connection => _run.Session.Connection;

    /// <summary>The current transaction. Pass it to your own commands.</summary>
    public DbTransaction? Transaction => _run.Session.Transaction;

    /// <summary>Returns a service of the host app.</summary>
    /// <typeparam name="TService">The service type.</typeparam>
    public TService Get<TService>() where TService : notnull => Context.Get<TService>();
}

/// <summary>A record that an action runs on.</summary>
/// <typeparam name="T">The entity.</typeparam>
public sealed class ActionRecord<T> where T : class
{
    private readonly ActionRow _row;
    private readonly FormState<T> _state;

    internal ActionRecord(ActionRow row) => (_row, _state) = (row, new(row.State));

    /// <summary>The key as text.</summary>
    public string Key => _row.Key;

    /// <summary>Returns a stored value of the record.</summary>
    public TValue? Get<TValue>(Expression<Func<T, TValue>> path) => _state.Get(path);

    /// <summary>Changes the record. It runs your save hooks and is recorded in the history.</summary>
    /// <example><c>await order.UpdateAsync(o => o.Set(x => x.Status, OrderStatus.Paid))</c></example>
    public Task UpdateAsync(Action<FormState<T>> change)
    {
        ArgumentNullException.ThrowIfNull(change);
        change(_state);
        return _row.SaveAsync();
    }

    /// <summary>Deletes the record. It runs your delete hooks and is recorded in the history.</summary>
    public Task DeleteAsync() => _row.DeleteAsync();
}
