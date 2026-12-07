using System.Text.Json;
using Dude.Sdk.Modeling;

namespace Dude.Drivers.SqlServer.Tests;

/// <summary>The SQL Server table designer's change scripts without a server: in place, by a rebuild, and their risks.</summary>
public sealed class ModelAlterUnitTests
{
    private static SqlServerModelSql Sql => SqlServerModelSql.Instance;

    private static readonly AlterOptions Options = new();

    private static ModelColumn Column(string name, string type = "INT", bool notNull = false) => new() { Name = name, Type = type, NotNull = notNull, OldName = name };

    /// <summary>A table as read from the server: every column knows its old name.</summary>
    private static ModelTable Table(string name, params ModelColumn[] columns) => new() { Name = name, Columns = [.. columns] };

    /// <summary>The table as the designer changes it: a copy whose columns keep their old names.</summary>
    private static ModelTable Edit(ModelTable table, Action<ModelTable> change)
    {
        var copy = JsonSerializer.Deserialize<ModelTable>(JsonSerializer.Serialize(table))!;
        foreach (var (column, old) in copy.Columns.Zip(table.Columns))
        {
            column.OldName = old.OldName;
        }

        change(copy);
        return copy;
    }

    [Fact]
    [Feature("DSGN-0113", "DSGN-0114")]
    public void Risks_name_identity_changes_and_memory_or_graph_changes_need_a_rebuild()
    {
        var before = Table("t", new ModelColumn { Name = "id", Type = "INT", NotNull = true, AutoIncrement = true, OldName = "id" });
        var after = Edit(before, t => t.Columns[0].AutoIncrement = false);
        Sql.Risks(before, after, Options).Select(r => (r.Code, r.Subject)).ShouldBe([("Rebuild", "id"), ("Identity", "id")], "the column was already NOT NULL");
        Sql.Risks(null, after, Options).ShouldBeEmpty();
        Should.Throw<ArgumentNullException>(() => Sql.Risks(before, null!, Options));
        Should.Throw<ArgumentNullException>(() => Sql.Risks(before, after, null!));

        var memory = Table("m", Column("id", notNull: true));
        memory.MemoryOptimized = true;
        SqlServerModelSql.RebuildReason(memory, Edit(memory, t => t.Durability = "SCHEMA_ONLY")).ShouldBe("MEMORY_OPTIMIZED");
        SqlServerModelSql.RebuildReason(memory, Edit(memory, t => t.Comment = "x")).ShouldBeNull();
        SqlServerModelSql.RebuildReason(before, Edit(before, t => t.Graph = "node")).ShouldBe("GRAPH");
        SqlServerModelSql.RebuildReason(before, Edit(before, t => t.Filegroup = "fg")).ShouldBe("ON");

        // A new NOT NULL column without a default fails on a table with rows.
        var added = Edit(before, t => t.Columns.Add(new ModelColumn { Name = "code", Type = "INT", NotNull = true }));
        Sql.Risks(before, added, Options).Select(r => (r.Code, r.Subject)).ShouldBe([("NotNull", "code")]);
        Sql.AlterScript("dbo", before, added, Options).ShouldBe("ALTER TABLE [dbo].[t] ADD [code] INT NOT NULL;");
    }

    [Theory]
    [Feature("DSGN-0113")]
    [InlineData("x", "x")]
    [InlineData("ab", "ab")]
    [InlineData("(ab", "(ab")]
    [InlineData("(a) + (b)", "a+b")]
    [InlineData("((a) + (1)) * (b)", "(a+1)*b")]
    [InlineData("(a + 1)", "a+1")]
    [InlineData("([qty] >= (0))", "qty>=0")]
    public void SQL_is_compared_without_spacing_brackets_and_the_servers_parentheses(string text, string normal) =>
        SqlServerModelSql.Normal(text).ShouldBe(normal);

    [Fact]
    [Feature("DSGN-0005", "DSGN-0113")]
    public void A_table_renamed_with_keys_checks_defaults_periods_and_comments_changes_in_place()
    {
        var before = Table("orders", Column("id", notNull: true), Column("note", "NVARCHAR(20)"), Column("qty"), Column("flag", "BIT"));
        before.Columns[2].Default = "0";
        before.Columns[3].Hidden = false;
        before.Comment = "Orders";
        before.Columns[1].Comment = "A note";
        before.Indexes.Add(new ModelIndex { Kind = IndexKind.Primary, Columns = [new ModelIndexColumn { Column = "id" }] });
        before.Indexes.Add(new ModelIndex { Name = "ft", Kind = IndexKind.FullText, Columns = [new ModelIndexColumn { Column = "note" }] });
        before.Indexes.Add(new ModelIndex { Name = "cs", Kind = IndexKind.Columnstore, Columns = [new ModelIndexColumn { Column = "qty" }] });
        before.Checks.Add(new ModelCheck { Name = "ck_on", Expression = "qty > 0" });
        before.Checks.Add(new ModelCheck { Name = "ck_off", Expression = "qty < 9", Enforced = false });
        before.Compression = "PAGE";

        var after = Edit(before, t =>
        {
            t.Name = "purchases";
            t.Columns[1] = new ModelColumn { Name = "note", Type = "NVARCHAR(40)", Collation = "Latin1_General_100_CI_AS", Sparse = true, OldName = "note" };
            t.Columns[2].Default = null;
            t.Columns[3].Hidden = true;
            t.Columns[3].Default = "1";
            t.Columns.Add(new ModelColumn { Name = "valid_from", Type = "DATETIME2", NotNull = true, GeneratedAlways = "ROW START" });
            t.Columns.Add(new ModelColumn { Name = "valid_to", Type = "DATETIME2", NotNull = true, GeneratedAlways = "ROW END" });
            t.Indexes.RemoveAt(2);
            t.Checks[0].Enforced = false;
            t.Checks[1].Enforced = true;
            t.Checks.Add(new ModelCheck { Name = "ck_new", Expression = "flag = 1", Enforced = false });
            t.Compression = null;
            t.Comment = null;
            t.Columns[1].Comment = null;
        });
        var script = Sql.AlterScript("dbo", before, after, Options);
        foreach (var part in new[]
        {
            "EXEC sp_rename N'[dbo].[orders]', N'purchases';", "DROP FULLTEXT INDEX ON [dbo].[purchases];", "DROP INDEX [cs] ON [dbo].[purchases];",
            "ALTER TABLE [dbo].[purchases] ALTER COLUMN [note] NVARCHAR(40) COLLATE Latin1_General_100_CI_AS SPARSE NULL;",
            "ALTER TABLE [dbo].[purchases] ALTER COLUMN [flag] ADD HIDDEN;", "ALTER TABLE [dbo].[purchases] ADD DEFAULT (1) FOR [flag];",
            "PERIOD FOR SYSTEM_TIME ([valid_from], [valid_to])", "ALTER TABLE [dbo].[purchases] NOCHECK CONSTRAINT [ck_new];",
            "ALTER TABLE [dbo].[purchases] NOCHECK CONSTRAINT [ck_on];", "ALTER TABLE [dbo].[purchases] WITH CHECK CHECK CONSTRAINT [ck_off];",
            "ALTER TABLE [dbo].[purchases] REBUILD WITH (DATA_COMPRESSION = NONE);", "EXEC sys.sp_dropextendedproperty",
            "CREATE FULLTEXT INDEX ON [dbo].[purchases] ([note]) KEY INDEX [ft];",
        })
        {
            script.ShouldContain(part, Case.Sensitive, script);
        }

        script.ShouldNotContain("DROP CONSTRAINT [PK_orders]", Case.Sensitive, "the key is kept");
        script.ShouldNotContain("sp_addextendedproperty");

        // Only a column of the period added, the hidden flag cleared and a key dropped under the old name.
        var lone = Edit(after, t =>
        {
            t.Columns.RemoveAll(c => c.GeneratedAlways is not null);
            t.Columns.Add(new ModelColumn { Name = "valid_from", Type = "DATETIME2", NotNull = true, GeneratedAlways = "ROW START" });
            t.Columns[3].Hidden = false;
            t.Indexes.RemoveAt(0);
        });
        var keyless = Sql.AlterScript("dbo", after, lone, Options);
        keyless.ShouldContain("ALTER TABLE [dbo].[purchases] DROP CONSTRAINT [PK_purchases];", Case.Sensitive, keyless);
        keyless.ShouldContain("ALTER TABLE [dbo].[purchases] ALTER COLUMN [flag] DROP HIDDEN;");
        keyless.ShouldNotContain("PERIOD FOR SYSTEM_TIME ([");
    }

    [Fact]
    [Feature("DSGN-0113")]
    public void A_check_on_a_retyped_column_is_dropped_and_added_again_and_the_others_stay()
    {
        var before = Table("t", Column("qty"), Column("flag", "BIT"));
        before.Checks.Add(new ModelCheck { Name = "ck_q", Expression = "qty > 0" });
        before.Checks.Add(new ModelCheck { Name = "ck_f", Expression = "flag = 1" });
        var script = Sql.AlterScript("dbo", before, Edit(before, t => t.Columns[0].Type = "BIGINT"), Options);
        script.ShouldContain("ALTER TABLE [dbo].[t] DROP CONSTRAINT [ck_q];", Case.Sensitive, script);
        script.ShouldContain("ALTER TABLE [dbo].[t] ADD CONSTRAINT [ck_q]", Case.Sensitive, script);
        script.ShouldNotContain("[ck_f]", Case.Sensitive, script);
    }

    [Fact]
    [Feature("DSGN-0113")]
    public void Memory_optimized_tables_change_their_indexes_as_table_elements_and_a_new_trigger_is_a_batch_of_its_own()
    {
        var before = Table("hot", Column("id", notNull: true), Column("code", "CHAR(4)", notNull: true));
        before.MemoryOptimized = true;
        before.Indexes.Add(new ModelIndex { Name = "pk_hot", Kind = IndexKind.Primary, Columns = [new ModelIndexColumn { Column = "id" }] });
        before.Indexes.Add(new ModelIndex { Name = "ix_code", Kind = IndexKind.Index, Columns = [new ModelIndexColumn { Column = "code" }] });
        var after = Edit(before, t =>
        {
            t.Indexes[1] = new ModelIndex { Name = "ix_code", Kind = IndexKind.Index, Using = "HASH", BucketCount = 64, Columns = [new ModelIndexColumn { Column = "code" }] };
            t.Indexes.Add(new ModelIndex { Name = "uq_code", Kind = IndexKind.Unique, Columns = [new ModelIndexColumn { Column = "code" }] });
        });
        var script = Sql.AlterScript("dbo", before, after, Options);
        script.ShouldContain("ALTER TABLE [dbo].[hot] DROP INDEX [ix_code];", Case.Sensitive, script);
        script.ShouldContain("ALTER TABLE [dbo].[hot] ADD INDEX [ix_code] HASH ([code]) WITH (BUCKET_COUNT = 64);", Case.Sensitive, script);
        script.ShouldContain("ALTER TABLE [dbo].[hot] ADD CONSTRAINT [uq_code] UNIQUE NONCLUSTERED ([code]);", Case.Sensitive, script);

        var triggered = Edit(before, t => t.Triggers.Add(new ModelTrigger { Name = "trg", Timing = "AFTER", Event = "INSERT", Body = "SET NOCOUNT ON;" }));
        Sql.AlterScript("dbo", before, triggered, Options).ShouldBe("CREATE TRIGGER [dbo].[trg] ON [dbo].[hot] AFTER INSERT AS\nSET NOCOUNT ON;\nGO");
        Sql.AlterScript("dbo", before, Edit(before, _ => { }), Options).ShouldBeEmpty();
    }

    [Fact]
    [Feature("DSGN-0115")]
    public void A_rebuild_copies_only_columns_that_were_plain_before_and_after_and_a_retyped_key_column_drops_its_foreign_key()
    {
        var before = Table("t", Column("a"), new ModelColumn { Name = "g", Type = "INT", Generated = "a * 2", OldName = "g" },
            new ModelColumn { Name = "p", Type = "DATETIME2", GeneratedAlways = "ROW START", OldName = "p" });
        var after = Table("t", Column("a"), new ModelColumn { Name = "g2", Type = "INT", OldName = "g" }, new ModelColumn { Name = "p2", Type = "DATETIME2", OldName = "p" },
            new ModelColumn { Name = "n", Type = "INT", OldName = "gone" });
        var script = SqlServerModelSql.Rebuild("dbo", before, after);
        script.ShouldContain("SELECT [a] INTO [dbo].[DUDE_rebuild_t] FROM [dbo].[t];", Case.Sensitive, script);
        script.ShouldContain("INSERT INTO [dbo].[t] ([a]) SELECT [a] FROM [dbo].[DUDE_rebuild_t];", Case.Sensitive, script);

        // The key's text stays, but its column changes type: it goes first and comes back after.
        var keyed = Table("orders", Column("id", notNull: true), Column("customer"));
        keyed.ForeignKeys.Add(new ModelForeignKey { Name = "fk_customer", Columns = ["customer"], ReferencedTable = "customers", ReferencedColumns = ["id"] });
        var widened = Sql.AlterScript("dbo", keyed, Edit(keyed, t => t.Columns[1].Type = "BIGINT"), Options);
        widened.ShouldContain("DROP CONSTRAINT [fk_customer];", Case.Sensitive, widened);
        SqlServerModelSql.Boundaries(new ModelPartitioning { Partitions = [new() { Values = "LESS THAN (10)" }, new() { Values = " (20) " }, new() { Values = "MAXVALUE" }, new() { Values = "" }, new() { Values = "LESS THAN MAXVALUE" }] })
            .ShouldBe(["10", "20"], "MAXVALUE and empty values are no boundaries");
        var cascading = Sql.AlterScript("dbo", keyed, Edit(keyed, t => t.ForeignKeys[0].OnDelete = "CASCADE"), Options);
        cascading.ShouldContain("DROP CONSTRAINT [fk_customer];", Case.Sensitive, cascading);
        cascading.ShouldContain("ON DELETE CASCADE", Case.Sensitive, cascading);
        widened.IndexOf("ADD CONSTRAINT [fk_customer]", StringComparison.Ordinal).ShouldBeGreaterThan(widened.IndexOf("ALTER COLUMN [customer] BIGINT", StringComparison.Ordinal), widened);
    }

    [Fact]
    [Feature("DSGN-0115")]
    public void A_rebuild_switches_versioning_off_drops_its_own_scheme_and_copies_no_rows_when_no_column_is_kept()
    {
        var before = Table("log", Column("id", notNull: true), new ModelColumn { Name = "total", Generated = "id * 2", OldName = "total" });
        before.SystemVersioned = true;
        before.Partitioning = new ModelPartitioning { Method = "RANGE RIGHT", Expression = "id", Partitions = [new ModelPartition { Name = "p1", Values = "10" }] };
        var after = Edit(before, t =>
        {
            t.Columns.Clear();
            t.Columns.Add(new ModelColumn { Name = "other", Type = "INT" });
            t.Partitioning = null;
            t.SystemVersioned = false;
        });
        var script = Sql.AlterScript("dbo", before, after, Options);
        foreach (var part in new[]
        {
            "ALTER TABLE [dbo].[log] SET (SYSTEM_VERSIONING = OFF);", "EXEC sp_rename N'[dbo].[log_history]', N'log_history_old';",
            "SELECT 1 AS dude_row INTO [dbo].[DUDE_rebuild_log] FROM [dbo].[log];", "DROP PARTITION SCHEME [ps_log];\nDROP PARTITION FUNCTION [pf_log];",
        })
        {
            script.ShouldContain(part, Case.Sensitive, script);
        }

        script.ShouldNotContain("INSERT INTO");
        script.ShouldNotContain("IDENTITY_INSERT");

        // A table rebuilt into partitions of its own: the function takes the column's type.
        var split = Sql.AlterScript("dbo", after, Edit(after, t => t.Partitioning = new ModelPartitioning { Method = "RANGE LEFT", Expression = "other", Partitions = [new ModelPartition { Name = "p1", Values = "5" }] }), Options);
        split.ShouldContain("CREATE PARTITION FUNCTION [pf_log] (INT) AS RANGE LEFT FOR VALUES (5);", Case.Sensitive, split);

        // A memory-optimized table is rebuilt outside a transaction, either way; its rows come back without identity values to keep.
        var warm = Table("warm", Column("id", notNull: true));
        warm.MemoryOptimized = true;
        Sql.AlterScript("dbo", warm, Edit(warm, t => t.MemoryOptimized = false), Options).ShouldNotContain("BEGIN TRANSACTION");
        var hot = Table("hot", Column("id", notNull: true));
        var colder = Edit(hot, t => t.MemoryOptimized = true);
        var rebuilt = Sql.AlterScript("dbo", hot, colder, Options);
        rebuilt.ShouldNotContain("BEGIN TRANSACTION");
        rebuilt.ShouldContain("INSERT INTO [dbo].[hot] ([id]) SELECT [id] FROM [dbo].[DUDE_rebuild_hot];", Case.Sensitive, rebuilt);
        rebuilt.ShouldNotContain("IDENTITY_INSERT");
    }
}
