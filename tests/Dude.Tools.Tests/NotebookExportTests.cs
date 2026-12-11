using System.Text.Json.Nodes;
using Dude.Sdk.Dialects;
using Dude.Sql.Scripts;
using Dude.Tools.Export;

namespace Dude.Tools.Tests;

/// <summary>A script as a notebook: code cells for statements, text cells for their comments, raw cells for client commands.</summary>
public class NotebookExportTests
{
    [Fact]
    [Feature("EDIT-0011")]
    public void A_script_becomes_code_text_and_raw_cells()
    {
        var script = "-- Totals\n-- per customer\nSELECT 1;\nGO\nSELECT 2\nFROM t;\nGO\n@set x = 1\n";
        var json = JsonNode.Parse(NotebookExport.FromStatements(ScriptSplitter.Split(script, TSqlDialect.Instance)))!;
        json["nbformat"]!.GetValue<int>().ShouldBe(4);
        json["metadata"]!["kernelspec"]!["language"]!.GetValue<string>().ShouldBe("sql");
        var cells = json["cells"]!.AsArray();
        string Kind(int i) => cells[i]!["cell_type"]!.GetValue<string>();
        string Text(int i) => string.Concat(cells[i]!["source"]!.AsArray().Select(l => l!.GetValue<string>()));
        string.Join(",", cells.Select((_, i) => Kind(i))).ShouldBe("markdown,code,code,raw");
        Text(0).ShouldBe("Totals\nper customer");
        Text(1).ShouldBe("SELECT 1;");
        Text(2).ShouldBe("SELECT 2\nFROM t;");
        cells[2]!["source"]!.AsArray().Count.ShouldBe(2);
        cells[1]!["outputs"]!.AsArray().ShouldBeEmpty();
        Text(3).ShouldBe("@set x = 1");

        // Another kernel language; a comment that is part of the statement's text is not repeated.
        var statement = new ScriptStatement("-- kept\nSELECT 1", 0, 16) { LeadingComment = "kept" };
        var other = JsonNode.Parse(NotebookExport.FromStatements([statement], "KQL"))!;
        other["metadata"]!["kernelspec"]!["display_name"]!.GetValue<string>().ShouldBe("KQL");
        other["cells"]!.AsArray().Count.ShouldBe(1);
        NotebookExport.Source("a\r\nb").Count.ShouldBe(2);
        Should.Throw<ArgumentNullException>(() => NotebookExport.FromStatements(null!));
        Should.Throw<ArgumentNullException>(() => NotebookExport.FromStatements([], null!));
    }
}
