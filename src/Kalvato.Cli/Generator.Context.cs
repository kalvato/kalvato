using System.Globalization;
using System.Text;
using Kalvato.Data;
using Kalvato.Resources;

namespace Kalvato.Cli;

/// <summary>The parts that only EF Core needs.</summary>
internal sealed partial class Generator
{
    private static readonly Dictionary<Type, string> PostgresTypes = new()
    {
        [typeof(string)] = "text",
        [typeof(short)] = "smallint",
        [typeof(int)] = "integer",
        [typeof(long)] = "bigint",
        [typeof(decimal)] = "numeric",
        [typeof(float)] = "real",
        [typeof(double)] = "double precision",
        [typeof(bool)] = "boolean",
        [typeof(Guid)] = "uuid",
        [typeof(DateOnly)] = "date",
        [typeof(DateTime)] = "timestamp with time zone",
        [typeof(TimeOnly)] = "time without time zone",
        [typeof(TimeSpan)] = "interval",
        [typeof(byte[])] = "bytea",
    };

    private static readonly Dictionary<Type, string> SqlServerTypes = new()
    {
        [typeof(string)] = "nvarchar(max)",
        [typeof(byte)] = "tinyint",
        [typeof(short)] = "smallint",
        [typeof(int)] = "int",
        [typeof(long)] = "bigint",
        [typeof(float)] = "real",
        [typeof(double)] = "float",
        [typeof(bool)] = "bit",
        [typeof(Guid)] = "uniqueidentifier",
        [typeof(DateOnly)] = "date",
        [typeof(DateTime)] = "datetime2",
        [typeof(DateTimeOffset)] = "datetimeoffset",
        [typeof(TimeOnly)] = "time",
        [typeof(byte[])] = "varbinary(max)",
    };

    private static readonly Dictionary<Type, string> MySqlTypes = new()
    {
        [typeof(string)] = "longtext",
        [typeof(byte)] = "tinyint unsigned",
        [typeof(short)] = "smallint",
        [typeof(int)] = "int",
        [typeof(long)] = "bigint",
        [typeof(float)] = "float",
        [typeof(double)] = "double",
        [typeof(bool)] = "tinyint(1)",
        [typeof(Guid)] = "char(36)",
        [typeof(DateOnly)] = "date",
        [typeof(DateTime)] = "datetime(6)",
        [typeof(TimeOnly)] = "time(6)",
        [typeof(byte[])] = "longblob",
    };

    private static readonly Dictionary<Type, string> OracleTypes = new()
    {
        [typeof(int)] = "NUMBER(10)",
        [typeof(long)] = "NUMBER(19)",
        [typeof(float)] = "BINARY_FLOAT",
        [typeof(double)] = "BINARY_DOUBLE",
        [typeof(Guid)] = "RAW(16)",
        [typeof(DateTime)] = "TIMESTAMP(7)",
        [typeof(DateTimeOffset)] = "TIMESTAMP(7) WITH TIME ZONE",
        [typeof(byte[])] = "BLOB",
    };

    private static readonly Dictionary<Type, string> SqliteTypes = new()
    {
        [typeof(string)] = "text",
        [typeof(long)] = "integer",
        [typeof(double)] = "real",
        [typeof(byte[])] = "blob",
    };

    private string Enum(string type, string name, IReadOnlyList<string> values)
    {
        var used = new HashSet<string>(StringComparer.Ordinal);
        var code = new StringBuilder();
        foreach (var value in values)
        {
            var member = Names.Pascal(value);
            while (!used.Add(member))
            {
                member += "2";
            }

            code.Append(CultureInfo.InvariantCulture, $"{(code.Length > 0 ? "\n" : "")}    [PgName({Text(value)})]\n    {member},\n");
        }

        return File("using NpgsqlTypes;\n\n", code.Insert(0, $"/// <summary>The database type {EnumName(type).Name}.</summary>\npublic enum {name}\n{{\n").Append("}\n"));
    }

    /// <summary>Splits a name as the database writes it, for example "sales"."order status".</summary>
    private static (string? Schema, string Name) EnumName(string type)
    {
        var parts = new List<string> { "" };
        var isQuoted = false;
        foreach (var letter in type)
        {
            if (letter == '"')
            {
                isQuoted = !isQuoted;
            }
            else if (letter == '.' && !isQuoted)
            {
                parts.Add("");
            }
            else
            {
                parts[^1] += letter;
            }
        }

        return parts.Count > 1 ? (parts[0], parts[^1]) : (null, parts[0]);
    }

    private string Context()
    {
        var code = new StringBuilder();
        code.Append(CultureInfo.InvariantCulture, $"public class {_options.Context}(DbContextOptions<{_options.Context}> options) : DbContext(options)\n{{\n");
        var sets = new HashSet<string>(["Database", "Model", "ChangeTracker", "ContextId"], StringComparer.OrdinalIgnoreCase);
        foreach (var (_, name) in _classes)
        {
            var set = Names.Pascal(Names.Plural(string.Join(' ', Names.Words(name))));
            while (!sets.Add(set) || set == _options.Context)
            {
                set += "Set";
            }

            code.Append(CultureInfo.InvariantCulture, $"    public DbSet<{name}> {set} => Set<{name}>();\n\n");
        }

        code.Append("    protected override void OnModelCreating(ModelBuilder modelBuilder)\n    {\n");
        code.Append(string.Join('\n', _classes.Select(pair => Mapping(pair.Key, pair.Value))));
        code.Append("    }\n}\n");
        return File("using Microsoft.EntityFrameworkCore;\n\n", code);
    }

    private string Mapping(EntityModel entity, string name)
    {
        const string Indent = "            ";
        var code = new StringBuilder($"        modelBuilder.Entity<{name}>(entity =>\n        {{\n");
        var schema = Schema(entity.Schema);
        if (entity.IsReadOnly)
        {
            code.Append(CultureInfo.InvariantCulture, $"{Indent}entity.ToView({Text(entity.Table!)}{schema});\n{Indent}entity.HasNoKey();\n");
        }
        else
        {
            code.Append(CultureInfo.InvariantCulture, $"{Indent}entity.ToTable({Text(entity.Table!)}{schema});\n{Indent}entity.HasKey({Members(entity.Key)});\n");
        }

        foreach (var property in entity.Properties.Where(IsMapped))
        {
            code.Append(CultureInfo.InvariantCulture, $"{Indent}entity.Property(e => e.{property.Name}).HasColumnName({Text(property.Column!)}){Details(entity, property)};\n");
        }

        foreach (var property in entity.Properties.Where(property => property is { IsUnique: true, IsKey: false } && IsMapped(property)))
        {
            code.Append(CultureInfo.InvariantCulture, $"{Indent}entity.HasIndex(e => e.{property.Name}).IsUnique();\n");
        }

        foreach (var navigation in entity.Navigations.Where(navigation => IsMapped(navigation)))
        {
            if (navigation.Kind == NavigationKind.ManyToMany)
            {
                Join(code, Indent, entity, navigation);
            }
            else if (navigation.HoldsForeignKey)
            {
                Link(code, Indent, entity, navigation);
            }
        }

        return code.Append("        });\n").ToString();
    }

    private void Link(StringBuilder code, string indent, EntityModel entity, NavigationModel navigation)
    {
        var back = navigation.Target.Navigations.FirstOrDefault(other => other.Target == entity && !other.HoldsForeignKey && other.Kind != NavigationKind.ManyToMany
            && other.LocalKey.SequenceEqual(navigation.TargetKey) && other.TargetKey.SequenceEqual(navigation.LocalKey));

        // Rows without a key cannot take part in a link from the other side.
        var isMany = back is null || back.Kind == NavigationKind.Collection;
        var name = back is null || entity.IsReadOnly ? "" : $"e => e.{back.Name}";
        code.Append(CultureInfo.InvariantCulture, $"{indent}entity.HasOne(e => e.{navigation.Name}).{(isMany ? "WithMany" : "WithOne")}({name})");
        code.Append(CultureInfo.InvariantCulture, $".HasForeignKey{(isMany ? "" : $"<{_classes[entity]}>")}({Members(navigation.LocalKey)})");
        if (!navigation.TargetKey.SequenceEqual(navigation.Target.Key))
        {
            code.Append(CultureInfo.InvariantCulture, $".HasPrincipalKey{(isMany ? "" : $"<{_classes[navigation.Target]}>")}({Members(navigation.TargetKey)})");
        }

        code.Append(CultureInfo.InvariantCulture, $".OnDelete(DeleteBehavior.{(back?.CascadesDelete == true ? "Cascade" : "NoAction")});\n");
    }

    private void Join(StringBuilder code, string indent, EntityModel entity, NavigationModel navigation)
    {
        var join = navigation.Join!;
        var back = navigation.Target.Navigations.FirstOrDefault(other => other.Join is { } same && same != join && same.Schema == join.Schema && same.Table == join.Table
            && same.LocalColumns.SequenceEqual(join.TargetColumns));

        // Both sides describe the same table, so only the first one is written.
        if (back is not null && (string.CompareOrdinal(_classes[entity], _classes[navigation.Target]) is var order && (order > 0 || (order == 0 && string.CompareOrdinal(navigation.Name, back.Name) > 0))))
        {
            return;
        }

        code.Append($$"""
            {{indent}}entity.HasMany(e => e.{{navigation.Name}}).WithMany({{(back is null ? "" : $"e => e.{back.Name}")}}).UsingEntity<Dictionary<string, object>>(
            {{indent}}    {{Text(join.Table)}},
            {{indent}}    right => right.HasOne<{{_classes[navigation.Target]}}>().WithMany().HasForeignKey({{Texts(join.TargetColumns)}}),
            {{indent}}    left => left.HasOne<{{_classes[entity]}}>().WithMany().HasForeignKey({{Texts(join.LocalColumns)}}),
            {{indent}}    link =>
            {{indent}}    {
            {{indent}}        link.ToTable({{Text(join.Table)}}{{Schema(join.Schema)}});
            {{indent}}        link.HasKey({{Texts([.. join.LocalColumns, .. join.TargetColumns])}});
            {{indent}}    });

            """.ReplaceLineEndings("\n"));
    }

    private string Details(EntityModel entity, PropertyModel property)
    {
        var code = "";
        if (property.IsConcurrencyToken)
        {
            return ".IsRowVersion()";
        }

        var type = property.ColumnType ?? "";
        if (property.Type == typeof(decimal) && property is { Precision: { } precision, Scale: { } scale })
        {
            code += $".HasPrecision({precision}, {scale})";
        }
        else if (!IsEnum(property))
        {
            // The length on the class is enough for the usual text type.
            var usual = property.Type == typeof(string) && property.MaxLength is { } length
                ? _options.Kind switch
                {
                    DatabaseKind.PostgreSql => type == "character varying",
                    DatabaseKind.SqlServer => type == $"nvarchar({length})",
                    DatabaseKind.MySql => type == $"varchar({length})",
                    DatabaseKind.Oracle => type == $"NVARCHAR2({length})",
                    _ => false,
                }
                : (_options.Kind switch
                {
                    DatabaseKind.PostgreSql => PostgresTypes,
                    DatabaseKind.SqlServer => SqlServerTypes,
                    DatabaseKind.MySql => MySqlTypes,
                    DatabaseKind.Oracle => OracleTypes,
                    _ => SqliteTypes,
                }).GetValueOrDefault(property.Type) == type;
            if (!usual)
            {
                code += $".HasColumnType({Text(_options.Kind == DatabaseKind.PostgreSql && property.MaxLength is { } max && !type.Contains('(', StringComparison.Ordinal) ? $"{type}({max})" : type)})";
            }
        }

        if (property.IsReadOnly)
        {
            return code + ".ValueGeneratedOnAddOrUpdate()";
        }

        var canBeGenerated = property.Type == typeof(Guid) || Defaults.IsDate(property.Type) || (property.IsKey && Defaults.IsWholeNumber(property.Type));
        return property.IsGenerated && canBeGenerated ? code + ".ValueGeneratedOnAdd()"
            : property.IsKey && entity.Key.Count == 1 && !entity.IsReadOnly ? code + ".ValueGeneratedNever()" : code;
    }

    /// <summary>MySQL and SQLite have no schemas inside a database.</summary>
    private static string Schema(string? name) => name is null ? "" : ", " + Text(name);

    private static string Members(IReadOnlyList<string> names) => names.Count == 1 ? $"e => e.{names[0]}" : $"e => new {{ {string.Join(", ", names.Select(name => "e." + name))} }}";

    private static string Texts(IReadOnlyList<string> names) => string.Join(", ", names.Select(Text));
}
