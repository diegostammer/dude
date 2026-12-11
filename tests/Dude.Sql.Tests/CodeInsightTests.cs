using Dude.Sdk.Dialects;
using Dude.Sdk.Metadata;
using Dude.Sql.Completion;
using Dude.Sql.Editing;

namespace Dude.Sql.Tests;

public class CodeInsightTests
{
    private static readonly SqlDialect T = TSqlDialects.Any;

    private static DbObject Shop()
    {
        var database = new DbObject(ObjectKind.Database, "shop");
        var dbo = database.Add(new DbObject(ObjectKind.Schema, "dbo"));
        var orders = dbo.Add(new DbObject(ObjectKind.Table, "orders"));
        orders.Add(new DbObject(ObjectKind.Column, "id") { Column = new ColumnDetails("int", false, 1) });
        orders.Add(new DbObject(ObjectKind.Column, "customer") { Column = new ColumnDetails("nvarchar(100)", true, 2) });
        orders.Add(new DbObject(ObjectKind.Column, "note"));
        var view = dbo.Add(new DbObject(ObjectKind.View, "recent"));
        view.Add(new DbObject(ObjectKind.Column, "id") { Column = new ColumnDetails("int", false, 1) });
        dbo.Add(new DbObject(ObjectKind.Function, "add_tax") { Routine = new RoutineDetails("@amount decimal(10, 2), @rate decimal(5, 2)", "decimal(12, 2)") });
        dbo.Add(new DbObject(ObjectKind.Procedure, "place_order") { Routine = new RoutineDetails("@customer nvarchar(100), @total money", null) });
        dbo.Add(new DbObject(ObjectKind.Procedure, "no_args"));
        var sales = database.Add(new DbObject(ObjectKind.Schema, "sales"));
        sales.Add(new DbObject(ObjectKind.Table, "orders")).Add(new DbObject(ObjectKind.Column, "region") { Column = new ColumnDetails("char(2)", true, 1) });
        sales.Add(new DbObject(ObjectKind.Table, "regions"));
        return database;
    }

    private static SignatureHelp? At(string textWithCaret, DbObject? database = null, SqlDialect? dialect = null)
    {
        var caret = textWithCaret.IndexOf('|', StringComparison.Ordinal);
        return CodeInsight.SignatureAt(textWithCaret.Remove(caret, 1), caret, dialect ?? T, database);
    }

    [Fact]
    [Feature("CODE-0020")]
    public void Parameter_info_follows_the_call_at_the_caret()
    {
        var help = At("SELECT DATEADD(|")!;
        help.Signatures.Single().Text.ShouldBe("DATEADD(datepart, number, date): type of date");
        help.Parameter.ShouldBe(0);
        At("SELECT DATEADD(day, |")!.Parameter.ShouldBe(1);
        At("SELECT DATEADD(day, LEN(x), |)")!.Parameter.ShouldBe(2);
        At("SELECT LEN(DATEADD(day, 1, x), |")!.Signatures[0].Name.ShouldBe("LEN");
        At("SELECT CONVERT(|")!.Signatures.Count.ShouldBe(2);
        At("SELECT x FROM t WHERE a IN (|").ShouldBeNull();
        At("SELECT (|").ShouldBeNull();
        At("SELECT nothing_known(|").ShouldBeNull();
        At("SELECT 1; SELECT x|").ShouldBeNull();
        At("SELECT 1 (|").ShouldBeNull();
        At("SELECT other.LEN(|").ShouldBeNull();
        At("SELECT (x).LEN(|")!.Signatures[0].Name.ShouldBe("LEN");
        At("SELECT sys.LEN(|")!.Signatures.ShouldNotBeEmpty();
        At("SELECT dbo.LEN(|")!.Signatures.ShouldNotBeEmpty();
        At("SELECT LEN(|", dialect: PostgresLike()).ShouldBeNull();
        CodeInsight.SignatureAt("SELECT LEN(", 99, T, null)!.Signatures.ShouldNotBeEmpty();
        Should.Throw<ArgumentNullException>(() => CodeInsight.SignatureAt(null!, 0, T, null));
        Should.Throw<ArgumentNullException>(() => CodeInsight.SignatureAt(string.Empty, 0, null!, null));
    }

    private static SqlDialect PostgresLike() => new() { Name = "Other" };

    [Fact]
    [Feature("CODE-0020")]
    public void Parameter_info_of_the_databases_own_routines_and_exec_arguments()
    {
        var shop = Shop();
        var tax = At("SELECT dbo.add_tax(1, |", shop)!;
        tax.Signatures.Single().Text.ShouldBe("dbo.add_tax(@amount decimal(10, 2), @rate decimal(5, 2)): decimal(12, 2)");
        tax.Parameter.ShouldBe(1);
        At("SELECT [add_tax](|", shop)!.Signatures.Single().Name.ShouldBe("dbo.add_tax");
        At("SELECT sales.add_tax(|", shop).ShouldBeNull();
        At("EXEC dbo.place_order N'a', |", shop)!.Parameter.ShouldBe(1);
        At("EXECUTE @rc = place_order |", shop)!.Signatures.Single().Parameters.ShouldBe(["@customer nvarchar(100)", "@total money"]);
        At("EXEC no_args |", shop)!.Signatures.Single().Text.ShouldBe("dbo.no_args()");
        At("EXEC place_ord|", shop).ShouldBeNull();
        At("EXEC |", shop).ShouldBeNull();
        At("EXEC sp_who |")!.Signatures.Single().Name.ShouldBe("sp_who");
        At("EXEC unknown_proc |", shop).ShouldBeNull();
        At("SELECT 1 |", shop).ShouldBeNull();
        At("EXEC @rc|", shop).ShouldBeNull();
        At("EXEC @rc = |", shop).ShouldBeNull();

        // The objects searched may be a lone routine, with no parent to match a qualified name.
        var lone = new DbObject(ObjectKind.Function, "add_tax");
        At("SELECT sales.add_tax(|", lone).ShouldBeNull();
        At("SELECT add_tax(|", lone)!.Signatures.Single().Name.ShouldBe("add_tax");
    }

    [Fact]
    [Feature("CODE-0020")]
    public void Built_in_signatures_parse_with_and_without_parentheses()
    {
        TSqlSignatures.Of("current_timestamp").Single().ShouldBe("CURRENT_TIMESTAMP datetime");
        CodeInsight.Parse("CURRENT_TIMESTAMP datetime").Text.ShouldBe("CURRENT_TIMESTAMP: datetime");
        CodeInsight.Parse("GETDATE() datetime").Parameters.ShouldBeEmpty();
        new SignatureInfo("f", ["a"], null).Text.ShouldBe("f(a)");
        CodeInsight.Split("a decimal(10, 2), b").ShouldBe(["a decimal(10, 2)", "b"]);
        CodeInsight.Split("  ").ShouldBeEmpty();
        TSqlSignatures.Of("LE").ShouldBeEmpty();
        Should.Throw<ArgumentNullException>(() => TSqlSignatures.Of(null!));
    }

    private static string? Info(string text, string word, int nth = 1, DbObject? database = null, string? schema = null)
    {
        var offset = -1;
        for (var i = 0; i < nth; i++)
        {
            offset = text.IndexOf(word, offset + 1, StringComparison.Ordinal);
        }

        return CodeInsight.QuickInfoAt(text, offset + 1, T, database ?? Shop(), schema) is { } info ? $"{info.Kind} {info.Name}|{info.Detail}" : null;
    }

    [Fact]
    [Feature("CODE-0181")]
    public void Quick_info_tells_what_a_name_is()
    {
        const string query = "DECLARE @limit AS decimal(10, 2), @n int, @s varchar(max), @t varchar(;\nSELECT o.customer, id, o.note, @@ROWCOUNT, @limit, @unknown FROM dbo.orders AS o JOIN recent r ON r.id = o.id WHERE @n = 1;";
        Info(query, "orders").ShouldBe("Table dbo.orders|id int NOT NULL\ncustomer nvarchar(100) NULL\nnote");
        Info(query, "recent").ShouldBe("View dbo.recent|id int NOT NULL");
        Info(query, "customer").ShouldBe("Column dbo.orders.customer|nvarchar(100) NULL");
        Info(query, "note").ShouldBe("Column dbo.orders.note|");
        Info(query, "id").ShouldBe("Column dbo.orders.id|int NOT NULL");
        Info(query, "@limit", 2).ShouldBe("Variable @limit|decimal(10, 2)");
        Info(query, "@s").ShouldBe("Variable @s|varchar(max)");
        Info(query, "@t").ShouldBe("Variable @t|varchar");
        Info(query, "@@ROWCOUNT").ShouldBe("BuiltIn @@ROWCOUNT|");
        Info(query, "@unknown").ShouldBeNull();
        Info(query, "SELECT").ShouldBeNull();
        Info(query, ";").ShouldBeNull();
        Info(query, "1;").ShouldBeNull();
        Info("SELECT x FROM t WHERE @a IS NULL OR @a AND @a FROM", "@a").ShouldBeNull();
        Info("SELECT @a", "@a").ShouldBeNull();
        Info("SELECT orders.customer FROM sales.orders", "customer").ShouldBeNull();
        Info("SELECT sales.orders.region FROM sales.orders", "region").ShouldBe("Column sales.orders.region|char(2) NULL");
        Info("SELECT region FROM sales.orders, sales.regions", "region").ShouldBe("Column sales.orders.region|char(2) NULL");
        Info("SELECT * FROM orders", "orders", schema: "sales").ShouldBe("Table sales.orders|region char(2) NULL");
        Info("SELECT * FROM regions", "regions").ShouldBe("Table sales.regions|");
        Info("SELECT x.y FROM orders", "y").ShouldBeNull();
        Info("SELECT * FROM (SELECT 1) AS dd", "dd").ShouldBeNull();
        Info("SELECT 1 FROM dbo.orders; SELECT note; SELECT 2", "note").ShouldBeNull();
        Info("UPDATE o SET note = 1 FROM dbo.orders o INTO [o2]", "note").ShouldBe("Column dbo.orders.note|");
        Info("SELECT dbo.add_tax(1, 2)", "add_tax").ShouldBe("Routine dbo.add_tax|dbo.add_tax(@amount decimal(10, 2), @rate decimal(5, 2)): decimal(12, 2)");
        Info("SELECT LEN(x)", "LEN").ShouldBe("BuiltIn LEN|LEN(string_expression): bigint or int");
        Info("EXEC place_order", "place_order").ShouldBe("Routine dbo.place_order|dbo.place_order(@customer nvarchar(100), @total money)");
        Info("EXECUTE sp_who", "sp_who").ShouldBe("BuiltIn sp_who|sp_who(loginame): result set");
        Info("SELECT nothing(1)", "nothing").ShouldBeNull();
        Info("orders", "orders").ShouldBe("Table dbo.orders|id int NOT NULL\ncustomer nvarchar(100) NULL\nnote");
        Info("SELECT 1\nGO\nSELECT 2", "GO").ShouldBeNull();
        Info("SELECT recent.id", "id").ShouldBe("Column dbo.recent.id|int NOT NULL");
        Info("SELECT x FROM unknown_table u, dbo.orders", "x").ShouldBeNull();
        CodeInsight.QuickInfoAt("SELECT * FROM orders", 15, T, null).ShouldBeNull();
        CodeInsight.QuickInfoAt("DECLARE @x int", 9, T, null)!.Detail.ShouldBe("int");
        var loose = new DbObject(ObjectKind.Database, "x");
        loose.Add(new DbObject(ObjectKind.Table, "t")).Add(new DbObject(ObjectKind.Column, "c"));
        CodeInsight.QuickInfoAt("SELECT c FROM t", 7, T, loose)!.Name.ShouldBe("t.c");
        loose.Add(new DbObject(ObjectKind.Function, "f"));
        var alone = new DbObject(ObjectKind.Table, "t");
        alone.Add(new DbObject(ObjectKind.Column, "c"));
        CodeInsight.QuickInfoAt("SELECT * FROM t", 14, T, alone, "sales")!.Name.ShouldBe("t", "a table given on its own, outside any schema");
        CodeInsight.QuickInfoAt("SELECT * FROM s.t", 16, T, alone).ShouldBeNull("it is in no schema s");
        CodeInsight.SignatureAt("SELECT f(", 9, T, loose)!.Signatures.Single().Text.ShouldBe("f()");
        Should.Throw<ArgumentNullException>(() => CodeInsight.QuickInfoAt(null!, 0, T, null));
        Should.Throw<ArgumentNullException>(() => CodeInsight.QuickInfoAt(string.Empty, 0, null!, null));
    }

    private static TextPair? Pair(string text, string at, int nth = 1, int shift = 0)
    {
        var offset = -1;
        for (var i = 0; i < nth; i++)
        {
            offset = text.IndexOf(at, offset + 1, StringComparison.Ordinal);
        }

        return CodeInsight.PairAt(text, offset + shift, T);
    }

    [Fact]
    [Feature("CODE-0183")]
    public void Brackets_quotes_and_begin_end_pairs_match()
    {
        const string text = "BEGIN TRY\n  BEGIN\n    SELECT CASE WHEN 1 = 1 THEN N'yes' END, [a b], (1);\n    BEGIN TRAN; END CONVERSATION @h;\n  END\nEND TRY\nBEGIN CATCH END CATCH";
        Pair(text, "BEGIN TRY").ShouldBe(new TextPair(0, 5, text.IndexOf("END TRY", StringComparison.Ordinal), 3));
        Pair(text, "END TRY", shift: 3).ShouldBe(new TextPair(0, 5, text.IndexOf("END TRY", StringComparison.Ordinal), 3));
        Pair(text, "BEGIN", 2).ShouldBe(new TextPair(text.IndexOf("BEGIN\n", 3, StringComparison.Ordinal), 5, text.IndexOf("  END\nEND", StringComparison.Ordinal) + 2, 3));
        Pair(text, "CASE").ShouldBe(new TextPair(text.IndexOf("CASE", StringComparison.Ordinal), 4, text.IndexOf("END,", StringComparison.Ordinal), 3));
        Pair(text, "'yes'", shift: 2).ShouldBe(new TextPair(text.IndexOf('\'', StringComparison.Ordinal), 1, text.IndexOf("' END", StringComparison.Ordinal), 1));
        Pair(text, "[a b]", shift: 1).ShouldBe(new TextPair(text.IndexOf('[', StringComparison.Ordinal), 1, text.IndexOf(']', StringComparison.Ordinal), 1));
        Pair(text, "(1)").ShouldBe(new TextPair(text.IndexOf("(1)", StringComparison.Ordinal), 1, text.IndexOf("(1)", StringComparison.Ordinal) + 2, 1));
        Pair(text, "BEGIN TRAN").ShouldBeNull();
        Pair(text, "SELECT").ShouldBeNull();
        Pair(text, "CATCH END", shift: -6).ShouldBe(new TextPair(text.LastIndexOf("BEGIN", StringComparison.Ordinal), 5, text.LastIndexOf("END", StringComparison.Ordinal), 3));
        Pair("   ", "  ").ShouldBeNull();
        Pair("SELECT 'open", "'o", shift: 1).ShouldBeNull();
        Pair("BEGIN SELECT 1", "BEGIN").ShouldBeNull();
        Pair("BEGIN; END", "BEGIN").ShouldBe(new TextPair(0, 5, 7, 3));
        Pair("SELECT 1 END", "END").ShouldBeNull();
        Pair("SELECT 12 + x", "12", shift: 1).ShouldBeNull("numbers and operators pair with nothing");
        Pair("SELECT 12 + x", "+").ShouldBeNull();
        Should.Throw<ArgumentNullException>(() => CodeInsight.PairAt(null!, 0, T));
        Should.Throw<ArgumentNullException>(() => CodeInsight.PairAt(string.Empty, 0, null!));
    }

    [Fact]
    [Feature("EXPL-0011")]
    public void The_name_at_the_caret_is_found_on_it_or_just_after_it_with_its_qualifiers()
    {
        const string sql = "SELECT * FROM [dbo].orders o; EXEC p";
        CodeInsight.NameAt(sql, sql.IndexOf("orders", StringComparison.Ordinal) + 6, T).ShouldBe(["dbo", "orders"]);
        CodeInsight.NameAt(sql, sql.IndexOf("orders", StringComparison.Ordinal) + 2, T).ShouldBe(["dbo", "orders"]);
        CodeInsight.NameAt(sql, sql.IndexOf("[dbo]", StringComparison.Ordinal) + 1, T).ShouldBe(["dbo"]);
        CodeInsight.NameAt(sql, sql.Length, T).ShouldBe(["p"]);
        CodeInsight.NameAt(sql, 1, T).ShouldBeNull("a keyword is no name");
        CodeInsight.NameAt(string.Empty, 0, T).ShouldBeNull();
        Should.Throw<ArgumentNullException>(() => CodeInsight.NameAt(null!, 0, T));
        Should.Throw<ArgumentNullException>(() => CodeInsight.NameAt(sql, 0, null!));
    }
}
