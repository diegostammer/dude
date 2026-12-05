namespace Dude.Sql.Completion;

/// <summary>
/// The signatures of common Transact-SQL built-in functions and system procedures, for parameter info and quick info:
/// each entry is "NAME(parameter, parameter) returns" (overloads one per entry).
/// </summary>
public static class TSqlSignatures
{
    internal static readonly string[] Entries =
    [
        // Strings
        "ASCII(character_expression) int", "CHAR(integer_expression) char(1)", "CHARINDEX(expression_to_find, expression_to_search) bigint or int",
        "CHARINDEX(expression_to_find, expression_to_search, start_location) bigint or int", "CONCAT(string_value1, string_value2, ...) string",
        "CONCAT_WS(separator, argument1, argument2, ...) string", "DIFFERENCE(character_expression, character_expression) int",
        "FORMAT(value, format) nvarchar", "FORMAT(value, format, culture) nvarchar", "LEFT(character_expression, integer_expression) varchar or nvarchar",
        "LEN(string_expression) bigint or int", "LOWER(character_expression) varchar or nvarchar", "LTRIM(character_expression) varchar or nvarchar",
        "LTRIM(character_expression, characters) varchar or nvarchar", "NCHAR(integer_expression) nchar(1)", "PATINDEX(pattern, expression) bigint or int",
        "QUOTENAME(character_string) nvarchar(258)", "QUOTENAME(character_string, quote_character) nvarchar(258)",
        "REPLACE(string_expression, string_pattern, string_replacement) varchar or nvarchar", "REPLICATE(string_expression, integer_expression) varchar or nvarchar",
        "REVERSE(string_expression) varchar or nvarchar", "RIGHT(character_expression, integer_expression) varchar or nvarchar",
        "RTRIM(character_expression) varchar or nvarchar", "RTRIM(character_expression, characters) varchar or nvarchar", "SOUNDEX(character_expression) varchar(4)",
        "SPACE(integer_expression) varchar", "STR(float_expression) char", "STR(float_expression, length, decimal) char",
        "STRING_AGG(expression, separator) varchar or nvarchar", "STRING_ESCAPE(text, type) nvarchar(max)", "STRING_SPLIT(string, separator) table",
        "STRING_SPLIT(string, separator, enable_ordinal) table", "STUFF(character_expression, start, length, replace_with_expression) varchar or nvarchar",
        "SUBSTRING(expression, start, length) varchar, nvarchar or varbinary", "TRANSLATE(input_string, characters, translations) varchar or nvarchar",
        "TRIM(string) varchar or nvarchar", "UNICODE(ncharacter_expression) int", "UPPER(character_expression) varchar or nvarchar",

        // Dates and times
        "CURRENT_TIMESTAMP datetime", "DATEADD(datepart, number, date) type of date", "DATEDIFF(datepart, startdate, enddate) int",
        "DATEDIFF_BIG(datepart, startdate, enddate) bigint", "DATEFROMPARTS(year, month, day) date",
        "DATETIME2FROMPARTS(year, month, day, hour, minute, seconds, fractions, precision) datetime2",
        "DATETIMEFROMPARTS(year, month, day, hour, minute, seconds, milliseconds) datetime", "DATENAME(datepart, date) nvarchar",
        "DATEPART(datepart, date) int", "DATE_BUCKET(datepart, number, date) type of date", "DATE_BUCKET(datepart, number, date, origin) type of date",
        "DATETRUNC(datepart, date) type of date", "DAY(date) int", "EOMONTH(start_date) date", "EOMONTH(start_date, month_to_add) date",
        "GETDATE() datetime", "GETUTCDATE() datetime", "ISDATE(expression) int", "MONTH(date) int", "SWITCHOFFSET(datetimeoffset_expression, timezoneoffset_expression) datetimeoffset",
        "SYSDATETIME() datetime2(7)", "SYSDATETIMEOFFSET() datetimeoffset(7)", "SYSUTCDATETIME() datetime2(7)",
        "TIMEFROMPARTS(hour, minute, seconds, fractions, precision) time", "TODATETIMEOFFSET(datetime_expression, timezoneoffset_expression) datetimeoffset",
        "YEAR(date) int",

        // Conversion and logic
        "CAST(expression AS data_type) data_type", "CONVERT(data_type, expression) data_type", "CONVERT(data_type, expression, style) data_type",
        "TRY_CAST(expression AS data_type) data_type or NULL", "TRY_CONVERT(data_type, expression) data_type or NULL",
        "TRY_CONVERT(data_type, expression, style) data_type or NULL", "PARSE(string_value AS data_type) data_type",
        "PARSE(string_value AS data_type USING culture) data_type", "TRY_PARSE(string_value AS data_type) data_type or NULL",
        "CHOOSE(index, val_1, val_2, ...) highest precedence type", "COALESCE(expression, expression, ...) highest precedence type",
        "GREATEST(expression1, expression2, ...) highest precedence type", "IIF(boolean_expression, true_value, false_value) highest precedence type",
        "ISNULL(check_expression, replacement_value) type of check_expression", "LEAST(expression1, expression2, ...) highest precedence type",
        "NULLIF(expression, expression) type of the first expression",

        // Mathematics
        "ABS(numeric_expression) type of numeric_expression", "CEILING(numeric_expression) type of numeric_expression",
        "FLOOR(numeric_expression) type of numeric_expression", "POWER(float_expression, y) type of float_expression", "RAND() float", "RAND(seed) float",
        "ROUND(numeric_expression, length) type of numeric_expression", "ROUND(numeric_expression, length, function) type of numeric_expression",
        "SIGN(numeric_expression) type of numeric_expression", "SQRT(float_expression) float", "SQUARE(float_expression) float",

        // Aggregates and windows
        "APPROX_COUNT_DISTINCT(expression) bigint", "AVG(expression) numeric", "COUNT(expression) int", "COUNT_BIG(expression) bigint",
        "MAX(expression) type of expression", "MIN(expression) type of expression", "SUM(expression) numeric", "STDEV(expression) float",
        "VAR(expression) float", "LAG(scalar_expression, offset, default) type of scalar_expression",
        "LEAD(scalar_expression, offset, default) type of scalar_expression", "NTILE(integer_expression) bigint",
        "FIRST_VALUE(scalar_expression) type of scalar_expression", "LAST_VALUE(scalar_expression) type of scalar_expression",
        "PERCENTILE_CONT(numeric_literal) float", "PERCENTILE_DISC(numeric_literal) type of the ORDER BY expression",

        // JSON, metadata, system and vectors
        "ISJSON(expression) bit", "ISJSON(expression, json_type_constraint) bit", "JSON_ARRAY(json_array_value, ...) nvarchar(max)",
        "JSON_MODIFY(expression, path, newValue) nvarchar(max)", "JSON_OBJECT(json_key_name : value_expression, ...) nvarchar(max)",
        "JSON_QUERY(expression, path) nvarchar(max)", "JSON_VALUE(expression, path) nvarchar(4000)", "OPENJSON(jsonExpression, path) table",
        "COL_LENGTH(table, column) smallint", "COL_NAME(table_id, column_id) sysname", "COLUMNPROPERTY(id, column, property) int",
        "DATABASEPROPERTYEX(database, property) sql_variant", "DB_ID(database_name) int", "DB_NAME(database_id) nvarchar(128)",
        "HAS_PERMS_BY_NAME(securable, securable_class, permission) int", "OBJECT_DEFINITION(object_id) nvarchar(max)",
        "OBJECT_ID(object_name) int", "OBJECT_ID(object_name, object_type) int", "OBJECT_NAME(object_id) sysname", "OBJECT_NAME(object_id, database_id) sysname",
        "OBJECT_SCHEMA_NAME(object_id) sysname", "OBJECTPROPERTY(id, property) int", "SCHEMA_ID(schema_name) int", "SCHEMA_NAME(schema_id) sysname",
        "SERVERPROPERTY(propertyname) sql_variant", "SESSIONPROPERTY(option) sql_variant", "SUSER_SNAME(server_user_sid) nvarchar(128)",
        "TYPE_NAME(type_id) sysname", "USER_NAME(id) nvarchar(128)", "ERROR_MESSAGE() nvarchar(4000)", "ERROR_NUMBER() int", "ERROR_LINE() int",
        "ERROR_SEVERITY() int", "ERROR_STATE() int", "ERROR_PROCEDURE() nvarchar(128)", "NEWID() uniqueidentifier", "NEWSEQUENTIALID() uniqueidentifier",
        "HASHBYTES(algorithm, input) varbinary(8000)", "COMPRESS(expression) varbinary(max)", "DECOMPRESS(expression) varbinary(max)",
        "VECTOR_DISTANCE(distance_metric, vector1, vector2) float", "VECTOR_NORM(vector, norm_type) float", "VECTOR_NORMALIZE(vector, norm_type) vector",
        "AI_GENERATE_EMBEDDINGS(source USE MODEL model_identifier) vector", "AI_GENERATE_CHUNKS(source, chunk_type, chunk_size) table",

        // System procedures
        "sp_columns(table_name, table_owner, table_qualifier, column_name) result set", "sp_configure(configuration_option, value) int",
        "sp_executesql(statement, params, param1, ...) int", "sp_help(objname) result sets", "sp_helpindex(objname) result set",
        "sp_helptext(objname, columnname) result set", "sp_rename(objname, newname, objtype) int", "sp_set_session_context(key, value, read_only) int",
        "sp_spaceused(objname, updateusage) result set", "sp_who(loginame) result set", "sp_who2(loginame) result set",
    ];

    /// <summary>The signatures of the built-in function or system procedure <paramref name="name"/> (any case), overloads in order.</summary>
    public static IReadOnlyList<string> Of(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return [.. Entries.Where(e => e.Length > name.Length && e.StartsWith(name, StringComparison.OrdinalIgnoreCase) && e[name.Length] is '(' or ' ')];
    }
}
