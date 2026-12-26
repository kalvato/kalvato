namespace Kalvato.Sql;

/// <summary>What SQLite says about its tables. The type of a column is only a word there, so it is read the way SQLite reads it.</summary>
internal static partial class Catalog
{
    private static Type? SqliteType(string type)
    {
        var name = type.Split('(')[0].Trim();
        bool Has(params string[] words) => Array.Exists(words, word => name.Contains(word, StringComparison.Ordinal));
        return name switch
        {
            "" => null,
            "bool" or "boolean" or "bit" => typeof(bool),
            "tinyint" when type == "tinyint(1)" => typeof(bool),
            "date" => typeof(DateOnly),
            "time" => typeof(TimeOnly),
            "datetimeoffset" => typeof(DateTimeOffset),
            _ when Has("int") => typeof(long),
            _ when Has("datetime", "timestamp") => typeof(DateTime),
            _ when Has("char", "clob", "text", "json", "guid", "uuid", "uniqueidentifier") => typeof(string),
            _ when Has("blob", "binary") => typeof(byte[]),
            _ when Has("real", "floa", "doub") => typeof(double),
            _ when Has("dec", "num", "money") => typeof(decimal),
            _ => null,
        };
    }

    private const string SqliteColumns = """
        select '' as "Schema", m.name as "Table", c.name as "Column", lower(c.type) as "Type", lower(c.type) as "FullType", c.cid as "Position",
            case when lower(c.type) like '%char%(%)' then cast(substr(c.type, instr(c.type, '(') + 1) as integer) end as "MaxLength",
            case when lower(c.type) like 'dec%(%,%)' or lower(c.type) like 'num%(%,%)' then cast(substr(c.type, instr(c.type, '(') + 1) as integer) end as "Precision",
            case when lower(c.type) like 'dec%(%,%)' or lower(c.type) like 'num%(%,%)' then cast(trim(substr(c.type, instr(c.type, ',') + 1)) as integer) end as "Scale",
            m.type = 'view' as "IsView", c."notnull" = 0 and c.pk = 0 as "IsNullable", c.dflt_value is not null as "HasDefault",
            c.pk = 1 and lower(c.type) = 'integer' and l.wr = 0 and (select count(*) from pragma_table_xinfo(m.name) k where k.pk > 0) = 1 as "IsIdentity",
            c.hidden in (2, 3) as "IsComputed", null as "Comment", null as "TableComment"
        from sqlite_master m
        join pragma_table_list l on l.schema = 'main' and l.name = m.name and l.type in ('table', 'view')
        join pragma_table_xinfo(m.name) c on c.hidden <> 1
        where m.type in ('table', 'view') and m.name not like 'sqlite|_%' escape '|' and m.name not like 'kalvato|_%' escape '|' and m.name <> '__EFMigrationsLock'
        """;

    private const string SqliteIndexes = """
        select '' as "Schema", m.name as "Table", '' as "Name", c.name as "Column", c.pk as "Position", 1 as "IsPrimary", 1 as "IsUnique"
        from sqlite_master m
        join pragma_table_xinfo(m.name) c on c.pk > 0
        where m.type = 'table'
        union all
        select '', m.name, i.name, c.name, c.seqno + 1, 0, i."unique" = 1 and i.partial = 0
        from sqlite_master m
        join pragma_index_list(m.name) i on i.origin <> 'pk'
        join pragma_index_info(i.name) c on c.name is not null
        where m.type = 'table'
        """;

    // A link that does not name its columns points to the primary key. Names can differ in case.
    private const string SqliteLinks = """
        select '' as "Schema", m.name as "Table", cast(f.id as text) as "Name", c.name as "Column", '' as "TargetSchema", t.name as "TargetTable", k.name as "TargetColumn",
            f.seq as "Position", upper(f.on_delete) = 'CASCADE' as "Cascades"
        from sqlite_master m
        join pragma_foreign_key_list(m.name) f
        join pragma_table_xinfo(m.name) c on lower(c.name) = lower(f."from")
        join sqlite_master t on t.type = 'table' and lower(t.name) = lower(f."table")
        join pragma_table_xinfo(t.name) k on case when f."to" is null then k.pk = f.seq + 1 else lower(k.name) = lower(f."to") end
        where m.type = 'table'
        order by c.cid
        """;
}
