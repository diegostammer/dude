using Dude.App.ViewModels;
using Dude.Drivers.SqlServer;
using Dude.Sdk.Modeling;

namespace Dude.App.Tests;

/// <summary>The SQL Server leftovers of M4 the user-level tests reach only in part: names and rows of a duplicated table.</summary>
public sealed class SqlServerRestUnitTests
{
    [Fact]
    [Feature("EXPL-0162")]
    public void A_duplicated_table_renames_long_and_unnamed_constraints_and_keeps_other_schemas_references()
    {
        var old = new string('t', 100);
        var table = new ModelTable
        {
            Name = old,
            Columns = [new ModelColumn { Name = "id", Type = "INT" }, new ModelColumn { Name = "v", Type = "timestamp" }],
            Indexes = [new ModelIndex { Kind = IndexKind.Primary, Columns = [new ModelIndexColumn { Column = "id" }] }],
            Checks = [new ModelCheck { Expression = "id > 0" }, new ModelCheck { Name = "positive_" + new string('x', 100), Expression = "id < 9" }],
            ForeignKeys = [new ModelForeignKey { Name = "self", Columns = ["id"], ReferencedSchema = "other", ReferencedTable = old, ReferencedColumns = ["id"] }],
        };

        var sql = ObjectSql.SqlServerDuplicate(SqlServerModelSql.Instance, table, "dbo", "copy", withRows: true, SqlServerDialect.Instance);

        sql.ShouldContain("CHECK (id > 0)");
        sql.ShouldContain("[copy_positive_" + new string('x', 100) + "]");
        sql.ShouldContain("REFERENCES [other].[" + old + "]");
        sql.ShouldContain("INSERT INTO [dbo].[copy] ([id]) SELECT [id] FROM [dbo].[" + old + "];");
        sql.ShouldNotContain("IDENTITY_INSERT");

        var longer = ObjectSql.SqlServerDuplicate(SqlServerModelSql.Instance, table, "dbo", new string('n', 120), withRows: false, SqlServerDialect.Instance);
        longer.ShouldContain("[" + new string('n', 120) + "_positiv]");
    }

    [Fact]
    [Feature("UIUX-0116")]
    public void A_query_shortcut_takes_a_dotted_name_as_a_string_and_anything_else_as_it_is()
    {
        QueryConsoleViewModel.ShortcutSql("EXEC sp_help;", "  dbo.[my_table]", SqlServerDialect.Instance).ShouldBe("EXEC sp_help N'dbo.[my_table]'");
        QueryConsoleViewModel.ShortcutSql("EXEC sp_help", "dbo.my table", SqlServerDialect.Instance).ShouldBe("EXEC sp_help dbo.my table");
        QueryConsoleViewModel.ShortcutSql("EXEC sp_who", "52", SqlServerDialect.Instance).ShouldBe("EXEC sp_who 52");
        QueryConsoleViewModel.ShortcutSql("EXEC sp_who", " ", SqlServerDialect.Instance).ShouldBe("EXEC sp_who");
    }
}
