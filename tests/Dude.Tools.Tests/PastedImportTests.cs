using Dude.Sdk.Editing;
using Dude.Tools.Import;

namespace Dude.Tools.Tests;

/// <summary>Markdown tables and clipboard text read for import; created tables with NOT NULL columns and a primary key.</summary>
public class PastedImportTests
{
    [Fact]
    [Feature("IOEX-0001")]
    public void Markdown_tables_are_read_with_their_header_and_escaped_pipes()
    {
        var data = TabularReaders.ReadMarkdown("| a | b \\| c |  |\r\n|---|:---:|--|\n| 1 | x \\| y |\n\n|2|z|w|extra|\nno pipes\n");
        data.Columns.ShouldBe(["a", "b | c", "column3"]);
        data.Rows.Count.ShouldBe(3);
        data.Rows[0].ShouldBe(["1", "x | y", null]);
        data.Rows[1].ShouldBe(["2", "z", "w"]);
        data.Rows[2].ShouldBe(["no pipes", null, null]);
        TabularReaders.ReadMarkdown("a|b\\|").Columns.ShouldBe(["a", "b|"]);
        TabularReaders.ReadMarkdown(" \n").Columns.ShouldBeEmpty();
        TabularReaders.ReadMarkdown("|a|\n|-|x|").Rows.ShouldHaveSingleItem().ShouldBe(["-"]);
        TabularReaders.ReadMarkdown("|a|b|\n| |-|").Rows.ShouldHaveSingleItem().ShouldBe([null, "-"], "an empty cell is not a rule");
        Should.Throw<ArgumentNullException>(() => TabularReaders.ReadMarkdown(null!));
    }

    [Fact]
    [Feature("IOEX-0001")]
    public void Pasted_text_is_read_as_what_it_looks_like()
    {
        TabularReaders.ReadPasted("[{\"a\": 1}]").Columns.ShouldBe(["a"]);
        TabularReaders.ReadPasted("  {\"a\": 1}\n{\"b\": 2}").Columns.ShouldBe(["a", "b"]);
        TabularReaders.ReadPasted("| a |\n|---|\n| 1 |").Rows.ShouldHaveSingleItem().ShouldBe(["1"]);
        var cells = TabularReaders.ReadPasted("a\tb\n1\t2\n");
        cells.Columns.ShouldBe(["a", "b"]);
        TabularReaders.ReadPasted("1,2\n3,4", header: false).Rows.Count.ShouldBe(2);
        Should.Throw<ArgumentNullException>(() => TabularReaders.ReadPasted(null!));
    }

    [Fact]
    [Feature("IOEX-0002", "IOEX-0084")]
    public void Created_tables_take_the_nullability_and_key_the_user_chose()
    {
        var sql = TypeInference.CreateTable(new TableRef("dbo", "t"), ["id", "name", "note"], ["int", "nvarchar(10)", "text"], Dude.Sdk.Dialects.TSqlDialect.Instance, [true, false], ["id"]);
        sql.ShouldBe("CREATE TABLE dbo.t (\n    id int NOT NULL,\n    name nvarchar(10),\n    note text,\n    PRIMARY KEY (id)\n)");
        TypeInference.CreateTable(new TableRef(null, "t"), ["a"], ["int"], Dude.Sdk.Dialects.TSqlDialect.Instance, null, []).ShouldBe("CREATE TABLE t (\n    a int\n)");

        var nulls = TypeInference.HasNulls(new TabularData(["a", "b", "c", "d"], [["1", null, "", "x"], ["2", "y"]]));
        nulls.ShouldBe([false, true, true, true]);
        TypeInference.HasNulls(new TabularData(["a"], [])).ShouldBe([true]);
        TypeInference.HasNulls(new TabularData(["a"], [["1"], [null]]), sample: 1).ShouldBe([false]);
        Should.Throw<ArgumentNullException>(() => TypeInference.HasNulls(null!));
    }

    [Fact]
    [Feature("IOEX-0084")]
    public void Without_a_key_list_no_primary_key_is_added()
    {
        TypeInference.CreateTable(new TableRef(null, "t"), ["id"], ["int"], Dude.Sdk.Dialects.TSqlDialect.Instance, [true])
            .ShouldBe("CREATE TABLE t (\n    id int NOT NULL\n)");
    }
}
