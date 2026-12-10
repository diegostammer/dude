using System.Globalization;
using Dude.Sdk.Dialects;

namespace Dude.Drivers.PostgreSql;

/// <summary>PostgreSQL's SQL: lower-case folding, nested comments, dollar quoting, E'' strings, LIMIT/OFFSET.</summary>
public sealed class PostgresDialect : SqlDialect
{
    /// <summary>Words reserved by PostgreSQL, including those allowed only as function or type names (they still need quotes as column names).</summary>
    public const string Reserved =
        "all analyse analyze and any array as asc asymmetric both case cast check collate column constraint create current_catalog " +
        "current_date current_role current_time current_timestamp current_user default deferrable desc distinct do else end except " +
        "false fetch for foreign from grant group having in initially intersect into lateral leading limit localtime localtimestamp " +
        "not null offset on only or order placing primary references returning select session_user some symmetric system_user table " +
        "then to trailing true union unique user using variadic when where window with " +
        "authorization binary collation concurrently cross current_schema freeze full ilike inner is isnull join left like natural " +
        "notnull outer overlaps right similar tablesample verbose";

    public const string NonReserved =
        "abort absent absolute access action add admin after aggregate also alter always asensitive assertion assignment at atomic " +
        "attach attribute backward before begin between bigint bit boolean breadth by cache call called cascade cascaded catalog " +
        "chain char character characteristics checkpoint class close cluster coalesce columns comment comments commit committed " +
        "compression conditional configuration conflict connection constraints content continue conversion copy cost csv cube " +
        "current cursor cycle data database day deallocate dec decimal declare defaults deferred definer delete delimiter delimiters " +
        "depends depth detach dictionary disable discard document domain double drop each empty enable encoding encrypted enum error " +
        "escape event exclude excluding exclusive execute exists explain expression extension external extract family filter finalize " +
        "first float following force format forward function functions generated global granted greatest grouping groups handler " +
        "header hold hour identity if immediate immutable implicit import include including increment indent index indexes inherit " +
        "inherits inline inout input insensitive insert instead int integer interval invoker isolation json json_array json_arrayagg " +
        "json_exists json_object json_objectagg json_query json_scalar json_serialize json_table json_value keep key keys label " +
        "language large last leakproof least level listen load local location lock locked logged mapping match matched materialized " +
        "maxvalue merge merge_action method minute minvalue mode month move name names national nchar nested new next nfc nfd nfkc " +
        "nfkd no none normalize normalized nothing notify nowait nullif nulls numeric object objects of off oids old omit operator " +
        "option options ordinality others out over overlay overriding owned owner parallel parameter parser partial partition " +
        "passing password path period plan plans policy position preceding precision prepare prepared preserve prior privileges " +
        "procedural procedure procedures program publication quote quotes range read real reassign recursive ref referencing refresh " +
        "reindex relative release rename repeatable replace replica reset restart restrict return returns revoke role rollback rollup " +
        "routine routines row rows rule savepoint scalar schema schemas scroll search second security sequence sequences serializable " +
        "server session set setof sets share show simple skip smallint snapshot source sql stable standalone start statement " +
        "statistics stdin stdout storage stored strict string strip subscription substring support sysid system tables tablespace " +
        "target temp template temporary text ties time timestamp transaction transform treat trigger trim truncate trusted type " +
        "types uescape unbounded uncommitted unconditional unencrypted unknown unlisten unlogged until update vacuum valid validate " +
        "validator value values varchar varying version view views virtual volatile wait whitespace within without work wrapper write lsn " +
        "xml xmlattributes xmlconcat xmlelement xmlexists xmlforest xmlnamespaces xmlparse xmlpi xmlroot xmlserialize xmltable year yes zone";

    public const string Types =
        "bigint int8 bigserial serial8 bit varbit boolean bool box bytea character char varchar text cidr circle date " +
        "double float8 inet integer int int4 interval json jsonb jsonpath line lseg macaddr macaddr8 money numeric decimal path " +
        "pg_lsn pg_snapshot point polygon real float4 smallint int2 smallserial serial2 serial serial4 time timetz timestamp " +
        "timestamptz tsquery tsvector txid_snapshot uuid xml int4range int8range numrange tsrange tstzrange daterange int4multirange " +
        "int8multirange nummultirange tsmultirange tstzmultirange datemultirange oid regclass regproc regprocedure regtype name citext";

    public const string FunctionNames =
        "abs avg array_agg array_append array_cat array_length array_position array_remove array_to_string bool_and bool_or " +
        "cardinality ceil coalesce concat concat_ws count current_database current_schema current_setting date_part date_trunc " +
        "decode encode every exp extract floor format gen_random_uuid generate_series greatest initcap json_agg json_build_object " +
        "jsonb_agg jsonb_build_object jsonb_path_query jsonb_set jsonb_pretty least left length lower lpad ltrim max md5 min mod " +
        "now nullif num_nonnulls octet_length overlay pg_backend_pid pg_cancel_backend pg_column_size pg_database_size " +
        "pg_get_functiondef pg_get_viewdef pg_relation_size pg_size_pretty pg_sleep pg_terminate_backend pg_total_relation_size " +
        "position power random regexp_match regexp_matches regexp_replace regexp_split_to_table repeat replace reverse right round " +
        "row_number rank dense_rank lag lead first_value last_value ntile percent_rank cume_dist rpad rtrim sha256 split_part " +
        "sqrt starts_with statement_timestamp string_agg string_to_array strpos substr substring sum to_char to_date to_json " +
        "to_jsonb to_number to_timestamp to_tsquery to_tsvector transaction_timestamp translate trim trunc unnest upper uuidv7 version";

    public static PostgresDialect Instance { get; } = new();

    [System.Diagnostics.CodeAnalysis.SetsRequiredMembers]
    public PostgresDialect()
    {
        Name = "PostgreSQL";
        IdentifierCase = IdentifierCase.Lower;
        NestedBlockComments = true;
        DollarQuotedStrings = true;
        EscapeStringPrefixes = "Ee";
        TextCastType = "text"; // VARCHAR(4000) would cut longer values
        ProceduralBlocks = false;
        RowIdColumn = "ctid";
        RowIdSelect = "ctid::text";
        ReservedWords = Words(Reserved);
        Keywords = Words(Reserved + " " + NonReserved);
        DataTypes = Words(Types);
        Functions = Words(FunctionNames);
    }

    /// <summary>A bytea literal in hex form: '\xCAFE'::bytea.</summary>
    public override string BinaryLiteral(byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        return "'\\x" + Convert.ToHexString(bytes) + "'::bytea";
    }

    public override string LimitClause(long rows, long offset = 0) =>
        offset > 0
            ? string.Create(CultureInfo.InvariantCulture, $"LIMIT {rows} OFFSET {offset}")
            : string.Create(CultureInfo.InvariantCulture, $"LIMIT {rows}");
}
