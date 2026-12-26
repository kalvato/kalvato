using System.Globalization;

namespace Kalvato.Sql;

/// <summary>What Oracle says about its tables. It has one type for all numbers, so the number of digits decides.</summary>
internal static partial class Catalog
{
    /// <summary>Takes the types as the catalog writes them, such as "number(10)", and as the driver calls them, such as "Int32".</summary>
    private static Type? OracleType(string type)
    {
        var name = type.Split('(')[0].Trim();
        if (name == "number")
        {
            var parts = type.Contains('(', StringComparison.Ordinal) ? type[7..^1].Split(',') : [];
            return parts is [var digits] ? int.Parse(digits, CultureInfo.InvariantCulture) switch
            {
                1 => typeof(bool),
                <= 9 => typeof(int),
                <= 19 => typeof(long),
                _ => typeof(decimal),
            } : typeof(decimal);
        }

        return name switch
        {
            "int16" or "int32" => typeof(int),
            "int64" => typeof(long),
            "decimal" => typeof(decimal),
            "float" or "binary_double" or "binarydouble" or "double" => typeof(double),
            "binary_float" or "binaryfloat" or "single" => typeof(float),
            "boolean" => typeof(bool),
            "char" or "nchar" or "varchar2" or "nvarchar2" or "clob" or "nclob" or "json" => typeof(string),
            "date" => typeof(DateTime),
            _ when name.StartsWith("timestamp", StringComparison.Ordinal) => type.EndsWith("with time zone", StringComparison.Ordinal) || name is "timestamptz" ? typeof(DateTimeOffset) : typeof(DateTime),
            "interval day" or "intervalds" => typeof(TimeSpan),
            "raw" when type == "raw(16)" => typeof(Guid),
            "raw" or "blob" => typeof(byte[]),
            _ => null,
        };
    }

    // The default of a column is a LONG, which a statement cannot look into, so its length has to do.
    private const string OracleColumns = """
        select c.owner as "Schema", c.table_name as "Table", c.column_name as "Column", lower(c.full_type) as "Type", c.full_type as "FullType", c.column_id as "Position",
            case when c.data_type like '%CHAR%' then c.char_length end as "MaxLength",
            case when c.data_type = 'NUMBER' and c.data_scale > 0 then c.data_precision end as "Precision",
            case when c.data_type = 'NUMBER' and c.data_scale > 0 then c.data_scale end as "Scale",
            case when t.is_view = 1 or m.mview_name is not null then 1 else 0 end as "IsView",
            case when c.nullable = 'Y' then 1 else 0 end as "IsNullable",
            case when c.default_length > 0 and c.virtual_column = 'NO' then 1 else 0 end as "HasDefault",
            case when c.identity_column = 'YES' then 1 else 0 end as "IsIdentity",
            case when c.virtual_column = 'YES' then 1 else 0 end as "IsComputed",
            cc.comments as "Comment", tc.comments as "TableComment"
        from (
            select a.*, case
                when a.data_type = 'NUMBER' and a.data_precision is not null and a.data_scale = 0 then 'NUMBER(' || a.data_precision || ')'
                when a.data_type = 'NUMBER' and a.data_precision is not null then 'NUMBER(' || a.data_precision || ',' || a.data_scale || ')'
                when a.data_type = 'NUMBER' and a.data_scale = 0 then 'NUMBER(38)'
                when a.data_type like '%CHAR%' then a.data_type || '(' || a.char_length || case when a.char_used = 'C' and a.data_type not like 'N%' then ' CHAR' end || ')'
                when a.data_type = 'RAW' then 'RAW(' || a.data_length || ')'
                else a.data_type end as full_type
            from all_tab_cols a where a.hidden_column = 'NO') c
        join (
            select owner, table_name, 0 as is_view from all_tables where nested = 'NO' and secondary = 'N' and (iot_type is null or iot_type = 'IOT')
            union all select owner, view_name, 1 from all_views) t on t.owner = c.owner and t.table_name = c.table_name
        join all_users u on u.username = c.owner and u.oracle_maintained = 'N'
        left join all_mviews m on m.owner = c.owner and m.mview_name = c.table_name
        left join all_col_comments cc on cc.owner = c.owner and cc.table_name = c.table_name and cc.column_name = c.column_name
        left join all_tab_comments tc on tc.owner = c.owner and tc.table_name = c.table_name
        where c.table_name not like 'KALVATO|_%' escape '|' and c.table_name not like 'BIN$%' and c.table_name not like 'MLOG$%' and c.table_name not like 'RUPD$%'
        """;

    private const string OracleIndexes = """
        select k.owner as "Schema", k.table_name as "Table", k.constraint_name as "Name", k.column_name as "Column", k.position as "Position", 1 as "IsPrimary", 1 as "IsUnique"
        from all_constraints c
        join all_users u on u.username = c.owner and u.oracle_maintained = 'N'
        join all_cons_columns k on k.owner = c.owner and k.constraint_name = c.constraint_name and k.table_name = c.table_name
        where c.constraint_type = 'P'
        union all
        select i.table_owner, i.table_name, i.index_name, k.column_name, k.column_position, 0, case when i.uniqueness = 'UNIQUE' then 1 else 0 end
        from all_indexes i
        join all_users u on u.username = i.table_owner and u.oracle_maintained = 'N'
        join all_ind_columns k on k.index_owner = i.owner and k.index_name = i.index_name
        where not exists (select 1 from all_constraints c where c.owner = i.table_owner and c.table_name = i.table_name and c.constraint_type = 'P' and c.index_name = i.index_name)
        """;

    private const string OracleLinks = """
        select c.owner as "Schema", c.table_name as "Table", c.constraint_name as "Name", k.column_name as "Column",
            t.owner as "TargetSchema", t.table_name as "TargetTable", t.column_name as "TargetColumn",
            k.position as "Position", case when c.delete_rule = 'CASCADE' then 1 else 0 end as "Cascades"
        from all_constraints c
        join all_users u on u.username = c.owner and u.oracle_maintained = 'N'
        join all_cons_columns k on k.owner = c.owner and k.constraint_name = c.constraint_name and k.table_name = c.table_name
        join all_cons_columns t on t.owner = c.r_owner and t.constraint_name = c.r_constraint_name and t.position = k.position
        join all_tab_cols o on o.owner = c.owner and o.table_name = c.table_name and o.column_name = k.column_name
        where c.constraint_type = 'R'
        order by o.column_id
        """;
}
