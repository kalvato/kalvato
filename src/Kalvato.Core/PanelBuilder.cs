using System.Linq.Expressions;
using System.Reflection;
using Kalvato.Dashboards;
using Kalvato.Data;
using Kalvato.Languages;
using Kalvato.Resources;
using Kalvato.Storage;
using Kalvato.Tenants;

namespace Kalvato;

/// <summary>Sets up one panel: its data, resources and look.</summary>
public class PanelBuilder
{
    private readonly List<PanelLanguage> _languages = [PanelLanguage.English];
    private readonly List<(string Code, IReadOnlyDictionary<string, string> Words)> _extraWords = [];
    private List<PanelLanguage>? _completeLanguages;

    /// <summary>Creates a builder.</summary>
    /// <param name="name">The name of the panel. The first panel is called "default".</param>
    public PanelBuilder(string name) => Name = name;

    /// <summary>The name of the panel.</summary>
    public string Name { get; }

    /// <summary>The name shown in the panel.</summary>
    public string BrandName { get; set; } = "Kalvato";

    /// <summary>The main color, for example "#0f766e". Kalvato picks darker and lighter shades of it where text needs them.</summary>
    public string? BrandColor { get; set; }

    /// <summary>The address of a logo that replaces the icon and the name. It can be a path of the site, such as "/logo.svg".</summary>
    public string? LogoUrl { get; set; }

    /// <summary>The address of the logo for the dark theme.</summary>
    public string? DarkLogoUrl { get; set; }

    /// <summary>The address of the icon in the browser tab.</summary>
    public string? IconUrl { get; set; }

    /// <summary>True to show more rows on a page. Every user can still change this.</summary>
    public bool Compact { get; set; }

    /// <summary>False to stop telling open pages about changes. They then show new data after a reload or a click.</summary>
    public bool LiveUpdates { get; set; } = true;

    /// <summary>The language that people start with. Without it, the browser of each person decides.</summary>
    public string? DefaultLanguage { get; set; }

    /// <summary>Where Kalvato keeps saved views, messages and other data of its own.</summary>
    public StorageOptions Storage { get; } = new();

    /// <summary>The databases of the panel.</summary>
    public IList<IDataProvider> Providers { get; } = [];

    internal List<Resource> Resources { get; } = [];

    internal List<Dashboard> Dashboards { get; } = [];

    internal List<CustomPage> Pages { get; } = [];

    internal List<SettingsSetup> SettingsPages { get; } = [];

    internal Func<KalvatoContext, Task<Banner?>>? Banner { get; private set; }

    internal List<PanelLanguage> Languages => _completeLanguages ??= [.. _languages.Select(WithExtraWords)];

    internal List<PanelScript> Scripts { get; } = [];

    internal MenuBuilder MenuItems { get; } = new();

    internal TenantOptions? TenantOptions { get; private set; }

    internal Func<EntityModel, bool>? AllTables { get; private set; }

    /// <summary>Adds a dashboard. The first one is also the first page of the panel.</summary>
    /// <typeparam name="TDashboard">A class that derives from <see cref="Dashboard"/>.</typeparam>
    public PanelBuilder AddDashboard<TDashboard>() where TDashboard : Dashboard, new()
    {
        Dashboards.Add(new TDashboard());
        return this;
    }

    /// <summary>
    /// Keeps the records of tenants apart, for example of companies that share one database. A user works in one tenant at a time.
    /// Every list, form, choice, total and file only holds records of that tenant, and new records belong to it.
    /// </summary>
    /// <typeparam name="TTenant">The entity that stands for a tenant.</typeparam>
    /// <param name="members">Which tenants a user may work in.</param>
    /// <param name="configure">Further settings, such as tables that all tenants share.</param>
    /// <example><c>panel.UseTenants&lt;Company&gt;(ctx => c => c.Members.Any(m => m.UserId == ctx.UserId))</c></example>
    public PanelBuilder UseTenants<TTenant>(Func<KalvatoContext, Expression<Func<TTenant, bool>>> members, Action<TenantOptions<TTenant>>? configure = null) where TTenant : class
    {
        ArgumentNullException.ThrowIfNull(members);
        var options = new TenantOptions<TTenant>(members);
        configure?.Invoke(options);
        TenantOptions = options;
        return this;
    }

    /// <summary>
    /// Adds languages that come with Kalvato: Spanish (es), German (de), French (fr), Portuguese (pt), Arabic (ar), Persian (fa), Dutch (nl),
    /// Polish (pl), Lithuanian (lt), Ukrainian (uk), Russian (ru), Turkish (tr), Hindi (hi), Japanese (ja) and Simplified Chinese (zh).
    /// Labels of your own stay English until you translate them with <see cref="AddLanguage(string, string, string)"/>.
    /// </summary>
    /// <param name="codes">The language tags. Without any, all of them are added.</param>
    /// <example><c>panel.AddLanguages("es", "fr")</c></example>
    public PanelBuilder AddLanguages(params string[] codes)
    {
        ArgumentNullException.ThrowIfNull(codes);
        foreach (var code in codes.Length == 0 ? PanelLanguage.BuiltIn.Keys : codes)
        {
            var language = PanelLanguage.ReadBuiltIn(code);

            // The words of the app win, also when it added them first.
            var own = _languages.Find(item => item.Code.Equals(language.Code, StringComparison.OrdinalIgnoreCase));
            AddLanguage(language);
            if (own is not null)
            {
                AddLanguage(own);
            }
        }

        return this;
    }

    /// <summary>Adds a language. People pick theirs in the menu below their name.</summary>
    /// <param name="code">The language tag, for example "fa" or "pt-BR".</param>
    /// <param name="name">The name of the language in that language.</param>
    /// <param name="file">A JSON file with the English texts and their translations. It can hold your own labels too. Call this again to add more files to the same language.</param>
    public PanelBuilder AddLanguage(string code, string name, string file) => AddLanguage(PanelLanguage.Read(Tag(code), name, file));

    /// <summary>Adds a language. People pick theirs in the menu below their name.</summary>
    /// <param name="code">The language tag, for example "fa" or "pt-BR".</param>
    /// <param name="name">The name of the language in that language.</param>
    /// <param name="words">The translations by English text. It can hold your own labels too.</param>
    public PanelBuilder AddLanguage(string code, string name, IReadOnlyDictionary<string, string> words) => AddLanguage(new PanelLanguage(Tag(code), name, words));

    private PanelBuilder AddLanguage(PanelLanguage language)
    {
        _completeLanguages = null;

        // The texts of the panel and the labels of the app can be in different files.
        if (_languages.FindIndex(item => item.Code.Equals(language.Code, StringComparison.OrdinalIgnoreCase)) is var index and >= 0)
        {
            var words = new Dictionary<string, string>(_languages[index].Words);
            foreach (var (text, translation) in language.Words)
            {
                words[text] = translation;
            }

            _languages[index] = new PanelLanguage(language.Code, language.Name, words);
        }
        else
        {
            _languages.Add(language);
        }

        return this;
    }

    /// <summary>
    /// Translates labels of a plugin. The words count only when the app offers the language, so a plugin can bring many languages
    /// without adding them to the menu. Words of the app and of Kalvato win, and the order of the calls does not matter.
    /// </summary>
    /// <param name="code">The language tag, for example "fa". Words for "pt" also count for "pt-BR".</param>
    /// <param name="words">The translations by English text.</param>
    public PanelBuilder AddWords(string code, IReadOnlyDictionary<string, string> words)
    {
        ArgumentNullException.ThrowIfNull(words);
        _extraWords.Add((Tag(code), words));
        _completeLanguages = null;
        return this;
    }

    /// <summary>
    /// Translates labels of a plugin with a JSON file that is an embedded resource. The words count only when the app offers the language.
    /// Words of the app and of Kalvato win, and the order of the calls does not matter.
    /// </summary>
    /// <param name="code">The language tag, for example "fa". Words for "pt" also count for "pt-BR".</param>
    /// <param name="assembly">The assembly with the file.</param>
    /// <param name="resourceName">The full name of the embedded resource. It holds one object with the English texts and their translations.</param>
    public PanelBuilder AddWords(string code, Assembly assembly, string resourceName)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        using var stream = Resource(assembly, resourceName);
        return AddWords(code, PanelLanguage.ReadWords(stream, resourceName));
    }

    private PanelLanguage WithExtraWords(PanelLanguage language)
    {
        // Words for exactly this language come before those for the language without its region.
        var extra = _extraWords.Where(item => item.Code.Equals(language.Code, StringComparison.OrdinalIgnoreCase))
            .Concat(_extraWords.Where(item => language.Code.StartsWith(item.Code + "-", StringComparison.OrdinalIgnoreCase))).ToList();
        if (extra.Count == 0)
        {
            return language;
        }

        var words = new Dictionary<string, string>(language.Words);
        foreach (var (text, translation) in extra.SelectMany(item => item.Words))
        {
            words.TryAdd(text, translation);
        }

        return new PanelLanguage(language.Code, language.Name, words);
    }

    private static Stream Resource(Assembly assembly, string name) => assembly.GetManifestResourceStream(name)
        ?? throw new KalvatoConfigurationException($"'{name}' is not an embedded resource of {assembly.GetName().Name}.");

    // The tag becomes part of the page and of a cookie.
    private static string Tag(string code) => code is { Length: > 1 and < 36 } && code.All(letter => char.IsAsciiLetterOrDigit(letter) || letter == '-')
        ? code : throw new KalvatoConfigurationException($"'{code}' is not a language tag. Use one such as \"fa\" or \"pt-BR\".");

    /// <summary>Adds links and sets up groups of the menu.</summary>
    public PanelBuilder Menu(Action<MenuBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        configure(MenuItems);
        return this;
    }

    /// <summary>Adds a page whose content is a component that a script registered.</summary>
    /// <param name="title">The heading and menu label. The address follows from it.</param>
    /// <param name="component">The name of the component.</param>
    /// <param name="configure">Further settings, such as the data and the policy.</param>
    public PanelBuilder AddPage(string title, string component, Action<CustomPage>? configure = null)
    {
        var page = new CustomPage(Names.Slug(title), title, component);
        configure?.Invoke(page);
        Pages.Add(page);
        return this;
    }

    /// <summary>
    /// Adds a page where people fill in settings of the app. Read them with <see cref="IKalvatoSettings"/>.
    /// With tenants, every tenant has settings of its own.
    /// </summary>
    /// <typeparam name="T">A class with the values. What its properties start with counts until somebody saves the page.</typeparam>
    /// <param name="title">The heading and menu label. The address follows from it.</param>
    /// <param name="configure">Further settings, such as the policy and the form.</param>
    public PanelBuilder AddSettings<T>(string title, Action<SettingsBuilder<T>>? configure = null) where T : class, new()
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        SettingsPages.Add(new(title, typeof(T), definition => configure?.Invoke(new(definition))));
        return this;
    }

    /// <summary>Shows a message at the top of every page.</summary>
    /// <param name="find">Returns the message for this user, or null for none. It runs once a minute for every open page.</param>
    public PanelBuilder ShowBanner(Func<KalvatoContext, Task<Banner?>> find)
    {
        Banner = find;
        return this;
    }

    /// <summary>Shows a message at the top of every page.</summary>
    public PanelBuilder ShowBanner(Banner banner) => ShowBanner(_ => Task.FromResult<Banner?>(banner));

    /// <summary>Loads a script in the browser that adds components, for example "/admin-widgets.js" from your wwwroot folder.</summary>
    /// <param name="address">A path of the site that starts with a slash.</param>
    public PanelBuilder AddScript(string address)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (!address.StartsWith('/') || address.StartsWith("//", StringComparison.Ordinal))
        {
            throw new KalvatoConfigurationException($"The script '{address}' must come from the same site, because the panel does not run code from elsewhere. Start the address with a slash.");
        }

        Scripts.Add(new PanelScript(address, null));
        return this;
    }

    /// <summary>Loads a script that is an embedded resource. Packages use this to bring their own components.</summary>
    /// <param name="assembly">The assembly with the script.</param>
    /// <param name="resourceName">The full name of the embedded resource.</param>
    public PanelBuilder AddScript(Assembly assembly, string resourceName)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        using var stream = Resource(assembly, resourceName);
        var content = new byte[stream.Length];
        stream.ReadExactly(content);
        Scripts.Add(new PanelScript(null, content));
        return this;
    }

    /// <summary>Adds everything that a plugin brings.</summary>
    public PanelBuilder AddPlugin(IKalvatoPlugin plugin)
    {
        ArgumentNullException.ThrowIfNull(plugin);
        plugin.Configure(this);
        return this;
    }

    /// <summary>Adds a resource.</summary>
    /// <typeparam name="TResource">A class that derives from <see cref="Resource{T}"/>.</typeparam>
    public PanelBuilder AddResource<TResource>() where TResource : Resource, new() => AddResource(new TResource());

    /// <summary>Adds a resource.</summary>
    public PanelBuilder AddResource(Resource resource)
    {
        Resources.Add(resource);
        return this;
    }

    /// <summary>Adds every resource and dashboard class in the assembly that contains a type.</summary>
    /// <typeparam name="T">Any type in the assembly.</typeparam>
    public PanelBuilder AddResourcesFromAssemblyContaining<T>() => AddResourcesFrom(typeof(T).Assembly);

    /// <summary>Adds every resource and dashboard class in an assembly, except private classes inside another class.</summary>
    public PanelBuilder AddResourcesFrom(Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        foreach (var type in assembly.GetTypes().Where(type => type is { IsAbstract: false, ContainsGenericParameters: false, IsNestedPrivate: false } && (type.IsSubclassOf(typeof(Resource)) || type.IsSubclassOf(typeof(Dashboard))))
                     .OrderBy(type => type.FullName, StringComparer.Ordinal))
        {
            if (type.GetConstructor(Type.EmptyTypes) is null)
            {
                throw new KalvatoConfigurationException($"{type.Name} needs a constructor without parameters. Get services from the context inside your rules instead.");
            }

            var item = Activator.CreateInstance(type)!;
            if (item is Dashboard dashboard)
            {
                Dashboards.Add(dashboard);
            }
            else
            {
                Resources.Add((Resource)item);
            }
        }

        return this;
    }

    /// <summary>
    /// Shows every table that has no resource class. This also happens when a panel has no resource at all.
    /// </summary>
    /// <param name="where">Chooses which tables to show.</param>
    public PanelBuilder AddAllTables(Func<EntityModel, bool>? where = null)
    {
        AllTables = where ?? (_ => true);
        return this;
    }
}

/// <summary>A script of the app or of a plugin.</summary>
internal sealed record PanelScript(string? Address, byte[]? Content);

/// <summary>A panel after setup.</summary>
public sealed class Panel
{
    private readonly Dictionary<EntityModel, Dictionary<string, List<AccessRule>>> _restrictions = [];

    private Panel(PanelBuilder options) => Options = options;

    /// <summary>The settings.</summary>
    public PanelBuilder Options { get; }

    /// <summary>The name of the panel.</summary>
    public string Name => Options.Name;

    /// <summary>The resources in menu order.</summary>
    public IReadOnlyList<ResourceDefinition> Resources { get; private set; } = [];

    /// <summary>The dashboards in menu order.</summary>
    public IReadOnlyList<DashboardDefinition> Dashboards { get; private set; } = [];

    /// <summary>The settings pages.</summary>
    internal IReadOnlyList<ResourceDefinition> Settings { get; private set; } = [];

    /// <summary>How records belong to tenants. Null when they do not.</summary>
    internal TenantModel? Tenants { get; private set; }

    /// <summary>Finds a resource by the name in its address.</summary>
    public ResourceDefinition? Find(string name) => Resources.FirstOrDefault(resource => resource.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    /// <summary>Finds the first resource of an entity.</summary>
    public ResourceDefinition? Find(EntityModel entity) => Resources.FirstOrDefault(resource => resource.Entity == entity);

    /// <summary>Reads the databases and applies the setup.</summary>
    /// <param name="options">The settings.</param>
    /// <param name="services">Services of a scope.</param>
    /// <param name="cancellationToken">Stops the work.</param>
    public static async Task<Panel> BuildAsync(PanelBuilder options, IServiceProvider services, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        var panel = new Panel(options);
        var models = new List<(IDataProvider Provider, DataModel Model)>();
        foreach (var provider in options.Providers)
        {
            (provider as IPlainSource)?.Expect([.. options.Resources.Where(resource => resource.SourceQuery is null && resource.EntityType != typeof(Row)).Select(resource => (resource.EntityType, resource.SourceTable))]);
            models.Add((provider, await provider.GetModelAsync(services, cancellationToken)));
        }

        var definitions = new List<ResourceDefinition>();
        foreach (var resource in options.Resources)
        {
            var (provider, entity) = await FindSourceAsync(resource, models, services, cancellationToken);
            var name = resource.Name ?? Names.Slug(Names.Plural(resource.SourceQuery is null ? entity.Name : resource.EntityType.Name));
            var definition = new ResourceDefinition(entity, provider, name, resource.EntityType);
            resource.Apply(definition);
            definitions.Add(definition);
        }

        if (options.AllTables is not null || options.Resources.Count == 0)
        {
            var known = definitions.Select(definition => definition.Entity).ToHashSet();
            var schemas = models.SelectMany(item => item.Model.Entities).Select(entity => entity.Schema).Distinct().Count();
            foreach (var (provider, model) in models)
            {
                foreach (var entity in model.Entities.Where(entity => !known.Contains(entity) && (options.AllTables?.Invoke(entity) ?? true)))
                {
                    var slug = Names.Slug(Names.Plural(entity.Name));
                    if (definitions.Exists(definition => definition.Name == slug))
                    {
                        slug = Names.Slug($"{entity.Schema} {Names.Plural(entity.Name)}");
                    }

                    definitions.Add(new ResourceDefinition(entity, provider, slug)
                    {
                        // Large databases use schemas as areas, so the menu follows them.
                        Group = schemas > 1 && entity.Schema is { } schema ? Names.Label(schema) : null,
                        SoftDelete = Defaults.SoftDelete(entity),
                    });
                }
            }
        }

        if (definitions.GroupBy(definition => definition.Name).FirstOrDefault(group => group.Count() > 1) is { } twice)
        {
            throw new KalvatoConfigurationException($"Two resources are called '{twice.Key}'. Override Name in one of them.");
        }

        panel.Resources = [.. definitions.OrderBy(definition => definition.Order)];
        foreach (var definition in definitions)
        {
            Defaults.Complete(definition);
        }

        foreach (var definition in definitions)
        {
            panel.CompleteRelations(definition);
            panel.AddRestrictions(definition);
        }

        if (options.TenantOptions is { } tenants)
        {
            panel.Tenants = TenantModel.Build(tenants, models, definitions);
            foreach (var definition in definitions.SelectMany(definition => definition.Relations.Select(relation => relation.Related).Prepend(definition)))
            {
                panel.Tenants.Check(definition);
            }
        }

        panel.AddDashboards();
        panel.AddSettings();
        if (options.Pages.GroupBy(page => page.Name).FirstOrDefault(group => group.Count() > 1) is { } same)
        {
            throw new KalvatoConfigurationException($"Two pages have the address '{same.Key}'. The address follows from the title, so give one of them another title in AddPage.");
        }

        return panel;
    }

    private void AddSettings()
    {
        if (Options.SettingsPages.Count > 0 && (!Options.Storage.Enabled || Options.Providers.Count == 0))
        {
            throw new KalvatoConfigurationException("Settings pages need a database and Storage.Enabled, because the values are kept there.");
        }

        Settings = [.. Options.SettingsPages.Select(page => page.Build(Options.Providers[0]))];
        if (Settings.GroupBy(page => page.Name).Any(group => group.Count() > 1) || Settings.GroupBy(page => page.Form.Type).Any(group => group.Count() > 1))
        {
            throw new KalvatoConfigurationException("Two settings pages have the same title or the same class.");
        }
    }

    /// <summary>Returns the rules a user must pass to see a value, wherever it is shown.</summary>
    internal IEnumerable<AccessRule> RestrictionsOf(EntityModel entity, string property) =>
        _restrictions.TryGetValue(entity, out var rules) && rules.TryGetValue(property, out var found) ? found : [];

    private static async Task<(IDataProvider Provider, EntityModel Entity)> FindSourceAsync(
        Resource resource, List<(IDataProvider Provider, DataModel Model)> models, IServiceProvider services, CancellationToken cancellationToken)
    {
        if (resource.SourceQuery is { } sql)
        {
            var source = models.Select(model => model.Provider).OfType<IQuerySource>().FirstOrDefault()
                ?? throw new KalvatoConfigurationException($"{resource.GetType().Name} has a SourceQuery, which needs a SQL database. Call AddSql on the panel.");
            return ((IDataProvider)source, await source.DescribeAsync(services, resource.EntityType.Name, sql, resource.SourceKey, cancellationToken));
        }

        foreach (var (provider, model) in models)
        {
            var entity = resource.SourceTable is { } table ? FindTable(model, table)
                : FindEntity(provider, model, resource.EntityType);
            if (entity is not null)
            {
                if (resource.EntityType != typeof(Row))
                {
                    ClassMap.Apply(model, entity, resource.EntityType);
                }

                return (provider, entity);
            }
        }

        throw new KalvatoConfigurationException(
            $"No table was found for {resource.GetType().Name}. " +
            (models.Count == 0 ? "The panel has no database. Call AddEntityFramework, AddSql or AddMongoDB." : $"Check that {resource.EntityType.Name} is in your DbContext, or override SourceTable. For MongoDB, name the collection with Collection<{resource.EntityType.Name}>(...) in AddMongoDB."));
    }

    /// <summary>Finds the table of a class.</summary>
    internal static EntityModel? FindEntity(IDataProvider provider, DataModel model, Type type) =>
        model.Find(type) ?? (provider is IQuerySource or IPlainSource ? ClassMap.FindTable(model, type) : null);

    internal static EntityModel? FindTable(DataModel model, string text)
    {
        var dot = text.IndexOf('.', StringComparison.Ordinal);
        return (dot < 0 ? null : model.Entities.FirstOrDefault(entity => entity.IsTable(text[..dot], text[(dot + 1)..])))
            ?? model.Entities.FirstOrDefault(entity => entity.IsTable(null, text));
    }

    private void AddDashboards()
    {
        var dashboards = new List<DashboardDefinition>();
        foreach (var dashboard in Options.Dashboards)
        {
            var definition = new DashboardDefinition { Name = dashboard.Name, Title = Names.Label(dashboard.Name.Replace('-', ' ')) };
            dashboard.Configure(new DashboardBuilder(this, definition));
            dashboards.Add(definition);
        }

        if (dashboards.GroupBy(dashboard => dashboard.Name).FirstOrDefault(group => group.Count() > 1) is { } twice)
        {
            throw new KalvatoConfigurationException($"Two dashboards are called '{twice.Key}'. Override Name in one of them, or add the dashboard only once.");
        }

        // The first one opens with the panel. One inside a group of the menu is about a smaller part, so it comes later.
        Dashboards = [.. dashboards.OrderBy(dashboard => dashboard.Group is not null).ThenBy(dashboard => dashboard.Order)];
    }

    private void CompleteRelations(ResourceDefinition definition)
    {
        if (definition.Relations.Count == 0)
        {
            foreach (var navigation in definition.Entity.Navigations.Where(n => n.Kind != NavigationKind.Reference).Take(6))
            {
                definition.Relations.Add(new RelationDefinition { Name = navigation.Name, Label = Names.Label(navigation.Name), Navigation = navigation });
            }
        }

        foreach (var relation in definition.Relations)
        {
            var primary = Find(relation.Navigation.Target);
            var related = new ResourceDefinition(relation.Navigation.Target, definition.Provider, primary?.Name ?? Names.Slug(relation.Navigation.Target.Name), primary?.Form.Type) { Primary = primary };
            if (primary is not null)
            {
                (related.Label, related.PluralLabel, related.TitlePath, related.Icon) = (primary.Label, primary.PluralLabel, primary.TitlePath, primary.Icon);
            }

            relation.Configure?.Invoke(related);
            if (primary is not null && related.Table.Columns.Count == 0)
            {
                // The parent is already on the page, so its own column adds nothing.
                related.Table.Columns.AddRange(primary.Table.Columns.Where(column =>
                    column.Path is null || column.Path.Navigations.Count == 0 || !column.Path.Navigations[0].LocalKey.SequenceEqual(relation.Navigation.TargetKey) || relation.Navigation.Kind == NavigationKind.ManyToMany));
                related.Table.DefaultSort.AddRange(primary.Table.DefaultSort);
            }

            if (primary is not null)
            {
                Inherit(related, primary);
            }

            Defaults.Complete(related);
            related.Table.PageSize = Math.Min(related.Table.PageSize, 10);
            relation.Related = related;
            AddRestrictions(related);
        }
    }

    /// <summary>A list on another page works like the resource itself, except where the page says otherwise.</summary>
    private static void Inherit(ResourceDefinition related, ResourceDefinition primary)
    {
        if (related.Form.Fields.Count == 0)
        {
            related.Form.Fields.AddRange(primary.Form.Fields);
            related.Form.Layout.Children.AddRange(primary.Form.Layout.Children);
            related.Form.Layout.Columns = primary.Form.Layout.Columns;
        }

        related.Actions.AddRange(primary.Actions.Where(action => action.NeedsRecord && !related.Actions.Exists(item => item.Name == action.Name)));
        related.SoftDelete ??= primary.SoftDelete;
        related.Writer ??= primary.Writer;
        related.Validators.InsertRange(0, primary.Validators);
        related.BeforeSave.InsertRange(0, primary.BeforeSave);
        related.AfterSave.InsertRange(0, primary.AfterSave);
        related.BeforeDelete.InsertRange(0, primary.BeforeDelete);
        foreach (var (name, rules) in primary.EditRestrictions)
        {
            related.EditRestrictions.TryAdd(name, rules);
        }
    }

    private void AddRestrictions(ResourceDefinition definition)
    {
        if (!_restrictions.TryGetValue(definition.Entity, out var entity))
        {
            _restrictions[definition.Entity] = entity = new(StringComparer.OrdinalIgnoreCase);
        }

        foreach (var (property, rules) in definition.Restrictions)
        {
            entity[property] = [.. entity.GetValueOrDefault(property) ?? [], .. rules];
        }
    }
}
