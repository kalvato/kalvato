using System.Linq.Expressions;
using Kalvato.Data;

namespace Kalvato.Resources;

/// <summary>Sets up a resource.</summary>
/// <typeparam name="T">The entity.</typeparam>
public sealed partial class ResourceBuilder<T> where T : class
{
    internal ResourceBuilder(ResourceDefinition definition) => Definition = definition;

    internal ResourceDefinition Definition { get; }

    /// <summary>Sets the labels.</summary>
    /// <param name="singular">The label of one record.</param>
    /// <param name="plural">The label of the list.</param>
    public ResourceBuilder<T> Label(string singular, string? plural = null)
    {
        Definition.Label = singular;
        Definition.PluralLabel = plural ?? Names.Plural(singular);
        return this;
    }

    /// <summary>Sets the icon in the menu.</summary>
    /// <param name="lucideIcon">The name of a Lucide icon, for example "shopping-cart".</param>
    public ResourceBuilder<T> Icon(string lucideIcon)
    {
        Definition.Icon = lucideIcon;
        return this;
    }

    /// <summary>Places the resource in a group of the menu.</summary>
    /// <param name="group">The heading of the group.</param>
    /// <param name="order">The position. Lower comes first.</param>
    public ResourceBuilder<T> Menu(string? group, int order = 0)
    {
        Definition.Group = group;
        Definition.Order = order;
        return this;
    }

    /// <summary>Puts the resource behind one entry of the menu, together with every other resource of the same set.</summary>
    /// <param name="name">The name of the set, for example "Settings".</param>
    public ResourceBuilder<T> PageGroup(string name)
    {
        Definition.PageGroup = name;
        return this;
    }

    /// <summary>Shows in the menu how many records meet a condition, for example orders that wait.</summary>
    /// <param name="condition">The condition. Only records that the user can see count.</param>
    /// <param name="tone">The color.</param>
    public ResourceBuilder<T> MenuBadge(Expression<Func<T, bool>> condition, Tone tone = Tone.Neutral)
    {
        var filter = Filter.From(condition);
        Definition.Badge = (_ => filter, tone);
        return this;
    }

    /// <summary>Keeps the resource out of the menu. It still works from links and relations.</summary>
    public ResourceBuilder<T> HideFromMenu()
    {
        Definition.InMenu = false;
        return this;
    }

    /// <summary>Leaves the resource out of questions about the data. A language model then never hears of it.</summary>
    public ResourceBuilder<T> HideFromQuestions()
    {
        Definition.InQuestions = false;
        return this;
    }

    /// <summary>
    /// Sends the most common values of a property to the language model that reads questions, for example the names of countries.
    /// Without this, the model only sees the names of fields and the values of enums, and no data.
    /// </summary>
    /// <param name="path">The property.</param>
    public ResourceBuilder<T> ShareValues(Expression<Func<T, object?>> path)
    {
        var name = DataPath.Resolve(Definition.Entity, DataPath.FromExpression(path)).Text;
        Definition.SharedValues.Add(name);
        return this;
    }

    /// <summary>Leaves the resource out of the search for the whole panel. The search of its own list still works.</summary>
    public ResourceBuilder<T> HideFromSearch()
    {
        Definition.InSearch = false;
        return this;
    }

    /// <summary>Chooses the value that names a record.</summary>
    public ResourceBuilder<T> Title(Expression<Func<T, object?>> path) => Title(DataPath.FromExpression(path));

    /// <summary>Chooses the value that names a record.</summary>
    public ResourceBuilder<T> Title(string path)
    {
        Definition.TitlePath = DataPath.Resolve(Definition.Entity, path).Text;
        return this;
    }

    /// <summary>Sets up the list.</summary>
    public ResourceBuilder<T> Table(Action<TableBuilder<T>> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        configure(new TableBuilder<T>(Definition));
        return this;
    }

    /// <summary>Requires a policy of the host app for everything in this resource.</summary>
    public ResourceBuilder<T> Policy(string policy)
    {
        Definition.Rules.Add((null, Rule(policy)));
        return this;
    }

    /// <summary>Requires a policy of the host app for one ability.</summary>
    public ResourceBuilder<T> Policy(Ability ability, string policy)
    {
        Definition.Rules.Add((ability, Rule(policy)));
        return this;
    }

    /// <summary>Allows an ability only when the check passes.</summary>
    public ResourceBuilder<T> Allow(Ability ability, Func<KalvatoContext, bool> check)
    {
        Definition.Rules.Add((ability, context => new(check(context))));
        return this;
    }

    /// <summary>Allows an ability only on records that meet a condition.</summary>
    /// <example><c>r.AllowWhen(Ability.Update, ctx => o => o.Status != OrderStatus.Paid)</c></example>
    public ResourceBuilder<T> AllowWhen(Ability ability, Func<KalvatoContext, Expression<Func<T, bool>>> condition)
    {
        Definition.RecordRules.Add((ability, context => Filter.From(condition(context))));
        return this;
    }

    /// <summary>Hides records that do not meet a condition, everywhere in the panel.</summary>
    /// <example><c>r.Scope(ctx => o => o.OwnerId == ctx.UserId)</c></example>
    public ResourceBuilder<T> Scope(Func<KalvatoContext, Expression<Func<T, bool>>> condition)
    {
        Definition.Scopes.Add(context => Filter.From(condition(context)));
        return this;
    }

    /// <summary>
    /// Shows a value only to users who meet a policy. It covers every page, filter, search, total, download and agent,
    /// and also other resources that reach this value through a link.
    /// </summary>
    public ResourceBuilder<T> Restrict(Expression<Func<T, object?>> path, string policy) => Restrict(DataPath.FromExpression(path), Rule(policy));

    /// <summary>Shows a value only when the check passes. See the other overload for what it covers.</summary>
    public ResourceBuilder<T> Restrict(Expression<Func<T, object?>> path, Func<KalvatoContext, bool> check) =>
        Restrict(DataPath.FromExpression(path), context => new(check(context)));

    /// <summary>Shows a value only when the rule passes.</summary>
    public ResourceBuilder<T> Restrict(string path, AccessRule rule)
    {
        var resolved = DataPath.Resolve(Definition.Entity, path);
        if (resolved.Navigations.Count > 0 || resolved.Property is null)
        {
            throw new KalvatoConfigurationException($"Restrict '{path}' on the resource that owns the value, so that the rule holds everywhere.");
        }

        if (!Definition.Restrictions.TryGetValue(resolved.Text, out var rules))
        {
            Definition.Restrictions[resolved.Text] = rules = [];
        }

        rules.Add(rule);
        return this;
    }

    internal static AccessRule Rule(string policy) => context => new(context.IsAllowedAsync(policy));
}
