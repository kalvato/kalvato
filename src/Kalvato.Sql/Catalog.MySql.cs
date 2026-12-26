namespace Kalvato.Sql;

/// <summary>What MySQL and MariaDB say about their tables. A connection sees one database, so there is no schema.</summary>
internal static partial class Catalog
{
    /// <summary>Takes the types as the catalog writes them, such as "int unsigned", and as the driver writes them, such as "INT UNSIGNED".</summary>
    private static Type? MySqlType(string type) => type.Split('(')[0] switch
    {
        _ when type.StartsWith("tinyint(1)", StringComparison.Ordinal) || type is "bool" or "boolean" or "bit(1)" => typeof(bool),
        _ when type is "char(36)" => typeof(Guid),
        _ when type.Contains("unsigned", StringComparison.Ordinal) => type.Split(' ', '(')[0] switch
        {
            "tinyint" => typeof(byte),
            "smallint" or "mediumint" => typeof(int),
            "int" or "integer" => typeof(long),
            "bigint" or "decimal" => typeof(decimal),
            "float" => typeof(float),
            "double" => typeof(double),
            _ => null,
        },
        "tinyint" or "smallint" => typeof(short),
        "mediumint" or "int" or "integer" or "year" => typeof(int),
        "bigint" or "bit" => typeof(long),
        "decimal" or "numeric" => typeof(decimal),
        "float" => typeof(float),
        "double" => typeof(double),
        "char" or "varchar" or "tinytext" or "text" or "mediumtext" or "longtext" or "enum" or "set" or "json" => typeof(string),
        "uuid" => typeof(Guid),
        "date" => typeof(DateOnly),
        "datetime" or "timestamp" => typeof(DateTime),
        "time" => typeof(TimeOnly),
        "binary" or "varbinary" or "tinyblob" or "blob" or "mediumblob" or "longblob" => typeof(byte[]),
        _ => null,
    };

    private const string MySqlColumns = """
        select '' as `Schema`, c.table_name as `Table`, c.column_name as `Column`,
            case when c.data_type = 'enum' then 'enum' else c.column_type end as `Type`, c.column_type as `FullType`,
            c.ordinal_position as `Position`,
            case when c.data_type in ('char', 'varchar') then c.character_maximum_length end as `MaxLength`,
            case when c.data_type = 'decimal' then c.numeric_precision end as `Precision`,
            case when c.data_type = 'decimal' then c.numeric_scale end as `Scale`,
            case when t.table_type = 'BASE TABLE' then 0 else 1 end as `IsView`,
            case when c.is_nullable = 'YES' then 1 else 0 end as `IsNullable`,
            case when c.column_default is not null and c.column_default <> 'NULL' then 1 else 0 end as `HasDefault`,
            case when c.extra like '%auto_increment%' then 1 else 0 end as `IsIdentity`,
            case when c.extra like '%VIRTUAL GENERATED%' or c.extra like '%STORED GENERATED%' then 1 else 0 end as `IsComputed`,
            nullif(c.column_comment, '') as `Comment`,
            case when t.table_type = 'BASE TABLE' then nullif(t.table_comment, '') end as `TableComment`
        from information_schema.columns c
        join information_schema.tables t on t.table_schema = c.table_schema and t.table_name = c.table_name
        where c.table_schema = database() and c.table_name not like 'kalvato|_%' escape '|'
        """;

    private const string MySqlIndexes = """
        select '' as `Schema`, s.table_name as `Table`, s.index_name as `Name`, s.column_name as `Column`, s.seq_in_index as `Position`,
            case when s.index_name = 'PRIMARY' then 1 else 0 end as `IsPrimary`, case when s.non_unique = 0 then 1 else 0 end as `IsUnique`
        from information_schema.statistics s
        where s.table_schema = database() and s.column_name is not null
        """;

    private const string MySqlLinks = """
        select '' as `Schema`, k.table_name as `Table`, k.constraint_name as `Name`, k.column_name as `Column`,
            '' as `TargetSchema`, k.referenced_table_name as `TargetTable`, k.referenced_column_name as `TargetColumn`,
            k.ordinal_position as `Position`, case when r.delete_rule = 'CASCADE' then 1 else 0 end as `Cascades`
        from information_schema.key_column_usage k
        join information_schema.referential_constraints r
            on r.constraint_schema = k.constraint_schema and r.constraint_name = k.constraint_name and r.table_name = k.table_name
        join information_schema.columns c on c.table_schema = k.table_schema and c.table_name = k.table_name and c.column_name = k.column_name
        where k.table_schema = database() and k.referenced_table_schema = database()
        order by c.ordinal_position
        """;
}
