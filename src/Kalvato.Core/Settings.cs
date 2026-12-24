using Kalvato.Data;
using Kalvato.Forms;
using Kalvato.Resources;

namespace Kalvato;

/// <summary>Reads what was filled in on the settings pages. Ask for it in the constructor of your own services.</summary>
public interface IKalvatoSettings
{
    /// <summary>Returns the saved values. What nobody has saved yet has the value that the class starts with.</summary>
    /// <typeparam name="T">The class of the settings page.</typeparam>
    /// <param name="tenant">The key of the tenant, for a panel with tenants.</param>
    /// <param name="panel">The name of the panel.</param>
    /// <param name="cancellationToken">Stops the work.</param>
    Task<T> GetAsync<T>(string? tenant = null, string panel = "default", CancellationToken cancellationToken = default) where T : class, new();
}

/// <summary>Sets up a page with settings.</summary>
/// <typeparam name="T">A class with the values. Its data annotations are checked.</typeparam>
public sealed class SettingsBuilder<T> where T : class, new()
{
    private readonly ResourceDefinition _definition;

    internal SettingsBuilder(ResourceDefinition definition) => _definition = definition;

    /// <summary>Requires a policy of the host app to see and change the settings.</summary>
    public SettingsBuilder<T> Policy(string policy)
    {
        ArgumentException.ThrowIfNullOrEmpty(policy);
        _definition.Rules.Add((null, ResourceBuilder<T>.Rule(policy)));
        return this;
    }

    /// <summary>Sets the icon in the menu.</summary>
    /// <param name="lucideIcon">The name of a Lucide icon.</param>
    public SettingsBuilder<T> Icon(string lucideIcon)
    {
        _definition.Icon = lucideIcon;
        return this;
    }

    /// <summary>Places the page in the menu.</summary>
    /// <param name="group">The heading.</param>
    /// <param name="order">The position. Lower comes first.</param>
    public SettingsBuilder<T> Menu(string? group, int order = 0)
    {
        (_definition.Group, _definition.Order) = (group, order);
        return this;
    }

    /// <summary>Sets up the form. Without this, every property of the class is a field.</summary>
    public SettingsBuilder<T> Form(Action<FormBuilder<T>> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        configure(new(_definition.Form, _definition.Form.Layout));
        return this;
    }
}

/// <summary>A settings page before the panel is built.</summary>
internal sealed record SettingsSetup(string Title, Type Type, Action<ResourceDefinition> Configure)
{
    public ResourceDefinition Build(IDataProvider provider)
    {
        var definition = new ResourceDefinition(FormDefaults.Describe(Type), provider, Names.Slug(Title), Type) { Label = Title, PluralLabel = Title, Icon = "settings", InAgents = false, InQuestions = false, KeepsHistory = false };
        Configure(definition);
        if (definition.Form.Fields.Count == 0)
        {
            FormDefaults.Fill(definition.Form);
        }

        return definition;
    }
}

/// <summary>A message that stays at the top of every page.</summary>
/// <param name="Text">The message.</param>
/// <param name="Tone">The color.</param>
/// <param name="Link">A path below the panel, a path of the site that starts with a slash, or a web address.</param>
/// <param name="LinkLabel">The text of the link.</param>
/// <param name="CanClose">False to keep it in view. A closed message comes back when its text changes.</param>
public sealed record Banner([property: Languages.Translated] string Text, Tone Tone = Tone.Info, string? Link = null, [property: Languages.Translated] string? LinkLabel = null, bool CanClose = true);
