using System.Globalization;
using System.Text;
using Dude.Sdk.Servers;

namespace Dude.Sdk.Dialects;

/// <summary>
/// Transact-SQL, the language of SQL Server and Azure SQL: [bracketed] and "quoted" names (the latter only with
/// QUOTED_IDENTIFIER ON), N'…' strings, 0x binaries, money constants, @variables and @@functions, #temporary and
/// ##global temporary tables, nested block comments, GO batches, sqlcmd commands and statements without terminators.
/// <see cref="ForServer"/> adapts it to a session's version, engine edition (Azure SQL Database, Managed Instance, …),
/// database compatibility level and QUOTED_IDENTIFIER setting; the words of each version belong to the language services.
/// </summary>
public sealed class TSqlDialect : SqlDialect
{
    /// <summary>The name of the dialect; language services and templates key on it.</summary>
    public const string DialectName = "SQL Server";

    /// <summary>SQL Server's reserved keywords (they need brackets as names).</summary>
    public const string Reserved =
        "add all alter and any as asc authorization backup begin between break browse bulk by cascade case check checkpoint close " +
        "clustered coalesce collate column commit compute constraint contains containstable continue convert create cross current " +
        "current_date current_time current_timestamp current_user cursor database dbcc deallocate declare default delete deny desc " +
        "disk distinct distributed double drop dump else end errlvl escape except exec execute exists exit external fetch file " +
        "fillfactor for foreign freetext freetexttable from full function goto grant group having holdlock identity identity_insert " +
        "identitycol if in index inner insert intersect into is join key kill left like lineno load merge national nocheck " +
        "nonclustered not null nullif of off offsets on open opendatasource openquery openrowset openxml option or order outer over " +
        "percent pivot plan precision primary print proc procedure public raiserror read readtext reconfigure references " +
        "replication restore restrict return revert revoke right rollback rowcount rowguidcol rule save schema securityaudit select " +
        "semantickeyphrasetable semanticsimilaritydetailstable semanticsimilaritytable session_user set setuser shutdown some " +
        "statistics system_user table tablesample textsize then to top tran transaction trigger truncate try_convert tsequal union " +
        "unique unpivot update updatetext use user values varying view waitfor when where while with within writetext";

    /// <summary>Keywords that may also be names.</summary>
    public const string NonReserved =
        "absent action after aggregate algorithm allow_page_locks allow_row_locks always ansi_nulls ansi_padding ansi_warnings apply " +
        "arithabort assembly asymmetric at atomic auto availability before binding cache called caller catch certificate " +
        "change_tracking columnstore compression concat_null_yields_null contained context contract conversation credential cube " +
        "cycle data_compression deadlock_priority delay dialog disable distribution dynamic enable encryption endpoint event " +
        "fast fast_forward filegroup filestream filetable filter first following forceseek forward_only fulltext global hash " +
        "hidden ignore_dup_key immediate implicit_transactions include increment inline input insensitive instead isolation " +
        "json keyset language last level local location lock_escalation lock_timeout login loop matched max maxdop maxrecursion " +
        "maxvalue memory_optimized message minvalue next nocount noexec noexpand nolock none nowait numeric_roundabort online only " +
        "openjson optimize output owner page parameterization parseonly partition password path period persisted policy preceding " +
        "prior queue quoted_identifier range raw readcommitted readonly readpast readuncommitted rebuild receive recompile " +
        "recovery relative remote repeatable resample returns role rollup root route rowlock rows schemabinding scheme scroll " +
        "scroll_locks send sequence serializable server service settings showplan_all showplan_text showplan_xml snapshot source " +
        "sparse spatial start static statistics_norecompute stoplist system_time system_versioning tablock tablockx target " +
        "throw ties try type uncommitted unlimited updlock using xact_abort xlock xml xmlnamespaces";

    /// <summary>Data types of every version (json and vector arrive with SQL Server 2025; the language services gate them).</summary>
    public const string Types =
        "bigint int smallint tinyint bit decimal numeric money smallmoney float real date datetime datetime2 datetimeoffset " +
        "smalldatetime time char varchar text nchar nvarchar ntext binary varbinary image cursor rowversion timestamp hierarchyid " +
        "uniqueidentifier sql_variant xml table geometry geography sysname json vector";

    /// <summary>Built-in functions of every version (newer ones are gated by the language services).</summary>
    public const string FunctionNames =
        "abs acos app_name ascii asin atan atn2 avg cast ceiling char charindex checksum checksum_agg coalesce col_length col_name " +
        "columnproperty connectionproperty convert cos cot count count_big current_timestamp current_user cursor_status datalength " +
        "databasepropertyex dateadd datediff datename datepart day db_id db_name degrees dense_rank difference error_line " +
        "error_message error_number error_procedure error_severity error_state exp file_id file_name filegroup_name floor " +
        "fulltextcatalogproperty getansinull getdate getutcdate grouping grouping_id has_dbaccess has_perms_by_name hashbytes " +
        "host_id host_name ident_current ident_incr ident_seed identity index_col indexproperty is_member is_rolemember " +
        "is_srvrolemember isdate isnull isnumeric left len log log10 lower ltrim max min month nchar newid newsequentialid ntile " +
        "nullif object_definition object_id object_name object_schema_name objectproperty objectpropertyex original_login " +
        "parsename patindex permissions pi power quotename radians rand rank replace replicate reverse right round row_number " +
        "rowcount_big rtrim schema_id schema_name scope_identity serverproperty sessionproperty sign sin soundex space sqrt square " +
        "stats_date stdev stdevp str stuff substring sum suser_id suser_name suser_sid suser_sname switchoffset sysdatetime " +
        "sysdatetimeoffset system_user sysutcdatetime tan todatetimeoffset type_id type_name typeproperty unicode upper user_id " +
        "user_name var varp xact_state year " +
        "choose concat datefromparts datetime2fromparts datetimefromparts datetimeoffsetfromparts eomonth first_value format iif " +
        "lag last_value lead cume_dist parse percent_rank percentile_cont percentile_disc smalldatetimefromparts timefromparts " +
        "try_cast try_convert try_parse compress decompress datediff_big isjson json_modify json_query json_value openjson " +
        "session_context string_escape string_split concat_ws string_agg translate trim approx_count_distinct " +
        "approx_percentile_cont approx_percentile_disc bit_count date_bucket datetrunc generate_series get_bit greatest " +
        "json_array json_object json_path_exists least left_shift right_shift set_bit " +
        "base64_decode base64_encode current_date edit_distance edit_distance_similarity jaro_winkler_distance " +
        "jaro_winkler_similarity json_arrayagg json_objectagg product regexp_count regexp_instr regexp_like regexp_matches " +
        "regexp_replace regexp_split_to_table regexp_substr unistr vector_distance vector_norm vector_normalize vectorproperty " +
        "ai_generate_chunks ai_generate_embeddings";

    /// <summary>The currency symbols SQL Server accepts before a money constant.</summary>
    public const string CurrencySymbols = "$¢£¤¥€₠₡₢₣₤₥₦₧₨₩₪₫₭₮₯₰₱৲৳฿៛﷼﹩＄￠￡￥￦";

    public static TSqlDialect Instance { get; } = new();

    [System.Diagnostics.CodeAnalysis.SetsRequiredMembers]
    public TSqlDialect()
    {
        Name = DialectName;
        IdentifierOpenQuote = '[';
        IdentifierCloseQuote = ']';
        IdentifierCase = IdentifierCase.Preserve;
        NestedBlockComments = true;
        BatchSeparator = "GO";
        TextCastType = "NVARCHAR(MAX)"; // VARCHAR(4000) would cut longer values and turn characters outside the code page into '?'
        MoneyLiterals = true;
        TempTableNames = true;
        LocalVariables = true;
        SqlCmdCommands = true;
        OptionalTerminators = true;
        LimitNeedsOrderBy = true;
        ReservedWords = Words(Reserved);
        Keywords = Words(Reserved + " " + NonReserved + " " + Types);
        DataTypes = Words(Types);
        Functions = Words(FunctionNames);
    }

    /// <summary>SERVERPROPERTY('EngineEdition'): 2 Standard, 3 Enterprise, 4 Express, 5 Azure SQL Database, 6 Azure Synapse, 8 Managed Instance, 9 Azure SQL Edge, …; null when unknown.</summary>
    public int? EngineEdition { get; init; }

    /// <summary>The database's compatibility level (100 for SQL Server 2008 … 170 for 2025); null when unknown.</summary>
    public int? CompatibilityLevel { get; init; }

    /// <summary>QUOTED_IDENTIFIER: "…" delimits names when ON (the default), strings when OFF.</summary>
    public bool QuotedIdentifier => !DoubleQuotedStrings;

    /// <summary>Azure SQL Database (or another cloud service without server-level objects: Synapse pools, Fabric).</summary>
    public bool IsAzureSqlDatabase => EngineEdition is 5 or 6 or 11 or 12;

    /// <summary>Azure SQL Managed Instance.</summary>
    public bool IsManagedInstance => EngineEdition == 8;

    /// <summary>
    /// The SQL Server major version whose language the text is written for: the server's version on premises, the latest
    /// (17, SQL Server 2025) on Azure SQL Database and Managed Instance, whose engines run ahead of the boxed product, 13
    /// on Synapse pools; null when not tied to a server (then every version's words count).
    /// </summary>
    public int? LanguageVersion => EngineEdition switch
    {
        5 or 8 or 12 => Latest,
        6 or 11 => 13,
        _ => ServerVersion?.Major,
    };

    /// <summary>The newest SQL Server major version DUDE knows (17, SQL Server 2025).</summary>
    public const int Latest = 17;

    /// <summary>
    /// The dialect of a session on <paramref name="server"/>: its product and version, its engine edition (from the
    /// "engine_edition" setting, or the product's name for Azure SQL), its database's "compatibility_level" and its
    /// "quoted_identifier" setting (OFF makes "…" a string).
    /// </summary>
    public override SqlDialect ForServer(ServerProfile server)
    {
        ArgumentNullException.ThrowIfNull(server);
        var edition = Number(server.Settings.GetValueOrDefault("engine_edition"))
            ?? (server.Product.Contains("Managed Instance", StringComparison.OrdinalIgnoreCase) ? 8
                : server.Product.Contains("Azure", StringComparison.OrdinalIgnoreCase) ? 5 : null);
        var quoted = server.Settings.GetValueOrDefault("quoted_identifier") is not { } setting
            || !(setting.Equals("OFF", StringComparison.OrdinalIgnoreCase) || setting == "0" || setting.Equals("false", StringComparison.OrdinalIgnoreCase));
        return new TSqlDialect
        {
            Product = server.Product,
            ServerVersion = server.Version,
            EngineEdition = edition,
            CompatibilityLevel = Number(server.Settings.GetValueOrDefault("compatibility_level")),
            DoubleQuotedStrings = !quoted,
        };
    }

    /// <summary>This dialect with QUOTED_IDENTIFIER switched on or off (after SET QUOTED_IDENTIFIER in a session).</summary>
    public TSqlDialect WithQuotedIdentifier(bool on) => new()
    {
        Product = Product,
        ServerVersion = ServerVersion,
        EngineEdition = EngineEdition,
        CompatibilityLevel = CompatibilityLevel,
        DoubleQuotedStrings = !on,
        SqlCmdCommands = SqlCmdCommands,
        BatchSeparator = BatchSeparator,
    };

    /// <summary>This dialect with sqlcmd mode on (":" command lines and $(variables) are the tool's) or off (plain T-SQL).</summary>
    public TSqlDialect WithSqlCmdMode(bool on) => new()
    {
        Product = Product,
        ServerVersion = ServerVersion,
        EngineEdition = EngineEdition,
        CompatibilityLevel = CompatibilityLevel,
        DoubleQuotedStrings = DoubleQuotedStrings,
        SqlCmdCommands = on,
        BatchSeparator = BatchSeparator,
    };

    /// <summary>This dialect with another word ending batches instead of GO (a console's own batch separator).</summary>
    public TSqlDialect WithBatchSeparator(string separator) => new()
    {
        Product = Product,
        ServerVersion = ServerVersion,
        EngineEdition = EngineEdition,
        CompatibilityLevel = CompatibilityLevel,
        DoubleQuotedStrings = DoubleQuotedStrings,
        SqlCmdCommands = SqlCmdCommands,
        BatchSeparator = separator,
    };

    private static int? Number(string? text) => int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : null;

    /// <summary>A string literal; text outside ASCII gets the N prefix so that it keeps its characters.</summary>
    public override string StringLiteral(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var literal = base.StringLiteral(value);
        return value.Any(c => c > 127) ? "N" + literal : literal;
    }

    /// <summary>
    /// A literal for a .NET value: booleans as 1 and 0, dates in the formats SQL Server reads the same whatever
    /// DATEFORMAT and LANGUAGE say ('20240131', '2024-01-31T10:20:30.5'), byte arrays as 0x… constants.
    /// </summary>
    public override string Literal(object? value) => value switch
    {
        bool b => b ? "1" : "0",
        DateTime dt when dt.TimeOfDay == TimeSpan.Zero && dt.Kind == DateTimeKind.Unspecified => StringLiteral(dt.ToString("yyyyMMdd", CultureInfo.InvariantCulture)),
        DateTime dt => StringLiteral(dt.ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture)),
        DateTimeOffset dto => StringLiteral(dto.ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFFzzz", CultureInfo.InvariantCulture)),
        DateOnly d => StringLiteral(d.ToString("yyyyMMdd", CultureInfo.InvariantCulture)),
        _ => base.Literal(value),
    };

    /// <summary>A binary constant: 0xCAFE (0x for no bytes).</summary>
    public override string BinaryLiteral(byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        return new StringBuilder("0x").Append(Convert.ToHexString(bytes)).ToString();
    }

    /// <summary>SQL Server binds named parameters: @p1, @p2, …</summary>
    public override string ParameterPlaceholder(int index) => "@p" + index.ToString(CultureInfo.InvariantCulture);

    /// <summary>OFFSET … ROWS FETCH NEXT … ROWS ONLY (SQL Server needs an ORDER BY before it).</summary>
    public override string LimitClause(long rows, long offset = 0) =>
        string.Create(CultureInfo.InvariantCulture, $"OFFSET {offset} ROWS FETCH NEXT {rows} ROWS ONLY");
}
