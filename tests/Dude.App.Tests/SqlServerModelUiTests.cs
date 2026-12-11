using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Dude.App.Localization;
using Dude.App.ViewModels;
using Dude.Sdk.Modeling;
using Dude.Tools.Modeling;
using static Dude.App.Tests.ConnectionUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// SQL Server models as a user makes them: a model that targets SQL Server, designed in the diagram and the table designer
/// (identity, computed, sparse and period columns, clustered, included, filtered and hash indexes, temporal, graph and
/// memory-optimized tables, sequences, synonyms, schema-bound views) and forward engineered to a script and a live server;
/// a live database reverse engineered into a model (with its object filter) and kept in sync with it; the table designer on
/// live tables, with the change's risks, a rebuild that keeps the rows, the option that blocks rebuilds, and the change
/// saved as a script.
/// </summary>
[Collection(SqlServerUiCollection.Name)]
public sealed class SqlServerModelUiTests(SqlServerUi ms)
{
    private const string Engine = "SQL Server / Azure SQL";

    private static string T(string key) => Loc.Instance[key];

    private static (double X, double Y) Inside(DiagramFigure figure) => (figure.X + 30, figure.Y + 10);

    /// <summary>Waits until a tree row with this label is shown.</summary>
    private static async Task<Control> Row(User u, string label)
    {
        Control? row = null;
        await Until(() =>
        {
            try
            {
                row = u.TreeRow(label);
                return true;
            }
            catch (InvalidOperationException)
            {
                return false;
            }
        }, label + " in the tree");
        return row!;
    }

    /// <summary>Adds a column to the open table designer: name and type.</summary>
    private static void AddColumn(User u, string name, string type)
    {
        u.Tap(T("Model.AddColumn"));
        u.Field(T("Design.Field.name"), name);
        u.Suggest(T("Properties.DataType"), type);
    }

    /// <summary>
    /// Sets a column's default from the column menu: the column search finds its row, which the user scrolls to (the
    /// grid lies below the column's details).
    /// </summary>
    private static void SetDefault(User u, string column, string value)
    {
        u.TypeInto(u.Find<TextBox>(T("Model.FindColumn")), column);
        var row = u.ListRow(T("Model.ColumnGrid"), column);
        row.BringIntoView(); // the user scrolls the editor down to the grid
        Harness.Pump();
        u.ChooseFromSubmenu(row, T("Model.SetDefault"), value);
        u.TypeInto(u.Find<TextBox>(T("Model.FindColumn")), string.Empty);
    }

    /// <summary>Selects a column in the grid after looking it up with the column search, which is cleared again.</summary>
    private static void Pick(User u, string column)
    {
        u.TypeInto(u.Find<TextBox>(T("Model.FindColumn")), column);
        u.Click(u.ListRow(T("Model.ColumnGrid"), column));
        u.TypeInto(u.Find<TextBox>(T("Model.FindColumn")), string.Empty);
    }

    /// <summary>A database with a memory-optimized filegroup (memory-optimized tables need one).</summary>
    private Task<string> MemoryDatabaseAsync(string prefix) => ms.NewDatabaseAsync(prefix, """
        DECLARE @path nvarchar(400) = CAST(SERVERPROPERTY('InstanceDefaultDataPath') AS nvarchar(400)) + DB_NAME() + N'_mem';
        DECLARE @sql nvarchar(max) = N'ALTER DATABASE CURRENT ADD FILEGROUP mem CONTAINS MEMORY_OPTIMIZED_DATA;'
            + N'ALTER DATABASE CURRENT ADD FILE (NAME = N''' + DB_NAME() + N'_mem'', FILENAME = N''' + @path + N''') TO FILEGROUP mem;';
        EXEC (@sql);
        """);

    [AvaloniaFact]
    [Feature("DSGN-0002", "DSGN-0003", "DSGN-0004", "DSGN-0006", "DSGN-0015", "DSGN-0127", "MODL-0092", "MODL-0113")]
    public async Task A_SQL_Server_model_is_designed_and_forward_engineered_to_a_script_and_a_live_server()
    {
        var db = await MemoryDatabaseAsync("mfwd");
        try
        {
            using var h = new Harness();
            var u = new User(h);
            ms.Add(h, "Target", db);

            // File › New model asks which engine the model targets; cancelling makes none.
            u.Menu(T("Menu.File"), T("Cmd.NewModel"));
            await u.Reply(h, Path.Combine(h.Root, "none"));
            await Until(() => h.ViewModel.Choice.IsOpen, "the engine question");
            u.DismissMenu(h);
            h.ViewModel.Choice.Options.ShouldBe(["MySQL / MariaDB", Engine, T("Common.Cancel")]);
            u.Answer(h, T("Common.Cancel"));
            await Until(() => !h.ViewModel.Choice.IsOpen, "the question to close");
            h.ViewModel.Factory.OpenDocuments.OfType<ModelDocumentViewModel>().ShouldBeEmpty();

            var model = await u.NewModel(h, "erp", Engine);
            (model.Model.Engine, model.Model.Schemas.Single().Name, model.Model.Schemas.Single().Charset, model.Model.Options.TargetVersion).ShouldBe(("sqlserver", "dbo", (string?)null, "2022"));
            u.Expand(h, T("Model.Options"));
            u.Find<TextBlock>(Engine).IsEffectivelyVisible.ShouldBeTrue("the options show the engine");
            u.Pick(T("Model.Naming.OnDelete"), "SET DEFAULT");
            model.Model.Options.ForeignKeyOnDelete.ShouldBe("SET DEFAULT");
            u.Pick(T("Model.Naming.OnDelete"), "NO ACTION");

            // A table with page compression; a table with an identity that starts at 1000, a defaulted, a sparse, a computed
            // and a period column, a filtered index with included columns, a check, a trigger and system versioning (SQL
            // Server compresses no table with sparse columns).
            var diagram = u.FirstDiagram(h, model);
            var customersFigure = u.Place(diagram, "Model.Figure.Table", 340, 40);
            var ordersFigure = u.Place(diagram, "Model.Figure.Table", 40, 40);
            u.DoubleClickCanvas(h, diagram, Inside(customersFigure));
            u.HeaderTab(h, T("DataSource.TabOptions"));
            u.Field(T("Design.Field.name"), "customers");
            u.Pick(T("Model.Compression"), "PAGE");
            u.Tap(T("Model.CloseEditor"));
            u.DoubleClickCanvas(h, diagram, Inside(ordersFigure));
            var designer = model.Editor.ShouldBeOfType<TableDesignViewModel>();
            var orders = designer.Table;
            u.TryFind<CheckBox>($"{T("Model.Flag.UN")} id").ShouldBeNull("SQL Server has no unsigned columns");
            u.HeaderTab(h, T("DataSource.TabOptions"));
            u.Field(T("Design.Field.name"), "orders");
            u.TryFind<ComboBox>(T("Model.RowFormat")).ShouldBeNull("nor row formats");
            u.Field(T("Design.Field.comment"), "Orders of customers");
            u.Check(T("Model.SystemVersioned"));
            orders.Columns.Select(c => (c.Name, c.GeneratedAlways, c.Hidden)).ShouldBe([("id", null, false), ("valid_from", "ROW START", true), ("valid_to", "ROW END", true)]);
            u.Field(T("Model.HistoryTable"), "dbo.orders_log");
            u.Field(T("Model.Filegroup"), "PRIMARY");
            (orders.SystemVersioned, orders.HistoryTable, orders.Filegroup).ShouldBe((true, "dbo.orders_log", "PRIMARY"));
            model.Model.Schemas[0].Tables.Single(t => t.Name == "customers").Compression.ShouldBe("PAGE");
            u.Field(T("Model.Filegroup"), string.Empty);

            u.HeaderTab(h, T("Explorer.Columns"));
            u.Click(u.ListRow(T("Model.ColumnGrid"), "id"));
            u.Field(T("Design.Field.start"), "1000");
            u.Field(T("Design.Field.increment"), "10");
            AddColumn(u, "customer_id", "int");
            AddColumn(u, "qty", "int");
            u.Check($"{T("Model.Flag.NN")} qty");
            SetDefault(u, "qty", "0");
            AddColumn(u, "placed", "datetime2");
            SetDefault(u, "placed", "SYSUTCDATETIME()");
            SetDefault(u, "placed", "GETDATE()");
            AddColumn(u, "ref", "uniqueidentifier");
            SetDefault(u, "ref", "NEWID()");
            u.TryFind<MenuItem>("CURRENT_TIMESTAMP").ShouldBeNull();
            AddColumn(u, "note", "nvarchar(200)");
            u.Check(T("Model.Sparse"));
            u.Field(T("Design.Field.collation"), "Latin1_General_100_CI_AS");
            AddColumn(u, "total", "int");
            u.Check($"{T("Model.Flag.G")} total");
            u.Field(T("Properties.Generated"), "qty * 2");
            u.Check(T("Model.Stored"));
            var column = orders.Column("note")!;
            (column.Sparse, column.Collation, orders.Column("total")!.Generated, orders.Column("total")!.Stored, orders.Column("qty")!.Default, orders.Column("placed")!.Default, orders.Column("ref")!.Default)
                .ShouldBe((true, "Latin1_General_100_CI_AS", "qty * 2", true, "0", "GETDATE()", "NEWID()"));
            (orders.Columns[0].IdentitySeed, orders.Columns[0].IdentityIncrement).ShouldBe(("1000", "10"));

            // The column search narrows the grid; the period columns are hidden and generated always.
            u.TypeInto(u.Find<TextBox>(T("Model.FindColumn")), "VALID");
            designer.Columns.Where(c => c.Matches).Select(c => c.Name).ShouldBe(["valid_from", "valid_to"]);
            h.Screenshot("mssql-model-column-search");
            u.Click(u.ListRow(T("Model.ColumnGrid"), "valid_to"));
            u.Find<ComboBox>(T("Model.Period")).SelectedItem.ShouldBe("ROW END");
            u.Check(T("Model.Hidden"), false);
            orders.Column("valid_to")!.Hidden.ShouldBeFalse();
            u.Check(T("Model.Hidden"));
            u.Pick(T("Model.Period"), string.Empty);
            orders.Column("valid_to")!.GeneratedAlways.ShouldBeNull();
            u.Pick(T("Model.Period"), "ROW END");
            u.TypeInto(u.Find<TextBox>(T("Model.FindColumn")), string.Empty);
            designer.Columns.ShouldAllBe(c => c.Matches);

            // Indexes: the kinds SQL Server has, clustering, included columns and a filter.
            u.HeaderTab(h, T("Explorer.Indexes"));
            u.Tap(T("Model.AddIndex"));
            u.Find<ComboBox>(T("Properties.Kind")).Items.Cast<string>().ShouldBe(["Primary", "Unique", "Index", "FullText", "Spatial", "Columnstore", "Json", "Vector"]);
            u.Field(T("Design.Field.name"), "IX_orders_qty");
            u.Field(T("Explorer.Columns"), "qty");
            u.Pick(T("Model.Clustered"), "NONCLUSTERED");
            u.Field(T("Design.Field.include"), "note, placed");
            u.Field(T("Model.IndexFilter"), "qty > 0");
            var index = orders.Indexes.Single(i => i.Name == "IX_orders_qty");
            (index.Clustered, string.Join(",", index.Included), index.Filter).ShouldBe((false, "note,placed", "qty > 0"));
            u.TryFind<TextBox>(T("Design.Field.keyBlockSize")).ShouldBeNull("MySQL's index options are hidden");

            // A foreign key, a check and a trigger with SQL Server's actions, timings and events.
            u.HeaderTab(h, T("Explorer.ForeignKeys"));
            u.Tap(T("Model.AddForeignKey"));
            u.Field(T("Explorer.Columns"), "customer_id");
            u.Suggest(T("Properties.References"), "dbo.customers");
            u.Field(T("Model.ReferencedColumns"), "id");
            u.Find<ComboBox>(T("Properties.OnDelete")).Items.Cast<string>().ShouldBe(["", "NO ACTION", "CASCADE", "SET NULL", "SET DEFAULT"]);
            u.Pick(T("Properties.OnDelete"), "CASCADE");
            u.HeaderTab(h, T("Explorer.Checks"));
            u.Tap(T("Model.AddCheck"));
            u.Field(T("Design.Field.name"), "CK_orders_qty");
            u.Field(T("Properties.Expression"), "qty >= 0");
            u.Check(T("Model.Enforced"), false);
            orders.Checks.Single().Enforced.ShouldBeFalse("SQL Server makes it WITH NOCHECK");
            u.Check(T("Model.Enforced"));
            u.HeaderTab(h, T("Explorer.Triggers"));
            u.Tap(T("Model.AddTrigger"));
            u.Field(T("Design.Field.name"), "trg_orders");
            u.Find<ComboBox>(T("Design.Field.timing")).Items.Cast<string>().ShouldBe(["AFTER", "INSTEAD OF"]);
            u.Pick(T("Design.Field.timing"), "AFTER");
            u.Pick(T("Design.Field.event"), "INSERT, UPDATE");
            u.Field(T("Design.Field.body"), "SET NOCOUNT ON;");
            u.TryFind<TextBox>(T("Design.Field.order")).ShouldBeNull();
            h.Screenshot("mssql-model-table-designer");
            u.Tap(T("Model.CloseEditor"));

            // A memory-optimized table with a hash primary key, and a graph node table.
            var sessionsFigure = u.Place(diagram, "Model.Figure.Table", 40, 320);
            u.DoubleClickCanvas(h, diagram, Inside(sessionsFigure));
            var sessions = model.Editor.ShouldBeOfType<TableDesignViewModel>().Table;
            u.HeaderTab(h, T("DataSource.TabOptions"));
            u.Field(T("Design.Field.name"), "sessions");
            u.Check(T("Model.MemoryOptimized"));
            u.Pick(T("Model.Durability"), "SCHEMA_ONLY");
            u.HeaderTab(h, T("Explorer.Indexes"));
            u.Click(u.ListRow(T("Explorer.Indexes"), model.Editor.ShouldBeOfType<TableDesignViewModel>().Indexes[0].Summary));
            u.Pick(T("Model.Clustered"), "NONCLUSTERED");
            u.Pick(T("Design.Field.using"), "HASH");
            u.Field(T("Model.BucketCount"), "1024");
            (sessions.MemoryOptimized, sessions.Durability, sessions.Indexes[0].Using, sessions.Indexes[0].BucketCount).ShouldBe((true, "SCHEMA_ONLY", "HASH", 1024));
            u.Tap(T("Model.CloseEditor"));
            var tagsFigure = u.Place(diagram, "Model.Figure.Table", 340, 320);
            u.DoubleClickCanvas(h, diagram, Inside(tagsFigure));
            u.HeaderTab(h, T("DataSource.TabOptions"));
            u.Field(T("Design.Field.name"), "tags");
            u.Pick(T("Model.GraphTable"), "node");
            model.Editor.ShouldBeOfType<TableDesignViewModel>().Table.Graph.ShouldBe("node");
            u.Tap(T("Model.CloseEditor"));

            // A schema-bound view (no MySQL algorithm or security).
            var viewFigure = u.Place(diagram, "Model.Figure.View", 640, 40);
            u.DoubleClickCanvas(h, diagram, Inside(viewFigure));
            model.Editor.ShouldBeOfType<ViewEditorViewModel>();
            u.TryFind<ComboBox>(T("Design.Field.algorithm")).ShouldBeNull();
            u.Field(T("Design.Field.name"), "big_orders");
            u.Check(T("Design.Field.schemaBinding"));
            u.Find<ComboBox>(T("Design.Field.checkOption")).Items.Cast<string>().ShouldBe(["NONE", "CASCADED"]);
            u.Field(T("Design.Field.query"), "SELECT id, qty FROM dbo.orders WHERE qty > 10");
            model.Model.Schemas[0].Views.Single().SchemaBinding.ShouldBeTrue();
            u.Tap(T("Model.CloseEditor"));

            // The schema: no character set; a sequence, a synonym and a procedure in T-SQL are added from its editor.
            u.Page(h, model.Pages[0]);
            u.Row(T("Explorer.Schemas"), "dbo");
            model.Editor.ShouldBeOfType<SchemaEditorViewModel>();
            u.TryFind<TextBox>(T("Design.Field.charset")).ShouldBeNull();
            u.Tap(T("Model.AddSequence"));
            model.Editor.ShouldBeOfType<SequenceEditorViewModel>();
            u.Field(T("Design.Field.name"), "order_no");
            u.Suggest(T("Properties.DataType"), string.Empty);
            model.Model.Schemas[0].Sequences.Single().Type.ShouldBe("BIGINT", "a sequence without a type is a bigint");
            u.Suggest(T("Properties.DataType"), "INT");
            u.Field(T("Design.Field.start"), "100");
            u.Field(T("Design.Field.increment"), "5");
            u.Field(T("Design.Field.minValue"), "100");
            u.Field(T("Design.Field.maxValue"), "1000");
            u.Field(T("Design.Field.cache"), "0");
            u.Check(T("Design.Field.cycle"));
            u.Field(T("Design.Field.comment"), "Order numbers");
            var sequence = model.Model.Schemas[0].Sequences.Single();
            (sequence.Name, sequence.Type, sequence.Start, sequence.Increment, sequence.Minimum, sequence.Maximum, sequence.Cache, sequence.Cycle, sequence.Comment)
                .ShouldBe(("order_no", "INT", "100", "5", "100", "1000", "0", true, "Order numbers"));
            h.Screenshot("mssql-model-sequence");
            u.Page(h, model.Pages[0]);
            u.Row(T("Explorer.Schemas"), "dbo");
            u.Tap(T("Model.AddSynonym"));
            model.Editor.ShouldBeOfType<SynonymEditorViewModel>();
            u.Field(T("Design.Field.name"), "purchases");
            u.Field(T("Design.Field.synonymFor"), "dbo.orders");
            u.Field(T("Design.Field.comment"), "Old name");
            (model.Model.Schemas[0].Synonyms.Single().Target, model.Model.Schemas[0].Synonyms.Single().Comment).ShouldBe(("dbo.orders", "Old name"));
            u.Page(h, model.Pages[0]);
            u.Row(T("Explorer.Schemas"), "dbo");
            u.Tap(T("Model.AddRoutine"));
            model.Model.Schemas[0].Routines.Single().Definition.ShouldBe("CREATE PROCEDURE routine\nAS\nBEGIN\n    SET NOCOUNT ON;\nEND");
            u.Tap(T("Model.CloseEditor"));

            // Second ones get names of their own; deleted again from their editors.
            var dbo = model.Model.Schemas[0];
            foreach (var (add, count) in new (string, Func<int>)[] { ("Model.AddSequence", () => dbo.Sequences.Count), ("Model.AddSynonym", () => dbo.Synonyms.Count), ("Model.AddRoutine", () => dbo.Routines.Count) })
            {
                u.Page(h, model.Pages[0]);
                u.Row(T("Explorer.Schemas"), "dbo");
                u.Tap(T(add));
                count().ShouldBe(2, add);
                u.Tap(T("Explorer.Delete"));
                count().ShouldBe(1, add);
            }

            u.Page(h, model.Pages[0]);
            u.Row(T("Explorer.Schemas"), "dbo");
            u.Tap(T("Model.CloseEditor"));

            // The catalog lists the sequence and the synonym; a double click opens their editors.
            u.HeaderTab(h, T("Model.Catalog"));
            u.ToggleExpanded("dbo");
            u.DoubleClick(u.TreeRow("purchases"));
            model.Editor.ShouldBeOfType<SynonymEditorViewModel>().Name.ShouldBe("purchases");
            u.DoubleClick(u.TreeRow("order_no"));
            model.Editor.ShouldBeOfType<SequenceEditorViewModel>().Name.ShouldBe("order_no");
            u.Tap(T("Model.CloseEditor"));

            // A target version with JSON and vectors: the designer offers their types and indexes.
            u.Page(h, model.Pages[0]);
            u.Expand(h, T("Model.Options"));
            u.Pick(T("Model.ModelTargetVersion"), "2025");
            u.FirstDiagram(h, model);
            var vectorsFigure = u.Place(diagram, "Model.Figure.Table", 640, 320);
            u.DoubleClickCanvas(h, diagram, Inside(vectorsFigure));
            var vectors = model.Editor.ShouldBeOfType<TableDesignViewModel>();
            vectors.DataTypes.ShouldContain("VECTOR(3)");
            vectors.DataTypes.ShouldContain("JSON");
            u.HeaderTab(h, T("DataSource.TabOptions"));
            u.Field(T("Design.Field.name"), "docs");
            u.HeaderTab(h, T("Explorer.Columns"));
            AddColumn(u, "body", "json");
            AddColumn(u, "embedding", "vector(3)");
            u.HeaderTab(h, T("Explorer.Indexes"));
            u.Tap(T("Model.AddIndex"));
            u.Pick(T("Properties.Kind"), "Json");
            u.Field(T("Design.Field.name"), "JX_docs_body");
            u.Field(T("Explorer.Columns"), "body");
            u.Field(T("Model.IndexOptions"), "FOR ('$.a')");
            vectors.Table.Indexes.Single(i => i.Name == "JX_docs_body").Options.ShouldBe("FOR ('$.a')");
            u.Tap(T("Model.CloseEditor"));

            // Forward engineering to a script: GO batches; comments, storage and sequences can be left out; the JSON
            // table, which SQL Server 2022 has no types for, is left out by the object filter.
            u.ModelMenu("Model.Menu.Engineering", T("Model.ForwardToScript"));
            var forward = model.ActiveTask.ShouldBeOfType<ForwardEngineerViewModel>();
            u.Pick(T("Model.TargetVersion"), "2022");
            u.TryFind<CheckBox>(T("Model.GenerateUse")).ShouldBeNull();
            var script = forward.Script;
            foreach (var part in new[]
            {
                "SET QUOTED_IDENTIFIER ON;\nGO\n\nCREATE SEQUENCE", "IDENTITY(1000, 10)", "SPARSE", "AS (qty * 2) PERSISTED", "PERIOD FOR SYSTEM_TIME ([valid_from], [valid_to])",
                "SYSTEM_VERSIONING = ON (HISTORY_TABLE = [dbo].[orders_log])", "DATA_COMPRESSION = PAGE", "MEMORY_OPTIMIZED = ON", "DURABILITY = SCHEMA_ONLY",
                "WITH (BUCKET_COUNT = 1024)", "AS NODE", "INCLUDE ([note], [placed])", "WHERE qty > 0", "WITH SCHEMABINDING", "CREATE SEQUENCE [dbo].[order_no] AS INT",
                "CREATE SYNONYM [dbo].[purchases] FOR dbo.orders", "MS_Description", "ON DELETE CASCADE", "CREATE TRIGGER [dbo].[trg_orders]",
            })
            {
                script.ShouldContain(part, Case.Sensitive, script);
            }

            u.Check(T("Model.IncludeComments"), false);
            u.Check(T("Model.IncludeStorage"), false);
            u.Check(T("Model.IncludeSequences"), false);
            (forward.Script.Contains("MS_Description", StringComparison.Ordinal), forward.Script.Contains("DATA_COMPRESSION", StringComparison.Ordinal),
                forward.Script.Contains("CREATE SEQUENCE", StringComparison.Ordinal), forward.Script.Contains("CREATE SYNONYM", StringComparison.Ordinal)).ShouldBe((false, false, false, false));
            u.Check(T("Model.IncludeComments"));
            u.Check(T("Model.IncludeStorage"));
            u.Check(T("Model.IncludeSequences"));
            forward.Script.ShouldBe(script);
            u.Check("dbo.docs", false);
            forward.Script.ShouldNotContain("[docs]");
            h.Screenshot("mssql-model-forward-script");
            u.Tap(T("Model.SaveScript"));
            await u.Reply(h, Path.Combine(h.Root, "erp.sql"));
            File.ReadAllText(Path.Combine(h.Root, "erp.sql")).ShouldBe(forward.Script);
            u.Tap(T("Model.CloseTask"));

            // ... and to the live server, batch by batch.
            u.ModelMenu("Model.Menu.Engineering", T("Model.ForwardToServer"));
            var toServer = model.ActiveTask.ShouldBeOfType<ForwardEngineerViewModel>();
            u.Pick(T("Model.TargetVersion"), "2022");
            u.Pick(T("Console.DataSource"), "Target");
            u.Check("dbo.docs", false);
            u.Tap(T("Model.RunOnServer"));
            await Until(() => toServer.IsIdle && toServer.Status.Length > 0, "the script to run");
            toServer.StatusIsError.ShouldBeFalse(toServer.Status);
            (await ms.ScalarAsync("""
                SELECT CONCAT(
                    (SELECT CONCAT(CAST(seed_value AS int), '/', CAST(increment_value AS int)) FROM sys.identity_columns WHERE object_id = OBJECT_ID('dbo.orders')), '|',
                    (SELECT is_sparse FROM sys.columns WHERE object_id = OBJECT_ID('dbo.orders') AND name = 'note'), '|',
                    (SELECT is_persisted FROM sys.computed_columns WHERE object_id = OBJECT_ID('dbo.orders')), '|',
                    (SELECT temporal_type_desc FROM sys.tables WHERE name = 'orders'), '|', OBJECT_ID('dbo.orders_log') - OBJECT_ID('dbo.orders_log'), '|',
                    (SELECT CONCAT(is_memory_optimized, durability_desc) FROM sys.tables WHERE name = 'sessions'), '|',
                    (SELECT is_node FROM sys.tables WHERE name = 'tags'), '|',
                    (SELECT has_filter FROM sys.indexes WHERE name = 'IX_orders_qty'), '|',
                    (SELECT COUNT(*) FROM sys.sequences WHERE name = 'order_no'), (SELECT COUNT(*) FROM sys.synonyms WHERE name = 'purchases'), '|',
                    OBJECTPROPERTY(OBJECT_ID('dbo.big_orders'), 'IsSchemaBound'), OBJECT_ID('dbo.docs'))
                """, db)).ShouldBe("1000/10|1|1|SYSTEM_VERSIONED_TEMPORAL_TABLE|0|1SCHEMA_ONLY|1|1|11|1");
            await ms.SqlAsync("INSERT dbo.customers DEFAULT VALUES; INSERT dbo.orders (customer_id, qty) VALUES (1, 3);", db);
            (await ms.ScalarAsync("SELECT CONCAT(id, '/', total) FROM dbo.orders", db)).ShouldBe("1000/6");
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            await ms.DropDatabaseAsync(db);
        }
    }

    private const string Shop = """
        CREATE SCHEMA sales;
        GO
        CREATE TYPE sales.phone FROM varchar(20) NOT NULL;
        GO
        CREATE SEQUENCE sales.order_no AS int START WITH 10 INCREMENT BY 1;
        CREATE TABLE sales.customers (id int IDENTITY(1, 1) NOT NULL CONSTRAINT PK_customers PRIMARY KEY, name nvarchar(40) NOT NULL, phone sales.phone NULL);
        CREATE TABLE sales.orders (
            id int NOT NULL CONSTRAINT PK_orders PRIMARY KEY DEFAULT (NEXT VALUE FOR sales.order_no),
            customer_id int NOT NULL CONSTRAINT FK_orders_customers REFERENCES sales.customers (id),
            qty int NOT NULL CONSTRAINT CK_orders_qty CHECK (qty > 0),
            total AS (qty * 2) PERSISTED,
            valid_from datetime2 GENERATED ALWAYS AS ROW START HIDDEN NOT NULL,
            valid_to datetime2 GENERATED ALWAYS AS ROW END HIDDEN NOT NULL,
            PERIOD FOR SYSTEM_TIME (valid_from, valid_to))
            WITH (SYSTEM_VERSIONING = ON (HISTORY_TABLE = sales.orders_history));
        CREATE INDEX IX_orders_qty ON sales.orders (qty) INCLUDE (total) WHERE qty > 1;
        CREATE SYNONYM sales.purchases FOR sales.orders;
        GO
        CREATE VIEW sales.big_orders AS SELECT id, qty FROM sales.orders WHERE qty > 10;
        GO
        CREATE PROCEDURE sales.order_count AS SELECT COUNT(*) FROM sales.orders;
        GO
        INSERT sales.customers (name) VALUES (N'Ann');
        INSERT sales.orders (customer_id, qty) VALUES (1, 5);
        """;

    [AvaloniaFact]
    [Feature("MODL-0102", "MODL-0092", "CMPR-0061", "CMPR-0062")]
    public async Task A_live_database_is_reverse_engineered_with_a_filter_and_kept_in_sync()
    {
        var db = await ms.NewDatabaseAsync("mrev", Shop);
        try
        {
            using var h = new Harness();
            var u = new User(h);
            ms.Add(h, "Shop", db);

            // A model made from a database takes its engine: the list offers every database with a model.
            u.Click(u.Find<Button>(T("Welcome.ModelFromDatabase")));
            await u.AnswerPrompt(h, Path.Combine(h.Root, "shop"));
            await Until(() => h.ViewModel.Factory.ActiveDocument is ModelDocumentViewModel { ActiveTask: ReverseEngineerViewModel }, "the model with reverse engineering open");
            var model = (ModelDocumentViewModel)h.ViewModel.Factory.ActiveDocument!;
            var reverse = (ReverseEngineerViewModel)model.ActiveTask!;
            model.Model.Engine.ShouldBe("mysql");
            u.Pick(T("Console.DataSource"), "Shop");
            u.Tap(T("Model.LoadObjects"));
            await Until(() => reverse.IsIdle && reverse.HasObjects, "the database's objects");
            reverse.StatusIsError.ShouldBeFalse(reverse.Status);
            (model.Model.Engine, model.Model.Schemas.Single().Name).ShouldBe(("sqlserver", "dbo"));
            reverse.Objects.Select(o => o.Label).ShouldBe(
            [
                "sales.customers (" + T("Model.ObjectKind.Table") + ")", "sales.orders (" + T("Model.ObjectKind.Table") + ")",
                "sales.big_orders (" + T("Model.ObjectKind.View") + ")", "sales.order_count (" + T("Model.ObjectKind.Procedure") + ")",
                "sales.order_no (" + T("Model.ObjectKind.Sequence") + ")", "sales.purchases (" + T("Model.ObjectKind.Synonym") + ")",
                "sales.phone (" + T("Model.ObjectKind.Type") + ")",
            ], ignoreOrder: true);
            u.Check("sales.big_orders (" + T("Model.ObjectKind.View") + ")", false);
            h.Screenshot("mssql-model-reverse");
            u.Tap(T("Model.Import"));
            await Until(() => reverse.IsIdle && model.Model.Schemas.Any(s => s.Name == "sales"), "the objects to be imported");
            reverse.StatusIsError.ShouldBeFalse(reverse.Status);
            var sales = model.Model.Schemas.Single(s => s.Name == "sales");
            string.Join(",", sales.Tables.Select(t => t.Name).Order()).ShouldBe("customers,orders", "the history table is part of its table");
            sales.Views.ShouldBeEmpty("the view was left out");
            (sales.Routines.Single().Name, sales.Sequences.Single().Name, sales.Synonyms.Single().Target).ShouldBe(("order_count", "order_no", "[sales].[orders]"));
            model.Model.DataTypes.Single().Name.ShouldBe("sales.phone");
            var orders = sales.Table("orders")!;
            (orders.SystemVersioned, orders.Column("total")!.Generated, orders.Column("valid_from")!.Hidden, orders.Indexes.Single(i => i.Name == "IX_orders_qty").Filter)
                .ShouldBe((true, "[qty]*(2)", true, "[qty]>(1)"));
            u.Tap(T("Model.CloseTask"));

            // A script that does not parse says where.
            u.ModelMenu("Model.Menu.Engineering", T("Model.ImportScript"));
            var import = model.ActiveTask.ShouldBeOfType<ImportScriptViewModel>();
            import.DefaultSchema.ShouldBe("dbo");
            u.Field(T("Model.ScriptToImport"), "CREATE TABLE broken (id int,,);");
            u.Tap(T("Model.Import"));
            import.StatusIsError.ShouldBeTrue();
            import.Status.ShouldStartWith("Line 1:");
            u.Field(T("Model.ScriptToImport"), "CREATE TABLE sales.notes (id int NOT NULL PRIMARY KEY, body nvarchar(max) NULL);\nGO");
            u.Tap(T("Model.Import"));
            sales.Table("notes").ShouldNotBeNull();
            u.Tap(T("Model.CloseTask"));

            // The model changes; synchronising adds the new column and table to the database and keeps the rows.
            u.HeaderTab(h, T("Model.Catalog"));
            u.ToggleExpanded("sales");
            u.DoubleClick(u.TreeRow("customers"));
            AddColumn(u, "city", "nvarchar(40)");
            u.Tap(T("Model.CloseEditor"));
            u.ModelMenu("Model.Menu.Engineering", T("Model.Sync.Menu"));
            var sync = model.ActiveTask.ShouldBeOfType<ModelSyncViewModel>();
            u.Pick(T("Console.DataSource"), "Shop");
            u.Tap(T("Model.Sync.Compare"));
            await Until(() => sync.IsIdle && sync.IsCompared, "the comparison");
            sync.StatusIsError.ShouldBeFalse(sync.Status);
            string.Join(",", sync.Groups.SelectMany(g => g.Items).Select(i => i.Label).Order()).ShouldBe("sales.big_orders,sales.customers,sales.notes",
                string.Join("\n=====\n", sync.Groups.SelectMany(g => g.Items).Select(i => i.Difference.ModelDdl + "\n----\n" + i.Difference.DatabaseDdl)));
            u.Tap(T("Model.Sync.AllToSource"));
            u.Pick(Loc.Instance.Format("Model.Sync.DirectionOf", "sales.big_orders"), T("Model.Sync.Ignore"));
            var script = u.Find<TextBox>(T("Model.Sync.Script")).Text!;
            script.ShouldContain("ALTER TABLE [sales].[customers] ADD [city] NVARCHAR(40) NULL;");
            script.ShouldContain("CREATE TABLE [sales].[notes]");
            u.Tap(T("Model.Sync.ApplyToDatabase"));
            await Until(() => sync.IsIdle && sync.Status == Loc.Instance.Format("Model.Sync.DatabaseUpdated", "Shop"), "the script to run: " + sync.Status);
            sync.Groups.SelectMany(g => g.Items).Select(i => i.Label).ShouldBe(["sales.big_orders"],
                string.Join("\n=====\n", sync.Groups.SelectMany(g => g.Items).Select(i => i.Difference.ModelDdl + "\n----\n" + i.Difference.DatabaseDdl)));
            (await ms.ScalarAsync("SELECT CONCAT(COL_LENGTH('sales.customers', 'city'), '/', OBJECT_ID('sales.notes') - OBJECT_ID('sales.notes'), '/', (SELECT name FROM sales.customers))", db))
                .ShouldBe("80/0/Ann");

            // The view only the database has comes into the model.
            u.Tap(T("Model.Sync.AllToModel"));
            u.Tap(T("Model.Sync.ApplyToModel"));
            sales.Views.Single().Name.ShouldBe("big_orders");
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            await ms.DropDatabaseAsync(db);
        }
    }

    [AvaloniaFact]
    [Feature("DSGN-0001", "DSGN-0005", "DSGN-0006", "DSGN-0113", "DSGN-0114", "DSGN-0115")]
    public async Task The_table_designer_changes_live_tables_in_place_or_by_a_rebuild_that_keeps_the_rows()
    {
        var db = await ms.NewDatabaseAsync("mdes", """
            CREATE TABLE dbo.customers (id int NOT NULL PRIMARY KEY, name nvarchar(40) NOT NULL);
            CREATE TABLE dbo.orders (id int IDENTITY(1, 1) NOT NULL PRIMARY KEY, customer_id int NOT NULL, qty int NOT NULL, note nvarchar(20) NULL);
            INSERT dbo.customers VALUES (1, N'Ann'), (2, N'Bob');
            INSERT dbo.orders (customer_id, qty, note) VALUES (1, 5, N'first'), (2, 7, N'second');
            CREATE PARTITION FUNCTION pf_qty (int) AS RANGE RIGHT FOR VALUES (6);
            CREATE PARTITION SCHEME ps_qty AS PARTITION pf_qty ALL TO ([PRIMARY]);
            """);
        try
        {
            using var h = new Harness(s => s.Settings.Current.Modeling.AllowRebuild = true);
            var u = new User(h);
            ms.Add(h, "Shop", db);
            await u.ExpandSource(h, "Shop");
            u.Open("dbo");
            await Row(u, T("Explorer.Tables"));
            u.Open(T("Explorer.Tables"));
            u.ChooseFromMenu(await Row(u, "orders"), T("Explorer.EditObject"));
            var design = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<TableDesignDocumentViewModel>();
            await Until(() => !design.IsWorking && design.Designer.Table.Name == "orders", "the table to load");
            design.StatusIsError.ShouldBeFalse(design.Status);
            design.Script.ShouldBeEmpty();
            u.TryFind<ComboBox>(T("Design.Field.algorithm")).ShouldBeNull("SQL Server has no ALGORITHM or LOCK");
            var table = design.Designer.Table;
            table.Columns.Select(c => c.Name).ShouldBe(["id", "customer_id", "qty", "note"]);

            // In place: a defaulted column, a filtered index with included columns, a foreign key, a check and a trigger.
            AddColumn(u, "placed", "datetime2");
            u.Check($"{T("Model.Flag.NN")} placed");
            design.Risks.ShouldBe([Loc.Instance.Format("Model.Risk.NotNull", "placed")]);
            SetDefault(u, "placed", "SYSUTCDATETIME()");
            design.HasRisks.ShouldBeFalse();
            u.HeaderTab(h, T("Explorer.Indexes"));
            u.Tap(T("Model.AddIndex"));
            u.Field(T("Design.Field.name"), "IX_orders_qty");
            u.Field(T("Explorer.Columns"), "qty");
            u.Field(T("Design.Field.include"), "note");
            u.Field(T("Model.IndexFilter"), "qty > 0");
            u.HeaderTab(h, T("Explorer.ForeignKeys"));
            u.Tap(T("Model.AddForeignKey"));
            u.Field(T("Design.Field.name"), "FK_orders_customers");
            u.Field(T("Explorer.Columns"), "customer_id");
            u.Suggest(T("Properties.References"), "dbo.customers");
            u.Field(T("Model.ReferencedColumns"), "id");
            u.HeaderTab(h, T("Explorer.Checks"));
            u.Tap(T("Model.AddCheck"));
            u.Field(T("Design.Field.name"), "CK_orders_qty");
            u.Field(T("Properties.Expression"), "qty > 0");
            u.HeaderTab(h, T("Explorer.Triggers"));
            u.Tap(T("Model.AddTrigger"));
            u.Field(T("Design.Field.name"), "trg_orders");
            u.Pick(T("Design.Field.event"), "UPDATE");
            u.Field(T("Design.Field.body"), "SET NOCOUNT ON;");
            design.Script.ShouldContain("ALTER TABLE [dbo].[orders] ADD [placed] DATETIME2 NOT NULL DEFAULT (SYSUTCDATETIME());");
            design.Script.ShouldContain("\nGO\n");
            h.Screenshot("mssql-live-table-designer");
            u.Tap(T("Model.ApplyChanges"));
            await Until(() => !design.IsWorking && design.Status.Length > 0, "the change to run");
            design.StatusIsError.ShouldBeFalse(design.Status);
            (await ms.ScalarAsync("""
                SELECT CONCAT(COL_LENGTH('dbo.orders', 'placed'), '|', (SELECT has_filter FROM sys.indexes WHERE name = 'IX_orders_qty'), '|',
                    OBJECT_ID('dbo.FK_orders_customers') - OBJECT_ID('dbo.FK_orders_customers'), OBJECT_ID('dbo.CK_orders_qty') - OBJECT_ID('dbo.CK_orders_qty'),
                    OBJECT_ID('dbo.trg_orders') - OBJECT_ID('dbo.trg_orders'), '|', (SELECT COUNT(*) FROM dbo.orders))
                """, db)).ShouldBe("8|1|000|2");
            design.Script.ShouldBeEmpty("the table read again matches");

            // A change SQL Server cannot make in place: the identity's step, a column moved and a partition scheme.
            u.HeaderTab(h, T("Explorer.Columns"));
            Pick(u, "id"); // the grid shows a few rows: the user looks the column up
            u.Field(T("Design.Field.increment"), "10");
            design.Risks.ShouldBe([Loc.Instance.Format("Model.Risk.Rebuild", "id")]);
            design.Script.ShouldContain("-- orders is rebuilt");
            Pick(u, "note"); // the search also commits the increment
            u.Tap(T("Model.MoveUp"));
            string.Join(",", design.Designer.Table.Columns.Select(c => c.Name)).ShouldBe("id,customer_id,note,qty,placed");
            u.HeaderTab(h, T("Model.Partitioning"));
            u.Find<ComboBox>(T("Design.Field.strategy")).Items.Cast<string>().ShouldBe(["", "RANGE LEFT", "RANGE RIGHT", "SCHEME"]);
            u.Pick(T("Design.Field.strategy"), "SCHEME");
            u.Field(T("Model.PartitionScheme"), "ps_qty");
            u.Field(T("Model.PartitionExpression"), "id");
            u.TryFind<ComboBox>(T("Model.SubMethod")).ShouldBeNull("SQL Server has no subpartitions");
            u.HeaderTab(h, T("DataSource.TabOptions"));
            u.Pick(T("Model.Compression"), "ROW");

            // The option that blocks rebuilds: the change is refused and nothing would run; turned on again, it is kept.
            u.Check(T("Model.AllowRebuild"), false);
            design.Script.ShouldBeEmpty();
            design.Risks[0].ShouldBe(Loc.Instance.Format("Model.Risk.RebuildBlocked", "ON"));
            h.Services.Settings.Current.Modeling.AllowRebuild.ShouldBeFalse();
            h.Screenshot("mssql-live-rebuild-blocked");
            u.Check(T("Model.AllowRebuild"));
            design.Risks[0].ShouldBe(Loc.Instance.Format("Model.Risk.Rebuild", "ON"));

            // Saved as a change script instead of applied, then applied: the rows stay, with their identity values.
            u.Tap(T("Model.SaveScript"));
            await u.Reply(h, Path.Combine(h.Root, "orders-change.sql"));
            File.ReadAllText(Path.Combine(h.Root, "orders-change.sql")).ShouldBe(design.Script);
            design.Status.ShouldBe(Loc.Instance.Format("Model.Exported", Path.Combine(h.Root, "orders-change.sql")));
            var rebuild = design.Script;
            u.Tap(T("Model.ApplyChanges"));
            await Until(() => !design.IsWorking && design.Status.Length > 0 && design.Status != Loc.Instance.Format("Model.Exported", Path.Combine(h.Root, "orders-change.sql")), "the rebuild to run");
            design.StatusIsError.ShouldBeFalse(design.Status + "\n" + rebuild);
            (await ms.ScalarAsync("""
                SELECT CONCAT((SELECT STRING_AGG(CONCAT(id, note, qty), ',') WITHIN GROUP (ORDER BY id) FROM dbo.orders), '|',
                    (SELECT CAST(increment_value AS int) FROM sys.identity_columns WHERE object_id = OBJECT_ID('dbo.orders')), '|',
                    (SELECT name FROM sys.columns WHERE object_id = OBJECT_ID('dbo.orders') AND column_id = 3), '|',
                    (SELECT ds.name FROM sys.indexes i JOIN sys.data_spaces ds ON ds.data_space_id = i.data_space_id WHERE i.object_id = OBJECT_ID('dbo.orders') AND i.index_id <= 1), '|',
                    OBJECT_ID('dbo.trg_orders') - OBJECT_ID('dbo.trg_orders'))
                """, db)).ShouldBe("1first5,2second7|10|note|ps_qty|0");

            // A new table from the tree: system versioned, created after review.
            u.ChooseFromSubmenu(await Row(u, "dbo"), T("Explorer.NewObject"), T("Design.Kind.table"));
            var fresh = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<TableDesignDocumentViewModel>();
            fresh.IsNew.ShouldBeTrue();
            u.HeaderTab(h, T("DataSource.TabOptions"));
            u.Field(T("Design.Field.name"), "prices");
            u.Check(T("Model.SystemVersioned"));
            fresh.Script.ShouldStartWith("CREATE TABLE [dbo].[prices]");
            u.Tap(T("Model.ApplyChanges"));
            await Until(() => !fresh.IsWorking && fresh.Status.Length > 0, "the CREATE to run");
            fresh.StatusIsError.ShouldBeFalse(fresh.Status);
            (await ms.ScalarAsync("SELECT temporal_type FROM sys.tables WHERE name = 'prices'", db)).ShouldBe((byte)2);
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            await ms.DropDatabaseAsync(db);
        }
    }
}
