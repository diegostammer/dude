using System.Globalization;
using Dude.Sdk.Dialects;
using Dude.Sdk.Servers;

namespace Dude.Drivers.MySql;

/// <summary>
/// MySQL's and MariaDB's SQL: backtick quoting, names kept as written, backslash escapes and double-quoted strings,
/// # and "-- " comments, executable comments (/*! … */), @user and @@system variables, character set introducers,
/// procedural bodies (BEGIN … END) and LIMIT/OFFSET. <see cref="ForServer"/> adapts it to a session's product, version
/// and sql_mode; version-specific keyword lists belong to the SQL language services.
/// </summary>
public sealed class MySqlDialect : SqlDialect
{
    /// <summary>Words MySQL 8 and MariaDB reserve (they need backticks as names).</summary>
    public const string Reserved =
        "accessible add all alter analyze and as asc asensitive before between bigint binary blob both by call cascade case change " +
        "char character check collate column condition constraint continue convert create cross cube cume_dist current_date " +
        "current_time current_timestamp current_user cursor database databases day_hour day_microsecond day_minute day_second " +
        "dec decimal declare default delayed delete dense_rank desc describe deterministic distinct distinctrow div double drop " +
        "dual each else elseif empty enclosed escaped except exists exit explain false fetch first_value float float4 float8 for " +
        "force foreign from fulltext function generated get grant group grouping groups having high_priority hour_microsecond " +
        "hour_minute hour_second if ignore in index infile inner inout insensitive insert int int1 int2 int3 int4 int8 integer " +
        "intersect interval into io_after_gtids io_before_gtids is iterate join json_table key keys kill lag last_value lateral " +
        "lead leading leave left like limit linear lines load localtime localtimestamp lock long longblob longtext loop " +
        "low_priority master_bind master_ssl_verify_server_cert match maxvalue mediumblob mediumint mediumtext middleint " +
        "minute_microsecond minute_second mod modifies natural not no_write_to_binlog nth_value ntile null numeric of offset on " +
        "optimize optimizer_costs option optionally or order out outer outfile over partition percent_rank precision primary " +
        "procedure purge range rank read reads read_write real recursive references regexp release rename repeat replace require " +
        "resignal restrict return returning revoke right rlike row row_number rows schema schemas second_microsecond select " +
        "sensitive separator set show signal smallint spatial specific sql sqlexception sqlstate sqlwarning sql_big_result " +
        "sql_calc_found_rows sql_small_result ssl starting stored straight_join system table terminated then tinyblob tinyint " +
        "tinytext to trailing trigger true undo union unique unlock unsigned update usage use using utc_date utc_time " +
        "utc_timestamp values varbinary varchar varcharacter varying virtual when where while window with write xor year_month zerofill";

    public const string NonReserved =
        "action after against aggregate algorithm always any at auto_increment avg begin binlog bit boolean btree cache cascaded " +
        "chain charset checksum close coalesce columns comment commit committed compact completion compressed concurrent " +
        "connection consistent contains context cpu data datafile date datetime day deallocate definer delay_key_write directory " +
        "disable discard do dumpfile duplicate dynamic enable end engine engines enum error errors escape event events every " +
        "execute expansion export extended fast fields file first fixed flush following format full general global grants hash " +
        "help host hosts identified import indexes initial_size install invisible invoker isolation json language last less " +
        "level list local locked logs master max_rows merge message_text min_rows mode modify month name names national next no " +
        "nowait nulls offline online open optional owner pack_keys page parser partial partitioning partitions password " +
        "persist plugin plugins port preceding prepare preserve prev privileges process processlist profile profiles query quick " +
        "rebuild recover redundant relay reload remove reorganize repair repeatable replica replicas reset restore resume " +
        "returns reverse role rollback rollup routine row_format savepoint schedule security sequence serializable server " +
        "session share shutdown signed simple skip slave slow snapshot sounds source sql_mode start starts status stop storage " +
        "subpartition subpartitions super suspend swaps switches tables tablespace temporary temptable text than time timestamp " +
        "transaction triggers truncate type types uncommitted undefined uninstall unknown until upgrade user value variables " +
        "view visible wait warnings week work wrapper x509 xa xml year";

    public const string Types =
        "tinyint smallint mediumint int integer bigint decimal dec numeric fixed float double real bit bool boolean serial " +
        "date datetime timestamp time year char varchar binary varbinary tinyblob blob mediumblob longblob tinytext text mediumtext " +
        "longtext enum set json geometry point linestring polygon multipoint multilinestring multipolygon geometrycollection " +
        "unsigned signed zerofill inet4 inet6 uuid vector";

    public const string FunctionNames =
        "abs ascii avg benchmark bin bit_and bit_count bit_length bit_or bit_xor cast ceil ceiling char_length character_length " +
        "charset coalesce collation concat concat_ws connection_id conv convert convert_tz count crc32 curdate current_date " +
        "current_role current_time current_timestamp current_user curtime database date date_add date_format date_sub datediff " +
        "day dayname dayofmonth dayofweek dayofyear default degrees elt exp export_set extract field find_in_set floor format " +
        "found_rows from_base64 from_days from_unixtime get_lock greatest group_concat hex hour if ifnull inet_aton inet_ntoa " +
        "insert instr is_free_lock is_used_lock isnull json_array json_arrayagg json_contains json_extract json_keys " +
        "json_object json_objectagg json_set json_table json_unquote json_valid last_day last_insert_id lcase least left length " +
        "ln load_file locate log log10 log2 lower lpad ltrim make_set makedate maketime max md5 microsecond mid min minute mod " +
        "month monthname now nullif oct octet_length ord period_add period_diff pi position pow power quarter quote radians rand " +
        "regexp_instr regexp_like regexp_replace regexp_substr release_lock repeat replace reverse right round row_count rpad " +
        "rtrim schema sec_to_time second session_user sha sha1 sha2 sign sin sleep soundex space sqrt st_astext st_geomfromtext " +
        "st_srid std stddev str_to_date strcmp subdate substr substring substring_index subtime sum sysdate system_user " +
        "time_format time_to_sec timediff timestamp timestampadd timestampdiff to_base64 to_days trim truncate ucase unhex " +
        "unix_timestamp upper user utc_date utc_time utc_timestamp uuid uuid_short variance version week weekday weekofyear year " +
        "yearweek row_number rank dense_rank lag lead first_value last_value nth_value ntile percent_rank cume_dist";

    public static MySqlDialect Instance { get; } = new();

    [System.Diagnostics.CodeAnalysis.SetsRequiredMembers]
    public MySqlDialect()
    {
        Name = "MySQL";
        IdentifierOpenQuote = '`';
        IdentifierCloseQuote = '`';
        IdentifierCase = IdentifierCase.Preserve;
        BackslashEscapes = true;
        TextCastType = "CHAR"; // MySQL casts to no VARCHAR; CHAR without a length keeps the whole value (MariaDB too)
        DoubleQuotedStrings = true;
        ExtraLineComments = ["#"];
        DashCommentNeedsSpace = true;
        ExecutableComments = true;
        ServerVariables = true;
        CharsetIntroducers = true;
        ColonAssignment = true;
        ClientTerminators = true;
        ProceduralBlocks = true;
        ReservedWords = Words(Reserved);
        Keywords = Words(Reserved + " " + NonReserved);
        DataTypes = Words(Types);
        Functions = Words(FunctionNames);
    }

    /// <summary>
    /// The dialect of a session on <paramref name="server"/>: its product and version (for executable comments and the
    /// version's words) and its sql_mode (ANSI_QUOTES makes "…" a name, NO_BACKSLASH_ESCAPES makes \ plain text).
    /// </summary>
    public override SqlDialect ForServer(ServerProfile server)
    {
        ArgumentNullException.ThrowIfNull(server);
        var modes = new HashSet<string>(
            (server.Settings.GetValueOrDefault("sql_mode") ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
            StringComparer.OrdinalIgnoreCase);
        return new MySqlDialect
        {
            Product = server.Product,
            ServerVersion = server.Version,
            Modes = modes,
            DoubleQuotedStrings = !modes.Contains("ANSI_QUOTES"),
            BackslashEscapes = !modes.Contains("NO_BACKSLASH_ESCAPES"),
        };
    }

    /// <summary>MySQL binds positional parameters as "?".</summary>
    public override string ParameterPlaceholder(int index) => "?";

    public override string LimitClause(long rows, long offset = 0) =>
        offset > 0
            ? string.Create(CultureInfo.InvariantCulture, $"LIMIT {rows} OFFSET {offset}")
            : string.Create(CultureInfo.InvariantCulture, $"LIMIT {rows}");
}
