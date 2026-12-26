using System.Globalization;
using System.Text;
using Kalvato.Data;
using Kalvato.Resources;

namespace Kalvato.Cli;

/// <param name="Namespace">The namespace of every file.</param>
/// <param name="Context">The name of the DbContext, or null to use SQL without EF Core.</param>
/// <param name="Kind">Which database the code is for.</param>
internal sealed record GeneratorOptions(string Namespace, string? Context, DatabaseKind Kind);

/// <summary>Writes classes and resources that show the same panel as the serve command.</summary>
internal sealed partial class Generator
{
    private static readonly HashSet<string> Keywords = new(StringComparer.Ordinal)
    {
        "abstract", "as", "base", "bool", "break", "byte", "case", "catch", "char", "checked", "class", "const", "continue", "decimal", "default", "delegate", "do", "double", "else",
        "enum", "event", "explicit", "extern", "false", "finally", "fixed", "float", "for", "foreach", "goto", "if", "implicit", "in", "int", "interface", "internal", "is", "lock", "long",
        "namespace", "new", "null", "object", "operator", "out", "override", "params", "private", "protected", "public", "readonly", "ref", "return", "sbyte", "sealed", "short", "sizeof",
        "stackalloc", "static", "string", "struct", "switch", "this", "throw", "true", "try", "typeof", "uint", "ulong", "unchecked", "unsafe", "ushort", "using", "virtual", "void", "volatile", "while",
    };

    /// <summary>Names that the generated code needs, and names from namespaces that every project imports.</summary>
    private static readonly string[] Taken =
        ["Resource", "ResourceBuilder", "Kalvato", "System", "Guid", "DateTime", "DateTimeOffset", "DateOnly", "TimeOnly", "TimeSpan", "List", "ICollection", "DbContext", "DbContextOptions", "DbSet", "ModelBuilder",
            "Task", "Thread", "Timer", "Monitor", "Barrier", "File", "Directory", "Path", "Stream", "Environment", "Console", "Action", "Attribute", "Version", "Type", "Random", "Buffer", "Range",
            "Index", "Exception", "Object", "String", "Array", "Enum", "Delegate", "Math", "Convert", "Lookup", "Host", "Route", "Program"];

    private readonly Panel _panel;
    private readonly GeneratorOptions _options;
    private readonly Dictionary<EntityModel, string> _classes = [];
    private readonly Dictionary<string, (string Name, IReadOnlyList<string> Values)> _enums = new(StringComparer.Ordinal);
    private readonly HashSet<string> _names;

    public Generator(Panel panel, GeneratorOptions options)
    {
        (_panel, _options) = (panel, options);
        _names = new(Taken, StringComparer.OrdinalIgnoreCase);
        if (options.Context is not null)
        {
            _names.Add(options.Context);
        }

        foreach (var entity in panel.Resources.Select(resource => resource.Entity))
        {
            // C# does not allow a member with the name of its class, such as a "status" column in a "status" table.
            var hasMember = entity.FindProperty(entity.Name) is not null || entity.FindNavigation(entity.Name) is not null;
            _classes[entity] = Free(hasMember ? entity.Name + "Record" : entity.Name, "Record");
        }

        if (!UsesEf)
        {
            return;
        }

        foreach (var property in panel.Resources.SelectMany(resource => resource.Entity.Properties))
        {
            if (options.Kind == DatabaseKind.PostgreSql && property is { EnumValues: { } values, ColumnType: { } type } && !_enums.ContainsKey(type))
            {
                _enums[type] = (Free(Names.Pascal(EnumName(type).Name), "Value"), values);
            }

            if (property.ReadAsText)
            {
                Skipped.Add($"{panel.Resources.First(resource => resource.Entity.Properties.Contains(property)).Entity.Table}.{property.Column} ({property.ColumnType})");
            }
        }
    }

    /// <summary>Columns that the generated code leaves out.</summary>
    public List<string> Skipped { get; } = [];

    private bool UsesEf => _options.Context is not null;

    public static bool IsKeyword(string text) => Keywords.Contains(text);

    /// <summary>Returns every file with its path inside the output folder.</summary>
    public IReadOnlyDictionary<string, string> Files()
    {
        var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var resource in _panel.Resources)
        {
            var name = _classes[resource.Entity];
            files[$"Entities/{name}.cs"] = Entity(resource.Entity, name);
            files[$"{ResourceName(resource)}.cs"] = Resource(resource, name);
        }

        if (UsesEf)
        {
            foreach (var (type, (name, values)) in _enums)
            {
                files[$"Entities/{name}.cs"] = Enum(type, name, values);
            }

            files[$"{_options.Context}.cs"] = Context();
        }

        return files;
    }

    /// <summary>Shows what to add to Program.cs.</summary>
    public string Program()
    {
        var (connection, use) = _options.Kind switch
        {
            DatabaseKind.PostgreSql => ("NpgsqlConnection", "UseNpgsql(connection"),
            DatabaseKind.SqlServer => ("SqlConnection", "UseSqlServer(connection"),
            DatabaseKind.MySql => ("MySqlConnection", "UseMySql(connection, ServerVersion.AutoDetect(connection)"),
            DatabaseKind.Oracle => ("OracleConnection", "UseOracle(connection"),
            _ => ("SqliteConnection", "UseSqlite(connection"),
        };
        var enums = string.Concat(_enums.Select(pair => $"\n        .MapEnum<{pair.Value.Name}>({Text(EnumName(pair.Key).Name)}{(EnumName(pair.Key).Schema is { } schema ? ", " + Text(schema) : "")})"));
        var setup = UsesEf ? $"  builder.Services.AddDbContext<{_options.Context}>(options => options.{use}{(enums.Length > 0 ? ", database => database" + enums : "")}));\n\n" : "";
        var note = _enums.Count > 0 ? "\nWith EF Core 8, call MapEnum on NpgsqlDataSourceBuilder instead." : "";
        return $$"""

            Add this to Program.cs:

              using Kalvato;
              using {{_options.Namespace}};

              var connection = builder.Configuration.GetConnectionString("Default");
            {{setup}}  builder.Services.AddKalvato(panel =>
              {
                  panel.{{(UsesEf ? $"AddEntityFramework<{_options.Context}>()" : $"AddSql(_ => new {connection}(connection))")}};
                  panel.AddResourcesFromAssemblyContaining<{{ResourceName(_panel.Resources[0])}}>();
              });

              app.MapKalvato("/admin").RequireAuthorization("YourPolicy");
            {{note}}
            """.TrimEnd();
    }

    private string Entity(EntityModel entity, string name)
    {
        var code = new StringBuilder();
        Summary(code, "", entity.Comment ?? $"A row of {entity.Table}.");
        code.Append(CultureInfo.InvariantCulture, $"public class {name}\n{{\n");
        var isFirst = true;
        foreach (var property in entity.Properties.Where(IsMapped))
        {
            if (!isFirst)
            {
                code.Append('\n');
            }

            isFirst = false;
            if (property.Comment is { } comment)
            {
                Summary(code, "    ", comment);
            }

            if (property is { MaxLength: { } length } && property.Type == typeof(string))
            {
                code.Append(CultureInfo.InvariantCulture, $"    [MaxLength({length})]\n");
            }

            var type = TypeName(property);
            var start = property.IsNullable ? "" : property.Type == typeof(string) && !IsEnum(property) ? " = \"\";" : property.Type == typeof(byte[]) ? " = [];" : "";
            code.Append(CultureInfo.InvariantCulture, $"    public {type}{(property.IsNullable ? "?" : "")} {property.Name} {{ get; set; }}{start}\n");
        }

        foreach (var navigation in entity.Navigations.Where(IsMapped))
        {
            var target = _classes[navigation.Target];
            code.Append('\n').Append(navigation.Kind == NavigationKind.Reference
                ? navigation.IsRequired ? $"    public {target} {navigation.Name} {{ get; set; }} = null!;\n" : $"    public {target}? {navigation.Name} {{ get; set; }}\n"
                : $"    public List<{target}> {navigation.Name} {{ get; }} = [];\n");
        }

        code.Append("}\n");
        var usings = entity.Properties.Any(p => IsMapped(p) && p.MaxLength is not null && p.Type == typeof(string)) ? "using System.ComponentModel.DataAnnotations;\n\n" : "";
        return File(usings, code);
    }

    private string Resource(ResourceDefinition resource, string name)
    {
        var entity = resource.Entity;
        var letter = char.ToLowerInvariant(name[0]) is var first && first is >= 'a' and <= 'z' and not ('r' or 't' or 'f') ? first : 'x';
        var code = new StringBuilder();
        code.Append(CultureInfo.InvariantCulture, $"public sealed class {ResourceName(resource)} : Resource<{name}>\n{{\n");
        if (!UsesEf)
        {
            code.Append(CultureInfo.InvariantCulture, $"    public override string? SourceTable => {Text(entity.Schema is { } schema ? $"{schema}.{entity.Table}" : entity.Table!)};\n\n");
        }

        if (Names.Slug(Names.Plural(UsesEf ? name : entity.Name)) != resource.Name)
        {
            code.Append(CultureInfo.InvariantCulture, $"    public override string? Name => {Text(resource.Name)};\n\n");
        }

        code.Append(CultureInfo.InvariantCulture, $"    public override void Configure(ResourceBuilder<{name}> r)\n    {{\n");
        if (UsesEf && name != entity.Name)
        {
            code.Append(CultureInfo.InvariantCulture, $"        r.Label({Text(resource.Label)}, {Text(resource.PluralLabel)});\n");
        }

        if (resource.Group is { } group)
        {
            code.Append(CultureInfo.InvariantCulture, $"        r.Menu({Text(group)});\n");
        }

        if (entity.FindProperty(resource.TitlePath) is not { } title || IsMapped(title))
        {
            code.Append(CultureInfo.InvariantCulture, $"        r.Title({letter} => {letter}.{resource.TitlePath});\n");
        }

        if (resource.SoftDelete is { } deleted && !entity.IsReadOnly)
        {
            code.Append(CultureInfo.InvariantCulture, $"        r.SoftDelete({letter} => {letter}.{deleted.Name});\n");
        }

        var table = new List<string>();
        foreach (var column in resource.Table.Columns.Where(column => IsMapped(column.Path!)))
        {
            table.Add($".Column({letter} => {letter}.{Member(column.Path!)}){(column.IsSearchable ? ".Searchable()" : "")}{(column.IsSortable ? ".Sortable()" : "")}{(column.IsHidden ? ".Hidden()" : "")}");
        }

        foreach (var filter in resource.Table.Filters.Where(filter => filter.Navigation is not null || IsMapped(filter.Path!)))
        {
            table.Add($".Filter({letter} => {letter}.{filter.Navigation?.Name ?? Member(filter.Path!)})");
        }

        foreach (var sort in resource.Table.DefaultSort)
        {
            table.Add($".DefaultSort({letter} => {letter}.{sort.Path}{(sort.Descending ? ", descending: true" : "")})");
        }

        code.Append(CultureInfo.InvariantCulture, $"\n        r.Table(t => t\n            {string.Join("\n            ", table)});\n");
        var fields = resource.Form.Fields.Where(field => field.Navigation is not null || IsMapped(field.Property!)).Select(field => $".Field({letter} => {letter}.{field.Name})").ToList();
        if (!entity.IsReadOnly && fields.Count > 0)
        {
            code.Append(CultureInfo.InvariantCulture, $"\n        r.Form(f => f\n            {string.Join("\n            ", fields)});\n");
        }

        code.Append("    }\n}\n");
        return File("using Kalvato;\nusing Kalvato.Resources;\n\n", code);
    }

    /// <summary>Two classes for tables whose names differ only in the word "resource" would clash.</summary>
    private string ResourceName(ResourceDefinition resource)
    {
        var name = _classes[resource.Entity] + "Resource";
        return _names.Contains(name) ? _classes[resource.Entity] + "PanelResource" : name;
    }

    private bool IsMapped(PropertyModel property) => !UsesEf || !property.ReadAsText;

    private bool IsMapped(DataPath path) => path.Property is null || IsMapped(path.Property);

    private bool IsMapped(NavigationModel navigation) => _classes.ContainsKey(navigation.Target);

    private bool IsEnum(PropertyModel property) => UsesEf && _options.Kind == DatabaseKind.PostgreSql && property.EnumValues is not null;

    private static string Member(DataPath path) =>
        string.Concat(path.Navigations.Select(navigation => navigation.Name + (navigation.IsRequired ? "." : "!."))) + path.Text[(path.Text.LastIndexOf('.') + 1)..];

    private string TypeName(PropertyModel property) => IsEnum(property) ? _enums[property.ColumnType!].Name
        : Type.GetTypeCode(property.Type) switch
        {
            TypeCode.String => "string",
            TypeCode.Boolean => "bool",
            TypeCode.Byte => "byte",
            TypeCode.Int16 => "short",
            TypeCode.Int32 => "int",
            TypeCode.Int64 => "long",
            TypeCode.Decimal => "decimal",
            TypeCode.Double => "double",
            TypeCode.Single => "float",
            _ => property.Type == typeof(byte[]) ? "byte[]" : property.Type.Name,
        };

    private string Free(string name, string suffix)
    {
        while (IsKeyword(name) || !_names.Add(name))
        {
            name += suffix;
        }

        return name;
    }

    private string File(string usings, StringBuilder body) => $"{usings}namespace {_options.Namespace};\n\n{body}";

    private static void Summary(StringBuilder code, string indent, string text)
    {
        var lines = text.Replace("&", "&amp;", StringComparison.Ordinal).Replace("<", "&lt;", StringComparison.Ordinal).Replace(">", "&gt;", StringComparison.Ordinal)
            .ReplaceLineEndings("\n").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        code.Append(lines.Length == 1
            ? $"{indent}/// <summary>{lines[0]}</summary>\n"
            : $"{indent}/// <summary>\n{string.Concat(lines.Select(line => $"{indent}/// {line}\n"))}{indent}/// </summary>\n");
    }

    /// <summary>Writes a text the way C# reads it.</summary>
    private static string Text(string value)
    {
        var text = new StringBuilder("\"");
        foreach (var letter in value)
        {
            text.Append(letter switch
            {
                '"' => "\\\"",
                '\\' => "\\\\",
                _ when char.IsControl(letter) || letter is '\u2028' or '\u2029' or '\u0085' => $"\\u{(int)letter:x4}",
                _ => letter.ToString(),
            });
        }

        return text.Append('"').ToString();
    }
}
