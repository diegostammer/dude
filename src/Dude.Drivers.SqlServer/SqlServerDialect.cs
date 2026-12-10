using System.Globalization;
using Dude.Sdk.Dialects;
using Dude.Sdk.Servers;

namespace Dude.Drivers.SqlServer;

/// <summary>
/// The driver's view of T-SQL: [bracket] quoting, names kept as written, N'…' strings, 0x binaries, nested block
/// comments, @variables and @@functions, GO batches, procedural bodies and OFFSET/FETCH paging. The language services
/// (splitting, completion, formatting per version) live in Dude.Sql; this is what the driver itself needs to write SQL.
/// </summary>
public sealed class SqlServerDialect : SqlDialect
{
    /// <summary>The words SQL Server reserves (they need brackets as names), from the product documentation's list.</summary>
    public const string Reserved =
        "add all alter and any as asc authorization backup begin between break browse bulk by cascade case check checkpoint close " +
        "clustered coalesce collate column commit compute constraint contains containstable continue convert create cross current " +
        "current_date current_time current_timestamp current_user cursor database dbcc deallocate declare default delete deny desc " +
        "disk distinct distributed double drop dump else end errlvl escape except exec execute exists exit external fetch file " +
        "fillfactor for foreign freetext freetexttable from full function goto grant group having holdlock identity identity_insert " +
        "identitycol if in index inner insert intersect into is join key kill left like lineno load merge national nocheck nonclustered " +
        "not null nullif of off offsets on open opendatasource openquery openrowset openxml option or order outer over percent pivot " +
        "plan precision primary print proc procedure public raiserror read readtext reconfigure references replication restore restrict " +
        "return revert revoke right rollback rowcount rowguidcol rule save schema securityaudit select semantickeyphrasetable " +
        "semanticsimilaritydetailstable semanticsimilaritytable session_user set setuser shutdown some statistics system_user table " +
        "tablesample textsize then to top tran transaction trigger truncate try_convert tsequal union unique unpivot update updatetext " +
        "use user values varying view waitfor when where while with within writetext";

    public const string NonReserved =
        "action after always apply at auto before both cache called caller catch columnstore committed compression concat continue_after_error " +
        "count cube cycle data days definition delay dense_rank encryption enable disable filegroup filestream filetable filter first following " +
        "format generated go hash hidden history immediate include increment instead isolation last ledger level local lock_escalation login " +
        "matched max maxvalue memory_optimized minvalue next no nocount none nowait offset only output owner page partition partitioned " +
        "period persisted policy preceding rank range readonly rebuild recompile recursive repeatable returns role rollup row rows " +
        "row_number schemabinding scheme sequence serializable snapshot source sparse start static stopped synonym system_time " +
        "system_versioning target throw ties time type uncommitted unbounded unlimited using value window xact_abort xml";

    public const string Types =
        "bigint int smallint tinyint bit decimal numeric money smallmoney float real date time datetime2 datetimeoffset datetime " +
        "smalldatetime char varchar text nchar nvarchar ntext binary varbinary image cursor rowversion timestamp hierarchyid " +
        "uniqueidentifier sql_variant xml table geometry geography json vector sysname";

    public const string FunctionNames =
        "abs acos ascii asin atan atn2 avg cast ceiling charindex checksum checksum_agg choose coalesce col_length col_name concat " +
        "concat_ws convert cos count count_big cume_dist current_timestamp current_user cursor_status datalength database_principal_id " +
        "date_bucket dateadd datediff datediff_big datefromparts datename datepart datetime2fromparts datetrunc day db_id db_name degrees " +
        "dense_rank difference eomonth error_line error_message error_number error_procedure error_severity error_state exp first_value " +
        "floor format formatmessage generate_series get_filestream_transaction_context getdate getutcdate greatest grouping grouping_id " +
        "has_perms_by_name host_id host_name iif index_col is_member is_rolemember is_srvrolemember isdate isjson isnull isnumeric " +
        "json_array json_modify json_object json_path_exists json_query json_value lag last_value lead least left len log log10 lower " +
        "ltrim max min month nchar newid newsequentialid ntile nullif object_definition object_id object_name object_schema_name " +
        "openjson parse parsename patindex percent_rank percentile_cont percentile_disc pi power quotename radians rand rank replace " +
        "replicate reverse right round row_number rowcount_big rtrim schema_id schema_name scope_identity serverproperty session_context " +
        "sign sin soundex space sqrt square stdev stdevp str string_agg string_escape string_split stuff substring sum suser_name " +
        "suser_sname switchoffset sysdatetime sysdatetimeoffset sysutcdatetime tan timefromparts todatetimeoffset translate trim " +
        "try_cast try_convert try_parse type_id type_name unicode upper user_id user_name var varp xact_state year";

    public static SqlServerDialect Instance { get; } = new();

    [System.Diagnostics.CodeAnalysis.SetsRequiredMembers]
    public SqlServerDialect()
    {
        Name = "SQL Server";
        Product = "SQL Server";
        IdentifierOpenQuote = '[';
        IdentifierCloseQuote = ']';
        IdentifierCase = IdentifierCase.Preserve;
        NestedBlockComments = true;
        BatchSeparator = "GO";
        TextCastType = "NVARCHAR(MAX)"; // VARCHAR(4000) would cut longer values and turn characters outside the code page into '?'
        ProceduralBlocks = true;
        ServerVariables = true;
        LimitNeedsOrderBy = true;
        ReservedWords = Words(Reserved);
        Keywords = Words(Reserved + " " + NonReserved);
        DataTypes = Words(Types);
        Functions = Words(FunctionNames);
    }

    /// <summary>The dialect of a session on <paramref name="server"/>: its product and version.</summary>
    public override SqlDialect ForServer(ServerProfile server)
    {
        ArgumentNullException.ThrowIfNull(server);
        return new SqlServerDialect { Product = server.Product, ServerVersion = server.Version };
    }

    /// <summary>Unicode string literals (N'…'): they convert to varchar where needed and keep every character in nvarchar.</summary>
    public override string StringLiteral(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return "N'" + value.Replace("'", "''", StringComparison.Ordinal) + "'";
    }

    /// <summary>T-SQL literals: bits for booleans and unambiguous ISO 8601 dates (independent of SET DATEFORMAT and language).</summary>
    public override string Literal(object? value) => value switch
    {
        bool b => b ? "1" : "0",
        System.Data.SqlTypes.INullable { IsNull: true } => "NULL",
        DateTime dt => StringLiteral(dt.ToString(dt.TimeOfDay == TimeSpan.Zero && dt.Kind == DateTimeKind.Unspecified ? "yyyy-MM-dd" : "yyyy-MM-ddTHH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture)),
        DateTimeOffset dto => StringLiteral(dto.ToString("yyyy-MM-ddTHH:mm:ss.FFFFFFFzzz", CultureInfo.InvariantCulture)),
        _ => base.Literal(value),
    };

    /// <summary>0x… hexadecimal binary literals.</summary>
    public override string BinaryLiteral(byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        return "0x" + Convert.ToHexString(bytes);
    }

    /// <summary>SqlClient binds named parameters: @p1, @p2, ….</summary>
    public override string ParameterPlaceholder(int index) => "@p" + index.ToString(CultureInfo.InvariantCulture);

    /// <summary>OFFSET … FETCH (SQL Server 2012 and later; the query needs an ORDER BY).</summary>
    public override string LimitClause(long rows, long offset = 0) =>
        string.Create(CultureInfo.InvariantCulture, $"OFFSET {offset} ROWS FETCH NEXT {rows} ROWS ONLY");
}
