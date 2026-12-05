using Dude.Sdk.Modeling;
using Dude.Tools.SqlServer;

namespace Dude.Tools.Tests;

/// <summary>A project's table file read into the table designer's model and written back as T-SQL.</summary>
public sealed class SqlTableScriptTests
{
    [Fact]
    [Feature("COLB-0005")]
    public void Table_files_are_read_with_their_constraints_and_indexes_and_written_back()
    {
        var (schema, table) = SqlTableScript.Read("""
            CREATE TABLE sales.Orders
            (
                Id INT IDENTITY (1, 1) NOT NULL CONSTRAINT PK_Orders PRIMARY KEY,
                Code VARCHAR(10) COLLATE Latin1_General_CI_AS NOT NULL UNIQUE,
                CustomerId INT NULL CONSTRAINT FK_Cust REFERENCES dbo.Customers (Id) ON DELETE CASCADE,
                Total DECIMAL(18, 2) NOT NULL DEFAULT ((0)) CHECK (Total >= 0),
                Taxed AS Total * 2 PERSISTED,
                Note NVARCHAR(MAX),
                ParentId INT NULL,
                Region INT NULL,
                CONSTRAINT UQ_Code_Region UNIQUE (Code, Region DESC),
                CONSTRAINT FK_Parent FOREIGN KEY (ParentId) REFERENCES Orders (Id) ON UPDATE SET NULL,
                FOREIGN KEY (Region) REFERENCES dbo.Regions (Id) ON DELETE SET DEFAULT ON UPDATE NO ACTION,
                CONSTRAINT CK_Note CHECK (LEN(Note) > 0)
            );
            GO
            CREATE INDEX IX_Orders_Customer ON sales.Orders (CustomerId);
            GO
            CREATE UNIQUE INDEX UX_Orders_Note ON sales.Orders (ParentId);
            GO
            CREATE UNIQUE INDEX UX_Other ON sales.Other (X);
            """);
        schema.ShouldBe("sales");
        table.Name.ShouldBe("Orders");
        table.Columns.Select(c => $"{c.Name} {c.Type} {c.NotNull} {c.AutoIncrement} {c.Default} {c.Generated} {c.Stored} {c.Collation}").ShouldBe(
        [
            "Id INT True True   False ", "Code VARCHAR(10) True False   False Latin1_General_CI_AS", "CustomerId INT False False   False ",
            "Total DECIMAL(18, 2) True False ((0))  False ", "Taxed  False False  Total * 2 True ", "Note NVARCHAR(MAX) False False   False ",
            "ParentId INT False False   False ", "Region INT False False   False ",
        ]);
        table.Indexes.Select(i => $"{i.Name}:{i.Kind}:{string.Join(",", i.Columns.Select(c => c.Column + (c.Descending ? "-" : string.Empty)))}")
            .ShouldBe(["PK_Orders:Primary:Id", ":Unique:Code", "UQ_Code_Region:Unique:Code,Region-", "IX_Orders_Customer:Index:CustomerId", "UX_Orders_Note:Unique:ParentId"]);
        table.ForeignKeys.Select(f => $"{f.Name}:{f.ReferencedSchema}.{f.ReferencedTable}:{f.OnDelete}:{f.OnUpdate}")
            .ShouldBe(["FK_Cust:dbo.Customers:CASCADE:", "FK_Parent:.Orders::SET NULL", ":dbo.Regions:SET DEFAULT:"]);
        table.Checks.Select(c => $"{c.Name}:{c.Expression}").ShouldBe([":Total >= 0", "CK_Note:LEN(Note) > 0"]);

        var written = SqlTableScript.Write(schema, table);
        written.ShouldContain("[Id] INT IDENTITY (1, 1) NOT NULL");
        written.ShouldContain("[Code] VARCHAR(10) COLLATE Latin1_General_CI_AS NOT NULL");
        written.ShouldContain("[Total] DECIMAL(18, 2) NOT NULL DEFAULT ((0))");
        written.ShouldContain("[Taxed] AS Total * 2 PERSISTED");
        written.ShouldContain("CONSTRAINT [PK_Orders] PRIMARY KEY ([Id])");
        written.ShouldContain("CONSTRAINT [UQ_Code_Region] UNIQUE ([Code], [Region] DESC)");
        written.ShouldContain("CONSTRAINT [FK_Parent] FOREIGN KEY ([ParentId]) REFERENCES [sales].[Orders] ([Id]) ON UPDATE SET NULL");
        written.ShouldContain("FOREIGN KEY ([Region]) REFERENCES [dbo].[Regions] ([Id]) ON DELETE SET DEFAULT");
        written.ShouldContain("CHECK (Total >= 0)");
        written.ShouldContain("CREATE INDEX [IX_Orders_Customer] ON [sales].[Orders] ([CustomerId]);");
        var (_, again) = SqlTableScript.Read(written);
        again.Columns.Count.ShouldBe(8);
        again.Indexes.Count.ShouldBe(5);
        SqlTableScript.Instance.AlterScript("dbo", null, again, new AlterOptions()).ShouldStartWith("CREATE TABLE [dbo].[Orders]");

        var plain = new ModelTable
        {
            Name = "t",
            Columns = [new ModelColumn { Name = "a", Type = "INT" }, new ModelColumn { Name = "b", Generated = "a + 1" }],
            ForeignKeys = [new ModelForeignKey { Columns = ["a"], ReferencedSchema = string.Empty, ReferencedTable = "u", ReferencedColumns = ["id"] }],
        };
        SqlTableScript.Write("dbo", plain).ShouldContain("[b] AS a + 1," + Environment.NewLine);
        SqlTableScript.Write("dbo", plain).ShouldContain("REFERENCES [dbo].[u] ([id])");

        // An edge table's connection constraint is not something the designer shows; unnamed table checks are kept.
        var (_, edge) = SqlTableScript.Read("CREATE TABLE e (w INT, CONSTRAINT ec CONNECTION (a TO b), CHECK (w > 0)) AS EDGE");
        edge.Checks.Single().Name.ShouldBeEmpty();
        edge.ForeignKeys.ShouldBeEmpty();
        SqlTableScript.Read("CREATE TABLE t (a INT)").Schema.ShouldBe("dbo");
        Should.Throw<InvalidDataException>(() => SqlTableScript.Read("CREATE TABLE"));
        Should.Throw<InvalidDataException>(() => SqlTableScript.Read("CREATE VIEW v AS SELECT 1 AS a"));
    }

    [Fact]
    [Feature("COLB-0005")]
    public void The_designer_gets_t_sql_types_and_no_other_script_kinds()
    {
        var sql = SqlTableScript.Instance;
        sql.DataTypes.ShouldContain("NVARCHAR(50)");
        sql.StorageEngines.ShouldBeEmpty();
        sql.TargetVersions.Count.ShouldBe(SqlPlatform.All.Count);
        Should.Throw<NotSupportedException>(() => sql.CreateScript(new DataModel(), new ForwardOptions()));
        Should.Throw<NotSupportedException>(() => sql.ViewScript("dbo", new ModelView()));
        Should.Throw<NotSupportedException>(() => sql.RoutineScript("dbo", new ModelRoutine()));
        Should.Throw<NotSupportedException>(() => sql.DropScript("dbo", "table", "t"));
        Should.Throw<NotSupportedException>(() => sql.SchemaScript(new ModelSchema()));
        Should.Throw<NotSupportedException>(() => sql.ImportScript("x", "dbo"));
        Should.Throw<NotSupportedException>(() => sql.ShowCreateTable("dbo", "t"));
    }
}
