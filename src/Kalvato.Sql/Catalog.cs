using System.Data.Common;
using Dapper;
using Kalvato.Data;
using Kalvato.Resources;

namespace Kalvato.Sql;

/// <summary>Reads tables, keys and links from the database.</summary>
internal static partial class Catalog
{
    /// <summary>Supabase keeps its own tables beside those of the app, such as the passwords of auth.users. They are only shown when somebody asks for the schema by name.</summary>
    private static readonly HashSet<string> SupabaseSchemas = new(StringComparer.Ordinal)
    {
        "auth", "storage", "realtime", "_realtime", "vault", "extensions", "graphql", "graphql_public", "supabase_functions", "supabase_migrations", "pgsodium", "pgsodium_masks", "pgbouncer", "net", "cron", "_analytics", "_supavisor",
    };

    public static async Task<DataModel> ReadAsync(DbConnection connection, SqlOptions options, CancellationToken cancellationToken)
    {
        var kind = Dialect.For(connection).Kind;
        var (columnSql, indexSql, linkSql) = kind switch
        {
            DatabaseKind.PostgreSql => (PostgresColumns, PostgresIndexes, PostgresLinks),
            DatabaseKind.SqlServer => (SqlServerColumns, SqlServerIndexes, SqlServerLinks),
            DatabaseKind.MySql => (MySqlColumns, MySqlIndexes, MySqlLinks),
            DatabaseKind.Oracle => (OracleColumns, OracleIndexes, OracleLinks),
            _ => (SqliteColumns, SqliteIndexes, SqliteLinks),
        };
        async Task<IEnumerable<T>> ReadAsync<T>(string sql) => await connection.QueryAsync<T>(new CommandDefinition(sql, cancellationToken: cancellationToken));
        if (kind == DatabaseKind.PostgreSql && (await ReadAsync<string>("select version()")).Single().Contains("CockroachDB", StringComparison.Ordinal))
        {
            // Some of the tables that describe a database are built from inner ones there, which newer versions close at first.
            try
            {
                await connection.ExecuteAsync(new CommandDefinition("set allow_unsafe_internals = on", cancellationToken: cancellationToken));
            }
            catch (DbException)
            {
                // Older versions have no such setting, and need none.
            }
        }

        var columns = (await ReadAsync<ColumnRow>(columnSql)).Where(row => options.Schemas.Count == 0 || row.Schema.Length == 0 || options.Schemas.Contains(row.Schema)).ToList();
        if (kind == DatabaseKind.PostgreSql && options.Schemas.Count == 0 && columns.Exists(row => SupabaseSchemas.Contains(row.Schema))
            && await connection.ExecuteScalarAsync<int>(new CommandDefinition("select count(*)::int from pg_roles where rolname = 'supabase_admin'", cancellationToken: cancellationToken)) > 0)
        {
            columns.RemoveAll(row => SupabaseSchemas.Contains(row.Schema));
        }

        var indexes = (await ReadAsync<IndexRow>(indexSql)).GroupBy(row => (row.Schema, row.Table, row.Name)).ToList();
        var links = (await ReadAsync<LinkRow>(linkSql)).GroupBy(row => (row.Schema, row.Table, row.Name)).ToList();
        if (kind == DatabaseKind.Oracle)
        {
            // The tables of the user need no schema in front of their name.
            var own = (await ReadAsync<string>("select sys_context('userenv', 'current_schema') from dual")).Single();
            columns.ForEach(row => row.Schema = row.Schema == own ? "" : row.Schema);
            links = [.. links.SelectMany(group => group).Select(row =>
            {
                (row.Schema, row.TargetSchema) = (row.Schema == own ? "" : row.Schema, row.TargetSchema == own ? "" : row.TargetSchema);
                return row;
            }).GroupBy(row => (row.Schema, row.Table, row.Name))];
            indexes = [.. indexes.SelectMany(group => group).Select(row =>
            {
                row.Schema = row.Schema == own ? "" : row.Schema;
                return row;
            }).GroupBy(row => (row.Schema, row.Table, row.Name))];
        }

        var enums = kind == DatabaseKind.PostgreSql
            ? (await ReadAsync<(string Type, string Label)>(PostgresEnums)).GroupBy(row => row.Type).ToDictionary(group => group.Key, group => group.Select(row => row.Label).ToList())
            : [];

        var entities = new Dictionary<(string Schema, string Table), EntityModel>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var table in columns.GroupBy(row => (row.Schema, row.Table)))
        {
            var own = indexes.Where(index => index.Key.Schema == table.Key.Schema && index.Key.Table == table.Key.Table).ToList();
            var primary = own.Find(index => index.First().IsPrimary)?.OrderBy(row => row.Position).Select(row => row.Column).ToList() ?? [];
            var properties = Properties(table, own, primary, enums, kind);
            var name = Names.Pascal(Names.Singular(Lower(table.Key.Table)));
            if (!names.Add(name))
            {
                names.Add(name = Names.Pascal(table.Key.Schema) + name);
            }

            var first = table.First();
            entities[table.Key] = new EntityModel
            {
                Name = name,
                Schema = Schema(table.Key.Schema),
                Table = table.Key.Table,
                Comment = first.TableComment,
                IsReadOnly = options.ReadOnly || first.IsView || primary.Count == 0 || !primary.TrueForAll(key => properties.Exists(p => p.Column == key)),
                Key = [.. primary.Select(key => properties.Find(p => p.Column == key)?.Name).OfType<string>()],
                Properties = properties,
            };
        }

        AddLinks(entities, links);

        // Two foreign keys and nothing else: this is a join table, so it is a link and not a page.
        var joins = FindJoins(entities, links);
        foreach (var (table, first, second) in joins)
        {
            AddJoin(entities, table, first, second);
            AddJoin(entities, table, second, first);
        }

        var joinTables = joins.Select(join => join.Table).ToHashSet();
        return new DataModel { Entities = [.. entities.Where(pair => !joinTables.Contains(pair.Key)).Select(pair => pair.Value).OrderBy(entity => entity.Name, StringComparer.Ordinal)] };
    }

    /// <summary>Oracle writes names in capitals unless they are quoted.</summary>
    private static string Lower(string name) => name.Any(char.IsLower) ? name : name.ToLowerInvariant();

    /// <summary>Finds the .NET type for a database type.</summary>
    public static (Type Type, bool AsText) MapType(string type, DatabaseKind kind) => (kind switch
    {
        DatabaseKind.PostgreSql => PostgresType(type),
        DatabaseKind.SqlServer => SqlServerType(type),
        DatabaseKind.MySql => MySqlType(type),
        DatabaseKind.Oracle => OracleType(type),
        _ => SqliteType(type),
    }) is { } known ? (known, false) : (typeof(string), true);

    private static Type? PostgresType(string type) => type switch
    {
        "int2" => typeof(short),
        "int4" => typeof(int),
        "int8" => typeof(long),
        "numeric" => typeof(decimal),
        "float4" => typeof(float),
        "float8" => typeof(double),
        "bool" => typeof(bool),
        "text" or "varchar" or "bpchar" or "citext" or "name" or "xml" or "json" or "jsonb" => typeof(string),
        "uuid" => typeof(Guid),
        "date" => typeof(DateOnly),
        "timestamp" or "timestamptz" => typeof(DateTime),
        "time" => typeof(TimeOnly),
        "interval" => typeof(TimeSpan),
        "bytea" => typeof(byte[]),
        _ => null,
    };

    private static Type? SqlServerType(string type) => type switch
    {
        "tinyint" => typeof(byte),
        "smallint" => typeof(short),
        "int" => typeof(int),
        "bigint" => typeof(long),
        "bit" => typeof(bool),
        "decimal" or "numeric" or "money" or "smallmoney" => typeof(decimal),
        "float" => typeof(double),
        "real" => typeof(float),
        "char" or "varchar" or "text" or "nchar" or "nvarchar" or "ntext" or "xml" or "sysname" => typeof(string),
        "uniqueidentifier" => typeof(Guid),
        "date" => typeof(DateOnly),
        "datetime" or "datetime2" or "smalldatetime" => typeof(DateTime),
        "datetimeoffset" => typeof(DateTimeOffset),
        "time" => typeof(TimeOnly),
        "binary" or "varbinary" or "image" or "timestamp" or "rowversion" => typeof(byte[]),
        _ => null,
    };

    private static List<PropertyModel> Properties(
        IEnumerable<ColumnRow> rows, List<IGrouping<(string, string, string), IndexRow>> indexes, List<string> primary,
        Dictionary<string, List<string>> enums, DatabaseKind kind)
    {
        var properties = new List<PropertyModel>();
        foreach (var row in rows.OrderBy(row => row.Position))
        {
            // These SQL Server types need client libraries or cannot be turned into text.
            if (kind == DatabaseKind.SqlServer && row.Type is "geography" or "geometry" or "hierarchyid" or "sql_variant")
            {
                continue;
            }

            // Oracle has no general way to turn an object, a spatial shape or a very old LONG column into text.
            if (kind == DatabaseKind.Oracle && OracleType(row.Type) is null && !row.Type.EndsWith("rowid", StringComparison.Ordinal))
            {
                continue;
            }

            var values = kind == DatabaseKind.MySql && row.Type == "enum" ? DatabaseValue.EnumValues(row.FullType) : enums.GetValueOrDefault(row.FullType);
            var (type, asText) = MapType(row.Type, kind);
            var name = Names.Pascal(row.Column);
            while (properties.Exists(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
            {
                name += "2";
            }

            var isToken = kind == DatabaseKind.SqlServer && row.Type is "timestamp" or "rowversion";
            properties.Add(new PropertyModel
            {
                Name = name,
                Column = row.Column,
                ColumnType = row.FullType,
                Type = type,
                ReadAsText = asText && values is null,
                IsLoose = kind is DatabaseKind.Sqlite or DatabaseKind.Oracle,
                EnumValues = values,
                IsNullable = row.IsNullable,
                IsKey = primary.Contains(row.Column),
                IsGenerated = row.HasDefault || row.IsIdentity || isToken,
                IsReadOnly = row.IsComputed || isToken || (row.IsIdentity && !primary.Contains(row.Column)) || (asText && values is null),
                IsConcurrencyToken = isToken,
                IsUnique = indexes.Exists(index => index.Count() == 1 && index.First() is { IsUnique: true } only && only.Column == row.Column),
                IsIndexed = indexes.Exists(index => index.Any(item => item.Position == 1 && item.Column == row.Column)),
                MaxLength = row.MaxLength > 0 ? row.MaxLength : null,
                Precision = row.Precision,
                Scale = row.Scale,
                IsUtc = row.Type == "timestamptz",
                Comment = row.Comment,
            });
        }

        return properties;
    }

    private static void AddLinks(Dictionary<(string Schema, string Table), EntityModel> entities, List<IGrouping<(string Schema, string Table, string Name), LinkRow>> links)
    {
        foreach (var link in links)
        {
            var first = link.First();
            if (!entities.TryGetValue((link.Key.Schema, link.Key.Table), out var child) || !entities.TryGetValue((first.TargetSchema, first.TargetTable), out var parent))
            {
                continue;
            }

            var pairs = link.OrderBy(row => row.Position)
                .Select(row => (Child: child.Properties.FirstOrDefault(p => p.Column == row.Column), Parent: parent.Properties.FirstOrDefault(p => p.Column == row.TargetColumn))).ToList();
            if (pairs.Exists(pair => pair.Child is null || pair.Parent is null))
            {
                continue;
            }

            string[] childKey = [.. pairs.Select(pair => pair.Child!.Name)];
            string[] parentKey = [.. pairs.Select(pair => pair.Parent!.Name)];
            var role = pairs.Count == 1 ? WithoutId(childKey[0], parentKey[0]) : parent.Name;
            var name = Free(child, role is { Length: > 0 } ? role : parent.Name);
            child.AddNavigation(new NavigationModel
            {
                Name = name,
                Kind = NavigationKind.Reference,
                Target = parent,
                LocalKey = childKey,
                TargetKey = parentKey,
                HoldsForeignKey = true,
                IsRequired = !pairs.Exists(pair => pair.Child!.IsNullable),
            });

            // A foreign key that is also unique points to at most one row.
            var isSingle = pairs.Count == 1 && (pairs[0].Child!.IsUnique || child.Key is [var only] && only == childKey[0]);
            var many = isSingle ? child.Name : Names.Pascal(Names.Plural(string.Join(' ', Names.Words(child.Name))));
            var isMainRole = role == parent.Name || links.Count(other => other.Key.Table == link.Key.Table && other.Key.Schema == link.Key.Schema
                && other.First().TargetTable == first.TargetTable && other.First().TargetSchema == first.TargetSchema) == 1;
            parent.AddNavigation(new NavigationModel
            {
                Name = Free(parent, isMainRole ? many : $"{many}As{name}"),
                Kind = isSingle ? NavigationKind.Reference : NavigationKind.Collection,
                Target = child,
                LocalKey = parentKey,
                TargetKey = childKey,
                CascadesDelete = first.Cascades,
            });
        }
    }

    private static List<((string Schema, string Table) Table, LinkRow[] First, LinkRow[] Second)> FindJoins(
        Dictionary<(string Schema, string Table), EntityModel> entities, List<IGrouping<(string Schema, string Table, string Name), LinkRow>> links)
    {
        var joins = new List<((string, string), LinkRow[], LinkRow[])>();
        foreach (var (table, entity) in entities)
        {
            var own = links.Where(link => link.Key.Schema == table.Schema && link.Key.Table == table.Table).Select(link => link.OrderBy(row => row.Position).ToArray()).ToList();
            if (own.Count == 2 && entity.Key.Count > 1 && entity.Properties.Count == entity.Key.Count && own[0].Length + own[1].Length == entity.Key.Count)
            {
                joins.Add((table, own[0], own[1]));
            }
        }

        return joins;
    }

    private static void AddJoin(Dictionary<(string Schema, string Table), EntityModel> entities, (string Schema, string Table) table, LinkRow[] local, LinkRow[] target)
    {
        if (!entities.TryGetValue((local[0].TargetSchema, local[0].TargetTable), out var from) || !entities.TryGetValue((target[0].TargetSchema, target[0].TargetTable), out var to))
        {
            return;
        }

        // The join table itself is no longer a page, so the link to it goes away.
        from.RemoveNavigations(entities[table]);
        from.AddNavigation(new NavigationModel
        {
            Name = Free(from, Names.Pascal(Names.Plural(string.Join(' ', Names.Words(to.Name))))),
            Kind = NavigationKind.ManyToMany,
            Target = to,
            LocalKey = [.. local.Select(row => from.Properties.First(p => p.Column == row.TargetColumn).Name)],
            TargetKey = [.. target.Select(row => to.Properties.First(p => p.Column == row.TargetColumn).Name)],
            Join = new JoinTable(Schema(table.Schema), table.Table, [.. local.Select(row => row.Column)], [.. target.Select(row => row.Column)]),
        });
    }

    /// <summary>Databases without schemas give an empty name.</summary>
    private static string? Schema(string name) => name.Length == 0 ? null : name;

    private static string WithoutId(string name, string targetKey) =>
        name.Length > targetKey.Length && name.EndsWith(targetKey, StringComparison.OrdinalIgnoreCase) ? name[..^targetKey.Length]
        : name.Length > 2 && name.EndsWith("Id", StringComparison.Ordinal) ? name[..^2] : "";

    private static string Free(EntityModel entity, string name)
    {
        while (entity.FindProperty(name) is not null || entity.FindNavigation(name) is not null)
        {
            name += "Link";
        }

        return name;
    }

    private sealed class ColumnRow
    {
        public string Schema { get; set; } = "";
        public string Table { get; set; } = "";
        public string Column { get; set; } = "";
        public string Type { get; set; } = "";
        public string FullType { get; set; } = "";
        public int Position { get; set; }
        public int? MaxLength { get; set; }
        public int? Precision { get; set; }
        public int? Scale { get; set; }
        public bool IsView { get; set; }
        public bool IsNullable { get; set; }
        public bool HasDefault { get; set; }
        public bool IsIdentity { get; set; }
        public bool IsComputed { get; set; }
        public string? Comment { get; set; }
        public string? TableComment { get; set; }
    }

    private sealed class IndexRow
    {
        public string Schema { get; set; } = "";
        public string Table { get; set; } = "";
        public string Name { get; set; } = "";
        public string Column { get; set; } = "";
        public int Position { get; set; }
        public bool IsPrimary { get; set; }
        public bool IsUnique { get; set; }
    }

    private sealed class LinkRow
    {
        public string Schema { get; set; } = "";
        public string Table { get; set; } = "";
        public string Name { get; set; } = "";
        public string Column { get; set; } = "";
        public string TargetSchema { get; set; } = "";
        public string TargetTable { get; set; } = "";
        public string TargetColumn { get; set; } = "";
        public int Position { get; set; }
        public bool Cascades { get; set; }
    }

    private const string PostgresColumns = """
        select n.nspname as "Schema", c.relname as "Table", a.attname as "Column",
            case when t.typtype = 'd' then bt.typname else t.typname end as "Type",
            case when t.typtype = 'd' then format_type(t.typbasetype, t.typtypmod) else format_type(a.atttypid, null) end as "FullType",
            a.attnum::int as "Position",
            case when t.typname in ('varchar', 'bpchar') and a.atttypmod > 4 then a.atttypmod - 4 end as "MaxLength",
            case when t.typname = 'numeric' and a.atttypmod > 4 then ((a.atttypmod - 4) >> 16) & 65535 end as "Precision",
            case when t.typname = 'numeric' and a.atttypmod > 4 then (a.atttypmod - 4) & 65535 end as "Scale",
            c.relkind in ('v', 'm') as "IsView",
            not a.attnotnull as "IsNullable",
            d.adbin is not null and a.attgenerated = '' as "HasDefault",
            a.attidentity <> '' as "IsIdentity",
            a.attgenerated <> '' as "IsComputed",
            cd.description as "Comment", td.description as "TableComment"
        from pg_class c
        join pg_namespace n on n.oid = c.relnamespace
        join pg_attribute a on a.attrelid = c.oid and a.attnum > 0 and not a.attisdropped
        join pg_type t on t.oid = a.atttypid
        left join pg_type bt on bt.oid = t.typbasetype
        left join pg_description cd on cd.objoid = c.oid and cd.classoid = 'pg_class'::regclass and cd.objsubid = a.attnum
        left join pg_description td on td.objoid = c.oid and td.classoid = 'pg_class'::regclass and td.objsubid = 0
        left join pg_attrdef d on d.adrelid = c.oid and d.adnum = a.attnum
        where c.relkind in ('r', 'v', 'm', 'p', 'f') and c.relispartition is not true
            and n.nspname not in ('pg_catalog', 'information_schema', 'crdb_internal', 'kalvato') and n.nspname not like 'pg\_%'
            and has_table_privilege(c.oid, 'select')
            and not exists (select 1 from pg_depend x where x.objid = c.oid and x.deptype = 'e')
        """;

    private const string PostgresIndexes = """
        select n.nspname as "Schema", c.relname as "Table", i.indexrelid::regclass::text as "Name", a.attname as "Column",
            k.position::int as "Position", i.indisprimary as "IsPrimary", i.indisunique and i.indpred is null as "IsUnique"
        from pg_index i
        join pg_class c on c.oid = i.indrelid
        join pg_namespace n on n.oid = c.relnamespace
        cross join lateral unnest(i.indkey::int2[]) with ordinality as k(number, position)
        join pg_attribute a on a.attrelid = c.oid and a.attnum = k.number
        where n.nspname not in ('pg_catalog', 'information_schema', 'pg_toast') and i.indexprs is null
        """;

    private const string PostgresLinks = """
        select n.nspname as "Schema", c.relname as "Table", f.conname as "Name", a.attname as "Column",
            tn.nspname as "TargetSchema", tc.relname as "TargetTable", ta.attname as "TargetColumn",
            k.position::int as "Position", f.confdeltype = 'c' as "Cascades"
        from pg_constraint f
        join pg_class c on c.oid = f.conrelid
        join pg_namespace n on n.oid = c.relnamespace
        join pg_class tc on tc.oid = f.confrelid
        join pg_namespace tn on tn.oid = tc.relnamespace
        cross join lateral unnest(f.conkey, f.confkey) with ordinality as k(source, target, position)
        join pg_attribute a on a.attrelid = c.oid and a.attnum = k.source
        join pg_attribute ta on ta.attrelid = tc.oid and ta.attnum = k.target
        where f.contype = 'f'
        order by a.attnum
        """;

    private const string PostgresEnums = """
        select format_type(t.oid, null), e.enumlabel
        from pg_enum e
        join pg_type t on t.oid = e.enumtypid
        order by t.oid, e.enumsortorder
        """;

    private const string SqlServerColumns = """
        select s.name as [Schema], o.name as [Table], c.name as [Column], b.name as [Type],
            case when b.name in ('char', 'varchar', 'nchar', 'nvarchar', 'binary', 'varbinary')
                then b.name + '(' + case when c.max_length = -1 then 'max' else cast(case when b.name like 'n%' then c.max_length / 2 else c.max_length end as varchar(10)) end + ')'
                else b.name end as [FullType],
            c.column_id as [Position],
            case when b.name in ('char', 'varchar') then nullif(cast(c.max_length as int), -1)
                when b.name in ('nchar', 'nvarchar') then case when c.max_length = -1 then null else c.max_length / 2 end end as [MaxLength],
            case when b.name in ('decimal', 'numeric') then cast(c.precision as int) end as [Precision],
            case when b.name in ('decimal', 'numeric') then cast(c.scale as int) end as [Scale],
            cast(case when o.type = 'V' then 1 else 0 end as bit) as [IsView],
            c.is_nullable as [IsNullable],
            cast(case when c.default_object_id <> 0 then 1 else 0 end as bit) as [HasDefault],
            c.is_identity as [IsIdentity],
            c.is_computed as [IsComputed],
            cast(pc.value as nvarchar(4000)) as [Comment],
            cast(pt.value as nvarchar(4000)) as [TableComment]
        from sys.objects o
        join sys.schemas s on s.schema_id = o.schema_id
        join sys.columns c on c.object_id = o.object_id
        join sys.types t on t.user_type_id = c.user_type_id
        join sys.types b on b.user_type_id = case when t.is_user_defined = 1 and t.is_assembly_type = 0 then t.system_type_id else t.user_type_id end
        left join sys.extended_properties pc on pc.class = 1 and pc.major_id = o.object_id and pc.minor_id = c.column_id and pc.name = 'MS_Description'
        left join sys.extended_properties pt on pt.class = 1 and pt.major_id = o.object_id and pt.minor_id = 0 and pt.name = 'MS_Description'
        where o.type in ('U', 'V') and o.is_ms_shipped = 0 and s.name <> 'kalvato' and o.name <> 'sysdiagrams'
        """;

    private const string SqlServerIndexes = """
        select s.name as [Schema], o.name as [Table], i.name as [Name], c.name as [Column],
            cast(ic.key_ordinal as int) as [Position], i.is_primary_key as [IsPrimary],
            cast(case when i.is_unique = 1 and (i.has_filter = 0 or i.filter_definition like '%IS NOT NULL%') then 1 else 0 end as bit) as [IsUnique]
        from sys.indexes i
        join sys.objects o on o.object_id = i.object_id and o.is_ms_shipped = 0
        join sys.schemas s on s.schema_id = o.schema_id
        join sys.index_columns ic on ic.object_id = i.object_id and ic.index_id = i.index_id and ic.key_ordinal > 0
        join sys.columns c on c.object_id = i.object_id and c.column_id = ic.column_id
        where i.name is not null
        """;

    private const string SqlServerLinks = """
        select s.name as [Schema], o.name as [Table], f.name as [Name], c.name as [Column],
            ts.name as [TargetSchema], t.name as [TargetTable], tc.name as [TargetColumn],
            fc.constraint_column_id as [Position], cast(case when f.delete_referential_action = 1 then 1 else 0 end as bit) as [Cascades]
        from sys.foreign_keys f
        join sys.foreign_key_columns fc on fc.constraint_object_id = f.object_id
        join sys.objects o on o.object_id = f.parent_object_id
        join sys.schemas s on s.schema_id = o.schema_id
        join sys.columns c on c.object_id = o.object_id and c.column_id = fc.parent_column_id
        join sys.objects t on t.object_id = f.referenced_object_id
        join sys.schemas ts on ts.schema_id = t.schema_id
        join sys.columns tc on tc.object_id = t.object_id and tc.column_id = fc.referenced_column_id
        order by c.column_id
        """;
}
