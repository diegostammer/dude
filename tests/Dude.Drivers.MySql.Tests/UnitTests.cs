using Dude.Sdk.Editing;
using Dude.Sdk.Metadata;
using Dude.Sdk.Sessions;
using MySqlConnector;

namespace Dude.Drivers.MySql.Tests;

/// <summary>The server profile from probe results of every product and service (no server needed).</summary>
public sealed class ProbeTests
{
    private static ServerFacts Facts(string version, Dictionary<string, string>? variables = null, string[]? catalog = null, string[]? performance = null) =>
        new(version, variables ?? [], new HashSet<string>(catalog ?? [], StringComparer.OrdinalIgnoreCase), new HashSet<string>(performance ?? [], StringComparer.OrdinalIgnoreCase));

    [Fact]
    [Feature("CONN-0225")]
    public void Builds_the_profile_of_old_and_new_servers()
    {
        var old = MySqlServerProbe.Build(Facts("5.5.62-log", new() { ["version_comment"] = "MySQL Community Server (GPL)", ["tx_isolation"] = "REPEATABLE-READ" }, ["PARAMETERS", "EVENTS"]));
        old.Product.ShouldBe("MySQL");
        old.Version.ShouldBe(new Version(5, 5, 62));
        old.VersionText.ShouldBe("5.5.62-log");
        old.Edition.ShouldBe("MySQL Community Server (GPL)");
        old.Flavor.ShouldBeNull();
        old.Features.ShouldBe(["routine-parameters", "events"], ignoreOrder: true);
        old.Settings["version"].ShouldBe("5.5.62-log");

        var mysql = MySqlServerProbe.Build(Facts("8.4.3",
            new() { ["performance_schema"] = "ON", ["in_transaction"] = "0", ["transaction_isolation"] = "READ-COMMITTED", ["wsrep_on"] = "OFF" },
            ["CHECK_CONSTRAINTS", "STATISTICS.IS_VISIBLE"], ["data_locks", "data_lock_waits", "threads", "processlist", "sys"]));
        mysql.Features.ShouldContain("check-constraints");
        mysql.Features.ShouldContain("visible-indexes");
        mysql.Features.ShouldContain("explain-tree");
        mysql.Features.ShouldContain("data-locks");
        mysql.Features.ShouldContain("performance-processlist");
        mysql.Features.ShouldContain("sys-schema");
        mysql.Features.ShouldContain("in-transaction-variable");
        mysql.Features.ShouldContain("transaction-isolation-variable");
        mysql.Features.ShouldNotContain("sequences");
        mysql.Features.ShouldNotContain("galera");
        mysql.Edition.ShouldBeNull();

        var noLocks = MySqlServerProbe.Build(Facts("8.0.30", new() { ["performance_schema"] = "1" }, null, ["data_locks", "threads"]));
        noLocks.Features.ShouldContain("performance-schema");
        noLocks.Features.ShouldNotContain("data-locks");
        noLocks.Features.ShouldNotContain("performance-processlist");
        MySqlServerProbe.Build(Facts("8.0.30", new() { ["performance_schema"] = "OFF" }, null, ["data_locks", "data_lock_waits", "threads"])).Features.ShouldNotContain("data-locks");
        MySqlServerProbe.Build(Facts("8.0.30", new() { ["performance_schema"] = "1" }, null, ["data_locks", "data_lock_waits"])).Features.ShouldNotContain("data-locks");

        var maria = MySqlServerProbe.Build(Facts("5.5.5-10.11.6-MariaDB-1:10.11.6+maria~ubu2204", new() { ["wsrep_on"] = "ON", ["version_comment"] = "mariadb.org binary distribution" }));
        maria.Product.ShouldBe("MariaDB");
        maria.Version.ShouldBe(new Version(10, 11, 6));
        maria.VersionText.ShouldStartWith("10.11.6-MariaDB");
        maria.Features.ShouldContain("sequences");
        maria.Features.ShouldContain("galera");
        maria.Features.ShouldNotContain("explain-tree");
        maria.Features.ShouldNotContain("json-type");
        MySqlServerProbe.Build(Facts("11.8.2-MariaDB")).VersionText.ShouldBe("11.8.2-MariaDB");
    }

    [Fact]
    public void Detects_compatible_products_and_managed_services()
    {
        static string? Flavor(string version, string comment = "", Dictionary<string, string>? variables = null, bool mariaDb = false) =>
            MySqlServerProbe.DetectFlavor(version, comment, variables ?? [], mariaDb);
        Flavor("8.0.11-TiDB-v7.5.0").ShouldBe("TiDB");
        Flavor("8.0.11", variables: new() { ["tidb_enable_noop_functions"] = "OFF" }).ShouldBe("TiDB");
        Flavor("5.7.32", variables: new() { ["memsql_version"] = "8.5" }).ShouldBe("SingleStore");
        Flavor("5.7.32", "SingleStore Helios").ShouldBe("SingleStore");
        Flavor("8.0.34-PlanetScale").ShouldBe("PlanetScale");
        Flavor("8.0.34", "PlanetScale").ShouldBe("PlanetScale");
        Flavor("8.0.34-Vitess").ShouldBe("Vitess");
        Flavor("8.0.28", variables: new() { ["aurora_version"] = "3.04.0" }).ShouldBe("Amazon Aurora MySQL");
        Flavor("8.0.35", variables: new() { ["basedir"] = "/rdsdbbin/mysql-8.0.35.R2/" }).ShouldBe("Amazon RDS for MySQL");
        Flavor("10.11.5-MariaDB", variables: new() { ["basedir"] = "/rdsdbbin/mariadb/" }, mariaDb: true).ShouldBe("Amazon RDS for MariaDB");
        Flavor("8.0.35", variables: new() { ["basedir"] = "/usr/" }).ShouldBeNull();
        Flavor("8.0.21", variables: new() { ["azure_server_name"] = "x" }).ShouldBe("Azure Database for MySQL");
        Flavor("10.3.23-MariaDB", variables: new() { ["aad_auth_only"] = "OFF" }, mariaDb: true).ShouldBe("Azure Database for MariaDB");
        Flavor("8.0.31", variables: new() { ["cloudsql_iam_authentication"] = "on" }).ShouldBe("Google Cloud SQL for MySQL");
        Flavor("8.0.31-google", "(Google)").ShouldBe("Google Cloud SQL for MySQL");
        Flavor("8.0.33-25", "Percona XtraDB Cluster (GPL), Release rel25").ShouldBe("Percona XtraDB Cluster");
        Flavor("8.0.33-25", "Percona Server (GPL), Release '25'").ShouldBe("Percona Server");
        Flavor("8.0.33").ShouldBeNull();
    }
}

/// <summary>Statement text, dialect, DML and value helpers (no server needed).</summary>
public sealed class TextTests
{
    [Fact]
    public void Reads_leading_words_past_comments_and_parentheses()
    {
        MySqlText.LeadingWords("  -- note\n# hash\n/* block */ (SELECT a FROM t)").ShouldBe(["select", "a", "from"]);
        MySqlText.LeadingWords("--x\nSELECT 1", 1).ShouldBe([], "--x is not a comment without a space");
        MySqlText.LeadingWords("-- only a comment").ShouldBeEmpty();
        MySqlText.LeadingWords("# only").ShouldBeEmpty();
        MySqlText.LeadingWords("/* open").ShouldBeEmpty();
        MySqlText.LeadingWords("_x1 y", 5).ShouldBe(["_x1", "y"]);
        MySqlText.LeadingWords("/").ShouldBeEmpty();
        Should.Throw<ArgumentNullException>(() => MySqlText.LeadingWords(null!));
    }

    [Fact]
    public void Classifies_statements_for_transactions()
    {
        MySqlText.IsTransactionControl("START TRANSACTION").ShouldBeTrue();
        MySqlText.IsTransactionControl("begin").ShouldBeTrue();
        MySqlText.IsTransactionControl("BEGIN NOT ATOMIC SELECT 1; END").ShouldBeFalse("a MariaDB compound statement");
        MySqlText.IsTransactionControl("XA START 'x'").ShouldBeTrue();
        MySqlText.IsTransactionControl(string.Empty).ShouldBeFalse();
        MySqlText.IsModifying("INSERT INTO t VALUES (1)").ShouldBeTrue();
        MySqlText.IsModifying("WITH x AS (SELECT 1) UPDATE t SET a = 1").ShouldBeTrue();
        MySqlText.IsModifying("WITH x AS (SELECT 1) DELETE FROM t").ShouldBeTrue();
        MySqlText.IsModifying("WITH x AS (SELECT 1) INSERT INTO t SELECT * FROM x").ShouldBeTrue();
        MySqlText.IsModifying("WITH updated AS (SELECT 1) SELECT * FROM updated").ShouldBeFalse("a word, not a statement");
        MySqlText.IsModifying("WITH a AS (SELECT 1) SELECT reinsert FROM a").ShouldBeFalse("part of a word");
        MySqlText.IsModifying("SELECT * FROM t FOR UPDATE").ShouldBeTrue();
        MySqlText.IsModifying("SELECT for_update FROM t").ShouldBeFalse();
        MySqlText.IsModifying("SELECT 1").ShouldBeFalse();
        MySqlText.IsModifying("SHOW TABLES").ShouldBeFalse();
        MySqlText.IsModifying("  ").ShouldBeFalse();
        MySqlText.StartsNoTransaction("CREATE TABLE t (a int)").ShouldBeTrue();
        MySqlText.StartsNoTransaction("SET @a = 1").ShouldBeTrue();
        MySqlText.StartsNoTransaction("SELECT 1").ShouldBeFalse();
        MySqlText.StartsNoTransaction(string.Empty).ShouldBeFalse();
        MySqlText.ChangesDatabase("USE shop").ShouldBeTrue();
        MySqlText.ChangesDatabase("DROP SCHEMA x").ShouldBeTrue();
        MySqlText.ChangesDatabase("DROP TABLE x").ShouldBeFalse();
        MySqlText.ChangesDatabase("DROP").ShouldBeFalse();
        MySqlText.ChangesDatabase(string.Empty).ShouldBeFalse();
        MySqlText.IsDiagnostics("SHOW WARNINGS").ShouldBeTrue();
        MySqlText.IsDiagnostics("SHOW COUNT(*) ERRORS").ShouldBeTrue();
        MySqlText.IsDiagnostics("SHOW COUNT(*) WARNINGS").ShouldBeTrue();
        MySqlText.IsDiagnostics("GET DIAGNOSTICS @n = NUMBER").ShouldBeTrue();
        MySqlText.IsDiagnostics("GET CURRENT DIAGNOSTICS CONDITION 1 @m = MESSAGE_TEXT").ShouldBeTrue();
        MySqlText.IsDiagnostics("GET STACKED DIAGNOSTICS @n = NUMBER").ShouldBeTrue();
        MySqlText.IsDiagnostics("SHOW TABLES").ShouldBeFalse();
        MySqlText.IsDiagnostics("SHOW FULL TABLES").ShouldBeFalse();
        MySqlText.IsDiagnostics("show count").ShouldBeTrue();
        MySqlText.IsDiagnostics("SHOW").ShouldBeFalse();
        MySqlText.IsDiagnostics("GET x").ShouldBeFalse();
        MySqlText.IsDiagnostics("SELECT warnings").ShouldBeFalse();
        MySqlText.CommandTag("REPLACE INTO t VALUES (1)", 2).ShouldBe("REPLACE 2");
        MySqlText.CommandTag("CALL p()", 1).ShouldBeNull();
        MySqlText.CommandTag(string.Empty, 1).ShouldBeNull();
    }

    [Fact]
    public void Quotes_and_limits_the_mysql_way()
    {
        var d = MySqlDialect.Instance;
        d.Quote("a`b").ShouldBe("`a``b`");
        d.LimitClause(10).ShouldBe("LIMIT 10");
        d.LimitClause(10, 20).ShouldBe("LIMIT 10 OFFSET 20");
        d.ReservedWords.ShouldContain("select");
        d.Keywords.ShouldContain("engine");
        d.DataTypes.ShouldContain("mediumint");
        d.Functions.ShouldContain("group_concat");
    }

    [Fact]
    public void Builds_row_edits_with_question_marks_defaults_and_limit_one()
    {
        var builder = new MySqlDmlBuilder();
        var table = new TableRef("shop", "t");
        var defaults = builder.Build(new RowChange(ChangeKind.Insert, table));
        defaults.Sql.ShouldBe("INSERT INTO shop.t () VALUES ()");
        defaults.Parameters.ShouldBeEmpty();
        var insert = builder.Build(new RowChange(ChangeKind.Insert, table) { Values = [new("a", 1)] });
        insert.Sql.ShouldBe("INSERT INTO shop.t (a) VALUES (?)");
        var keyless = builder.Build(new RowChange(ChangeKind.Delete, table) { Key = [new("a", 1)], KeyIsUnique = false });
        keyless.Sql.ShouldEndWith(" LIMIT 1");
        Should.Throw<ArgumentNullException>(() => builder.Build(null!));
    }

    [Fact]
    public void Text_typed_into_bit_columns_becomes_a_number()
    {
        var builder = new MySqlDmlBuilder();
        var table = new TableRef("shop", "t");
        CellAssignment Bit(object? value) => new("f", value) { TypeName = "bit" };
        builder.Build(new RowChange(ChangeKind.Insert, table) { Values = [Bit("9")] }).Parameters[0].Value.ShouldBe(9UL);
        builder.Build(new RowChange(ChangeKind.Insert, table) { Values = [Bit(" b'101' ")] }).Parameters[0].Value.ShouldBe(5UL);
        MySqlDmlBuilder.Typed(Bit("B'11'")).Value.ShouldBe(3UL);
        MySqlDmlBuilder.Typed(Bit("b'102'")).Value.ShouldBe("b'102'");
        MySqlDmlBuilder.Typed(Bit("b''")).Value.ShouldBe("b''");
        MySqlDmlBuilder.Typed(Bit("b'1")).Value.ShouldBe("b'1");
        MySqlDmlBuilder.Typed(Bit("b'" + new string('1', 65) + "'")).Value.ShouldBe("b'" + new string('1', 65) + "'");
        MySqlDmlBuilder.Typed(Bit("-1")).Value.ShouldBe("-1");
        MySqlDmlBuilder.Typed(Bit(7UL)).Value.ShouldBe(7UL);
        MySqlDmlBuilder.Typed(new CellAssignment("f", "9")).Value.ShouldBe("9");
        MySqlDmlBuilder.Typed(new CellAssignment("f", "9") { TypeName = "int" }).Value.ShouldBe("9");
    }

    [Fact]
    public void Names_result_types_and_truncates_values()
    {
        MySqlValues.TypeName(MySqlDbType.UByte, "TINYINT").ShouldBe("tinyint unsigned");
        MySqlValues.TypeName(MySqlDbType.UInt16, "SMALLINT").ShouldBe("smallint unsigned");
        MySqlValues.TypeName(MySqlDbType.UInt24, "MEDIUMINT").ShouldBe("mediumint unsigned");
        MySqlValues.TypeName(MySqlDbType.UInt32, "INT").ShouldBe("int unsigned");
        MySqlValues.TypeName(MySqlDbType.UInt64, "BIGINT").ShouldBe("bigint unsigned");
        MySqlValues.TypeName(MySqlDbType.Binary, "BLOB").ShouldBe("binary");
        MySqlValues.TypeName(MySqlDbType.VarBinary, "BLOB").ShouldBe("varbinary");
        MySqlValues.TypeName(MySqlDbType.VarChar, "VARCHAR").ShouldBe("varchar");
        MySqlValues.TypeName(null, null).ShouldBe("unknown");
        MySqlValues.DateText(new MySqlDateTime(2024, 0, 0, 0, 0, 0, 0), time: false).ShouldBe("2024-00-00");
        MySqlValues.DateText(new MySqlDateTime(2024, 2, 3, 4, 5, 6, 0), time: true).ShouldBe("2024-02-03 04:05:06");
        MySqlValues.Truncate("abcdef", 0).ShouldBe("abcdef");
        MySqlValues.Truncate("abcdef", 3).ShouldBe(new TruncatedValue("abc", 6));
        MySqlValues.Truncate("abc", 3).ShouldBe("abc");
        MySqlValues.Truncate(new byte[] { 1, 2, 3 }, 2).ShouldBeOfType<TruncatedValue>().Length.ShouldBe(3);
        MySqlValues.Truncate(new byte[] { 1 }, 2).ShouldBeOfType<byte[]>();
        MySqlValues.Truncate(42, 1).ShouldBe(42);
    }

    [Fact]
    public void Finds_error_positions_and_message_severities()
    {
        const string near = "You have an error in your SQL syntax; check the manual for the right syntax to use near ";
        MySqlSession.ErrorPosition("SELECT 1\nFROM x WHERE", near + "'WHERE' at line 2").ShouldBe(17);
        MySqlSession.ErrorPosition("SELECT (1", near + "'' at line 1").ShouldBe(10);
        MySqlSession.ErrorPosition("SELECT 1", near + "'x' at line 1").ShouldBeNull("the text is not there");
        MySqlSession.ErrorPosition("SELECT 1", near + "'x' at line 3").ShouldBeNull("there is no such line");
        MySqlSession.ErrorPosition("SELECT x\nFROM t", near + "'x' at line 2").ShouldBeNull("only on an earlier line");
        MySqlSession.ErrorPosition("SELECT 1", "Table 'x' doesn't exist").ShouldBeNull();
        MySqlSession.ErrorPosition("SELECT 'it''s a very long piece of text' x", near + "'x' at line 1").ShouldBe(42, "the last occurrence: the near text is the rest of the statement");
        MySqlSession.Severity("Note").ShouldBe(MessageSeverity.Notice);
        MySqlSession.Severity("Warning").ShouldBe(MessageSeverity.Warning);
        MySqlSession.Severity("Error").ShouldBe(MessageSeverity.Error);
        MySqlSession.IsolationName(IsolationLevel.Snapshot).ShouldBe("REPEATABLE READ");
    }
}

/// <summary>Catalog rows of every version mapped to metadata nodes (no server needed).</summary>
public sealed class CatalogMappingTests
{
    private static object?[] Table(string type, string? options = null, string? comment = null) =>
        ["s", "t", type, "InnoDB", "Dynamic", 5L, 100L, 50L, null, "utf8mb4_bin", options, comment];

    [Fact]
    public void Maps_table_kinds()
    {
        MySqlSession.RelationNode(Table("SYSTEM VERSIONED"), IntrospectionLevel.Full).Subtype.ShouldBe("system-versioned");
        MySqlSession.RelationNode(Table("TEMPORARY"), IntrospectionLevel.Full).Subtype.ShouldBe("temporary");
        MySqlSession.RelationNode(Table("LOCAL TEMPORARY"), IntrospectionLevel.Full).Subtype.ShouldBe("temporary");
        var sequence = MySqlSession.RelationNode(Table("SEQUENCE"), IntrospectionLevel.Full);
        sequence.Kind.ShouldBe(ObjectKind.Sequence);
        sequence.RowEstimate.ShouldBeNull();
        var system = MySqlSession.RelationNode(Table("SYSTEM VIEW", comment: "x"), IntrospectionLevel.Full);
        system.Kind.ShouldBe(ObjectKind.View);
        system.IsSystem.ShouldBeTrue();
        system.Comment.ShouldBeNull();
        var plain = MySqlSession.RelationNode(["s", "t", null, null, null, null, null, null, null, null, null, string.Empty], IntrospectionLevel.NamesOnly);
        plain.Kind.ShouldBe(ObjectKind.Table);
        plain.SizeBytes.ShouldBeNull();
        plain.Comment.ShouldBeNull();
        MySqlSession.RelationNode(["s", "t", "BASE TABLE", null, null, null, null, 7L, null, null, null, null], IntrospectionLevel.Full).SizeBytes.ShouldBe(7);
    }

    [Fact]
    public void Maps_columns_and_defaults_of_both_products()
    {
        object?[] Column(string type, string columnType, string? @default, string extra, string? expression = null) =>
            ["s", "t", "c", 1L, @default, "YES", type, columnType, null, null, extra, string.Empty, expression, null];
        var mariaVirtual = MySqlSession.ColumnNode(Column("int", "int(11)", null, "VIRTUAL", "a + 1"), quotedDefaults: false, null);
        mariaVirtual.Properties["generated"].ShouldBe("virtual");
        var persistent = MySqlSession.ColumnNode(Column("int", "int(11)", null, "PERSISTENT"), quotedDefaults: false, null);
        persistent.Properties["generated"].ShouldBe("stored");
        persistent.Column!.GeneratedExpression.ShouldBeEmpty();
        MySqlSession.ColumnNode(Column("int", "int", null, "VIRTUAL GENERATED", "a"), false, null).Properties["generated"].ShouldBe("virtual");
        MySqlSession.ColumnNode(Column("int", "int", null, "DEFAULT_GENERATED", null), false, null).Properties.ShouldNotContainKey("generated");
        var noType = MySqlSession.ColumnNode(["s", "t", "c", 1L, null, "NO", null, null, null, null, null, null, null, null], false, null);
        noType.Column!.DataType.ShouldBeEmpty();

        MySqlSession.Default(null, "int", string.Empty, false).ShouldBeNull();
        MySqlSession.Default("NULL", "int", string.Empty, quoted: true).ShouldBeNull();
        MySqlSession.Default("'x'", "varchar", string.Empty, quoted: true).ShouldBe("'x'");
        MySqlSession.Default("x", "varchar", string.Empty, false).ShouldBe("'x'");
        MySqlSession.Default("1.5", "decimal", string.Empty, false).ShouldBe("1.5");
        MySqlSession.Default("b'101'", "bit", string.Empty, false).ShouldBe("b'101'");
        MySqlSession.Default("b'1'", "varchar", string.Empty, false).ShouldBe("b'1'");
        MySqlSession.Default("CURRENT_TIMESTAMP", "datetime", string.Empty, false).ShouldBe("CURRENT_TIMESTAMP");
        MySqlSession.Default("now()", "timestamp", string.Empty, false).ShouldBe("now()");
        MySqlSession.Default("CURRENT_TIMESTAMP", "varchar", string.Empty, false).ShouldBe("'CURRENT_TIMESTAMP'");
        MySqlSession.Default("CURRENT_TIMESTAMP", "datetime", "default_generated", false).ShouldBe("CURRENT_TIMESTAMP");
        MySqlSession.Default("(rand())", "double", "default_generated", false).ShouldBe("(rand())");
        MySqlSession.Default("rand()", "double", "default_generated", false).ShouldBe("(rand())");
    }

    [Fact]
    public void Maps_keys_checks_and_rules()
    {
        MySqlSession.Rule(null).ShouldBeNull();
        MySqlSession.Rule("NO ACTION").ShouldBeNull();
        MySqlSession.Rule("RESTRICT").ShouldBeNull();
        MySqlSession.Rule("SET NULL").ShouldBe("SET NULL");
        var fk = MySqlSession.KeyNode("fk", "FOREIGN KEY", [["s", "t", "fk", "FOREIGN KEY", "a", "s", "p", "id", "CASCADE", "SET NULL"]]);
        fk.Source.ShouldBe("FOREIGN KEY (a) REFERENCES s.p (id) ON DELETE SET NULL ON UPDATE CASCADE");
        MySqlSession.KeyNode("fk2", "FOREIGN KEY", [["s", "t", "fk2", "FOREIGN KEY", "a", "s", "p", "id", "CASCADE", "NO ACTION"]]).Source
            .ShouldBe("FOREIGN KEY (a) REFERENCES s.p (id) ON UPDATE CASCADE");
        MySqlSession.KeyNode("u", "UNIQUE", [["s", "t", "u", "UNIQUE", "a", null, null, null, null, null]]).Source.ShouldBe("UNIQUE (a)");
        var column = MySqlSession.CheckNode(["s", "t", "c", "`a` > 0", "NO", "Column"]);
        column.Key!.Expression.ShouldBe("(`a` > 0)");
        column.Source.ShouldBe("CHECK (`a` > 0) NOT ENFORCED");
        column.Properties["enforced"].ShouldBe("false");
        column.Properties["level"].ShouldBe("column");
        MySqlSession.CheckNode(["s", "t", "c", "(a > 0)", "YES", "Table"]).Properties.ShouldNotContainKey("level");
    }

    [Fact]
    public void Maps_index_kinds_partitions_routines_and_triggers()
    {
        var schema = new DbObject(ObjectKind.Schema, "s");
        var table = schema.Add(new DbObject(ObjectKind.Table, "t"));
        var hash = MySqlSession.IndexNode(table, [["s", "t", "h", 1L, 1L, "a", null, "HASH", null, string.Empty, "YES", null]]);
        hash.Source.ShouldBe("CREATE INDEX h ON s.t (a) USING HASH");
        var noMethod = MySqlSession.IndexNode(table, [["s", "t", "e", 0L, 1L, null, null, null, "D", null, "NO", "a + 1"]]);
        noMethod.Index!.Method.ShouldBe("btree");
        noMethod.Index.Columns.ShouldBe(["(a + 1) DESC"]);
        noMethod.Source.ShouldBe("CREATE UNIQUE INDEX e ON s.t ((a + 1) DESC) INVISIBLE");
        MySqlSession.IndexNode(table, [["s", "t", "sp", 1L, 1L, "g", 32L, "SPATIAL", null, null, "YES", null]]).Index!.Columns.ShouldBe(["g"], "a spatial key has no prefix");
        MySqlSession.IndexNode(table, [["s", "t", "pre", 1L, 1L, "b", 10L, "BTREE", "A", null, "YES", null]]).Index!.Columns.ShouldBe(["b(10)"]);
        MySqlSession.IndexNode(table, [["s", "t", "x", 1L, 1L, null, null, "BTREE", "A", null, "YES", "(a * 2)"]]).Index!.Columns.ShouldBe(["(a * 2)"]);

        var partitioned = new DbObject(ObjectKind.Table, "p");
        MySqlSession.AddPartitions(partitioned, [
            ["s", "p", "p0", "sp0", "RANGE", "HASH", "year(d)", "id", "2000", 3L, string.Empty],
            ["s", "p", "p0", "sp1", "RANGE", "HASH", "year(d)", "id", "2000", null, string.Empty],
        ]);
        partitioned.Properties["subpartition_method"].ShouldBe("HASH");
        var p0 = partitioned.Find(ObjectKind.Other, "p0")!;
        p0.Properties["subpartitions"].ShouldBe("sp0, sp1");
        p0.RowEstimate.ShouldBe(3);
        p0.Comment.ShouldBeNull();

        var package = MySqlSession.RoutineNode(["s", "pkg", "PACKAGE BODY", null, "BEGIN END", "NO", null, null, "root@%", null], IntrospectionLevel.Full, []);
        package.Kind.ShouldBe(ObjectKind.Package);
        package.Subtype.ShouldBe("body");
        package.Comment.ShouldBeNull();
        MySqlSession.RoutineNode(["s", "pkg", "PACKAGE", null, null, "NO", null, null, null, string.Empty], IntrospectionLevel.Full, []).Subtype.ShouldBeNull();
        var procedure = MySqlSession.RoutineNode(["s", "p", "PROCEDURE", null, null, "NO", null, null, null, null], IntrospectionLevel.Full,
            [["s", "PROCEDURE", "p", 1L, "IN", "a", "int"], ["s", "PROCEDURE", "p", 2L, null, null, "int"]]);
        procedure.Routine!.Arguments.ShouldBe("IN a int, int");

        var trigger = MySqlSession.TriggerNode(table, ["s", "t", "tr", "AFTER", "UPDATE", "SET @x = 1", "root@%", 0L], IntrospectionLevel.NamesOnly);
        trigger.Source.ShouldBeNull();
        trigger.Properties.ShouldNotContainKey("order");
        MySqlSession.TriggerNode(table, ["s", "t", "tr", "AFTER", "UPDATE", "SET @x = 1", "root@%", "2"], IntrospectionLevel.Full).Properties.ShouldNotContainKey("order");
        MySqlSession.TriggerNode(table, ["s", "t", "tr", "AFTER", "UPDATE", "SET @x = 1", "root@%", 2UL], IntrospectionLevel.Full).Properties["order"].ShouldBe("2");
        var job = MySqlSession.EventNode(["s", "e", "root@%", null, "ONE TIME", null, null, null, null, null, "ENABLED", "NOT PRESERVE", null], IntrospectionLevel.NamesOnly);
        job.Properties.ShouldNotContainKey("execute_at");
        job.Comment.ShouldBeNull();
    }

    [Fact]
    public void Maps_accounts_of_both_products()
    {
        var mariaRole = MySqlSession.AccountNode(new Dictionary<string, object?> { ["User"] = "r", ["Host"] = string.Empty, ["is_role"] = "Y" }, []);
        mariaRole.Subtype.ShouldBe("role");
        mariaRole.Name.ShouldBe("r@");
        mariaRole.Properties.ShouldNotContainKey("locked");
        var mysqlRole = MySqlSession.AccountNode(new Dictionary<string, object?>
        {
            ["User"] = "app_role",
            ["Host"] = "%",
            ["account_locked"] = "Y",
            ["password_expired"] = "Y",
            ["authentication_string"] = string.Empty,
            ["plugin"] = "caching_sha2_password",
            ["max_user_connections"] = 0L,
        }, []);
        mysqlRole.Subtype.ShouldBe("role");
        mysqlRole.Properties["locked"].ShouldBe("true");
        mysqlRole.Properties["password_expired"].ShouldBe("true");
        mysqlRole.Properties.ShouldNotContainKey("connection_limit");
        var user = MySqlSession.AccountNode(new Dictionary<string, object?>
        {
            ["User"] = "mysql.sys",
            ["Host"] = "localhost",
            ["account_locked"] = "N",
            ["password_expired"] = "N",
            ["max_user_connections"] = 5L,
        }, [["mysql.sys", "localhost", "r@%"], ["other", "localhost", "x"], ["mysql.sys", "%", "y"]]);
        user.IsSystem.ShouldBeTrue();
        user.Subtype.ShouldBe("user");
        user.Properties["locked"].ShouldBe("false");
        user.Properties["password_expired"].ShouldBe("false");
        user.Properties["connection_limit"].ShouldBe("5");
        user.Properties["member_of"].ShouldBe("r@%");
        var nameless = MySqlSession.AccountNode(new Dictionary<string, object?>(), []);
        nameless.Name.ShouldBe("@");
        nameless.Subtype.ShouldBe("user");
    }

    [Fact]
    public void Converts_catalog_values()
    {
        MySqlSession.Str(new byte[] { 0x61, 0x62 }).ShouldBe("ab");
        MySqlSession.Str(5).ShouldBe("5");
        MySqlSession.Text(true).ShouldBe("true");
        MySqlSession.Text(false).ShouldBe("false");
        MySqlSession.Text(new DateTime(2024, 1, 2, 3, 4, 5)).ShouldBe("2024-01-02 03:04:05");
        MySqlSession.Text(new MySqlDateTime(2024, 1, 2, 3, 4, 5, 0)).ShouldBe("2024-01-02 03:04:05");
        MySqlSession.Text(1.5).ShouldBe("1.5");
        MySqlSession.Text(new byte[] { 0x63 }).ShouldBe("c");
        MySqlSession.Text(new Uri("http://x/")).ShouldBe("http://x/");
        MySqlSession.Text(new object()).ShouldBe("System.Object");
        MySqlSession.Long("12").ShouldBe(12);
        MySqlSession.Long("x").ShouldBeNull();
        MySqlSession.Long(3UL).ShouldBe(3);
        var (all, values) = MySqlSession.Filter("a", ["x", "y"], "b", null);
        all.ShouldBe("a IN (?, ?)");
        values.ShouldBe(["x", "y"]);
        var (one, oneValues) = MySqlSession.Filter("a", ["x"], "b", "n");
        one.ShouldBe("a IN (?) AND b = ?");
        oneValues.ShouldBe(["x", "n"]);
        new[] { 1142, 1044, 1227, 1143, 1146, 1305, 1360, 1539, 1049, 1141, 1396, 1356 }.ShouldAllBe(n => MySqlSession.IsMissingPrivilege(n));
        new[] { 0, 1043, 1045, 1048, 1050, 1100, 1140, 1144, 1145, 1200, 1226, 1228, 1300, 1306, 1355, 1357, 1359, 1361, 1395, 1397, 1538, 1540, 2000 }
            .ShouldAllBe(n => !MySqlSession.IsMissingPrivilege(n));
        MySqlSession.QualifiedName(new DbObject(ObjectKind.Table, "loose")).ShouldBe("loose");
        MySqlSession.ConstraintDdl(new DbObject(ObjectKind.UniqueKey, "u")).ShouldBeNull();
        var schema = new DbObject(ObjectKind.Schema, "s");
        var table = schema.Add(new DbObject(ObjectKind.Table, "t"));
        MySqlSession.ConstraintDdl(table.Add(new DbObject(ObjectKind.CheckConstraint, "c"))).ShouldBeNull("no source");
    }
}

public sealed class RelayTests
{
    [Fact]
    [Feature("CONN-0221")]
    public async Task A_relay_that_cannot_reach_the_server_closes_the_client()
    {
        var closed = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        closed.Start();
        var port = ((System.Net.IPEndPoint)closed.LocalEndpoint).Port;
        closed.Stop();
        await using var relay = MySqlRelay.Start("127.0.0.1", port);
        using var client = new System.Net.Sockets.TcpClient();
        await client.ConnectAsync("127.0.0.1", relay.Port, TestContext.Current.CancellationToken);
        var buffer = new byte[1];
        (await client.GetStream().ReadAsync(buffer, TestContext.Current.CancellationToken)).ShouldBe(0);
    }
}
