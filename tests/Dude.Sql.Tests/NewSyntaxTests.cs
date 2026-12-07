using Dude.Sdk.Metadata;
using Dude.Sql.Analysis;
using Dude.Sql.Completion;
using Dude.Sql.Formatting;
using Dude.Sql.Lexing;

namespace Dude.Sql.Tests;

public class NewSyntaxTests
{
    private static CompletionResult Complete(string textWithCaret)
    {
        var caret = textWithCaret.IndexOf('|', StringComparison.Ordinal);
        return new CompletionEngine(Dialects.Pg).Complete(textWithCaret.Remove(caret, 1), caret, null);
    }

    [Fact]
    [Feature("CODE-0129")]
    public void PostgreSQL_19_on_conflict_do_select_and_wait_for_lsn_are_recognized()
    {
        Complete("INSERT INTO t VALUES (1) ON CONFLICT (id) DO |").Items.Select(i => i.Label).ShouldBe(["NOTHING", "SELECT", "UPDATE SET"], ignoreOrder: true);
        Complete("WAIT FOR |").Items.Select(i => i.Label).ShouldBe(["LSN"]);
        Complete("WA|").Items.ShouldContain(i => i.Label == "WAIT FOR LSN");
        SqlLexer.Significant("WAIT FOR LSN '0/306EE20'", Dialects.Pg).Take(3).ShouldAllBe(t => t.Kind == TokenKind.Keyword);
        SqlFormatter.Format("insert into t (id) values (1) on conflict (id) do select returning *", Dialects.Pg)
            .ShouldBe("INSERT INTO t (id)\nVALUES (1)\nON CONFLICT (id) DO SELECT\nRETURNING *\n");
        StatementAnalyzer.Analyze("INSERT INTO t VALUES (1) ON CONFLICT DO SELECT RETURNING *", Dialects.Pg).Kind.ShouldBe(StatementKind.DataChange);
    }

    [Fact]
    [Feature("CODE-0120")]
    public void Selecting_from_a_procedure_is_flagged_with_a_call_instead()
    {
        var database = new DbObject(ObjectKind.Database, "shop");
        var sales = database.Add(new DbObject(ObjectKind.Schema, "sales"));
        sales.Add(new DbObject(ObjectKind.Procedure, "tidy"));
        sales.Add(new DbObject(ObjectKind.Function, "total"));
        var script = "SELECT 1;\nSELECT sales.tidy(1, (2));\nselect * from Tidy();\nSELECT total(1);\nSELECT other.tidy();\nSELECT tidy(;\nSELECT tidy";
        var found = SqlInspections.Inspect(script, Dialects.Pg, database);
        found.Select(f => (f.Id, f.Subject, f.Fix)).ShouldBe(
        [
            (SqlInspections.SelectProcedure, "tidy", "CALL sales.tidy(1, (2))"),
            (SqlInspections.SelectProcedure, "tidy", "CALL Tidy()"),
        ]);
        script.Substring(found[0].Start, found[0].Length).ShouldBe("SELECT sales.tidy(1, (2))");
        SqlInspections.Inspect(script, Dialects.Pg, null).ShouldBeEmpty();
        SqlInspections.Inspect("SELECT a + b;\nSELECT * FROM t;\nSELECT *, tidy();\nSELECT tidy(1", Dialects.Pg, database).ShouldBeEmpty();
        SqlInspections.Inspect("\\connect x\nSELECT tidy();", Dialects.Pg, database).ShouldHaveSingleItem();
        database.Add(new DbObject(ObjectKind.Procedure, "loose")); // a procedure outside any schema
        SqlInspections.Inspect("SELECT sales.loose();", Dialects.Pg, database).ShouldBeEmpty("it is not in that schema");
        Should.Throw<ArgumentNullException>(() => SqlInspections.Inspect(null!, Dialects.Pg, database));
        Should.Throw<ArgumentNullException>(() => SqlInspections.Inspect("x", null!, database));
    }
}
