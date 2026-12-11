using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using AvaloniaEdit;
using AvaloniaEdit.Rendering;
using Dude.App.ViewModels;
using Dude.App.Views;
using Dude.Sql.Editing;
using static Dude.App.Tests.ExplorerUserExtensions;
using static Dude.App.Tests.SqlServerEditorUiTests;

namespace Dude.App.Tests;

/// <summary>
/// IntelliSense on SQL Server as a user meets it: parameter info of built-in and own routines, quick info about the
/// names in a query, Complete Word, the metadata cache refreshed after a schema change, syntax errors and unknown
/// objects underlined and listed, highlighted pairs, the IntelliSense options, and a console's own batch separator.
/// </summary>
[Collection(SqlServerUiCollection.Name)]
public sealed class SqlServerInsightUiTests(SqlServerUi ms)
{
    private const RawInputModifiers Ctrl = RawInputModifiers.Control;
    private const RawInputModifiers Alt = RawInputModifiers.Alt;
    private const RawInputModifiers Shift = RawInputModifiers.Shift;

    private const string Schema = """
        CREATE TABLE dbo.orders (id int NOT NULL PRIMARY KEY, customer nvarchar(100) NULL, total decimal(10, 2) NOT NULL)
        GO
        CREATE TABLE dbo.order_lines (order_id int NOT NULL, item nvarchar(40) NOT NULL)
        GO
        CREATE FUNCTION dbo.add_tax (@amount decimal(10, 2), @rate decimal(5, 2)) RETURNS decimal(12, 2) AS BEGIN RETURN @amount * (1 + @rate); END
        GO
        CREATE PROCEDURE dbo.place_order @customer nvarchar(100), @total decimal(10, 2)
        AS INSERT dbo.orders (id, customer, total) SELECT COALESCE(MAX(id), 0) + 1, @customer, @total FROM dbo.orders;
        """;

    private static int Int(object? value) => Convert.ToInt32(value, System.Globalization.CultureInfo.InvariantCulture);

    private static string SignatureShown(QueryConsoleView view) =>
        string.Concat(view.FindControl<SelectableTextBlock>("SignatureText")!.Inlines!.OfType<Run>().Select(r => r.Text));

    private static string? ParameterShown(QueryConsoleView view) =>
        view.FindControl<SelectableTextBlock>("SignatureText")!.Inlines!.OfType<Run>().FirstOrDefault(r => r.FontWeight == FontWeight.Bold)?.Text;

    /// <summary>Where the <paramref name="nth"/> occurrence of a word of the text is shown (its second character), in text view coordinates.</summary>
    private static Point On(AvaloniaEdit.TextEditor editor, string text, string word, int nth = 1)
    {
        var offset = -1;
        for (var i = 0; i < nth; i++)
        {
            offset = text.IndexOf(word, offset + 1, StringComparison.Ordinal);
        }

        var textView = editor.TextArea.TextView;
        textView.EnsureVisualLines();
        var location = editor.Document.GetLocation(offset + 1);
        return textView.GetVisualPosition(new TextViewPosition(location), VisualYPosition.LineMiddle) - textView.ScrollOffset;
    }

    private static async Task<string> HoverOn(User u, Harness h, QueryConsoleViewModel console, string text, string word, int nth = 1)
    {
        var view = h.ViewOf(console);
        var editor = h.EditorOf(console);
        var popup = view.FindControl<Popup>("QuickInfoPopup")!;
        u.Hover(editor.TextArea.TextView, new Point(1, 1));
        await Until(() => !popup.IsOpen, "the quick info to go");
        u.Hover(editor.TextArea.TextView, On(editor, text, word, nth));
        await Until(() => popup.IsOpen, "the quick info of " + word);
        return view.FindControl<SelectableTextBlock>("QuickInfoText")!.Text!;
    }

    private static async Task RefreshIntelliSense(User u, Harness h, QueryConsoleViewModel console)
    {
        var before = console.Output.Count(o => o == T("Console.IntelliSenseRefreshed"));
        u.Click(h.EditorOf(console));
        u.Press(PhysicalKey.R, Ctrl | Shift);
        await Until(() => console.Output.Count(o => o == T("Console.IntelliSenseRefreshed")) > before, "the refreshed IntelliSense cache");
    }

    [AvaloniaFact]
    [Feature("CODE-0020", "EDIT-0001", "CODE-0181", "CODE-0182", "CODE-0185")]
    public async Task Parameter_info_quick_info_and_complete_word_read_the_database_and_the_built_in_functions()
    {
        var db = await ms.NewDatabaseAsync("ins", Schema);
        try
        {
            using var h = new Harness();
            var u = new User(h);
            var console = h.ViewModel.OpenConsole(ms.Add(h, database: db));
            await RefreshIntelliSense(u, h, console);
            var view = h.ViewOf(console);
            var signatures = view.FindControl<Popup>("SignaturePopup")!;

            // Parameter info: ( shows a built-in function's parameters, , moves to the next one, Escape hides them.
            u.Write(h, console, "SELECT DATEADD");
            u.Type("(");
            await Until(() => signatures.IsOpen, "the parameter info");
            SignatureShown(view).ShouldBe("DATEADD(datepart, number, date): type of date");
            ParameterShown(view).ShouldBe("datepart");
            u.Type("day, ");
            ParameterShown(view).ShouldBe("number");
            h.Screenshot("mssql-parameter-info");
            u.Press(PhysicalKey.Escape);
            signatures.IsOpen.ShouldBeFalse();
            u.Press(PhysicalKey.Space, Ctrl | Shift);
            signatures.IsOpen.ShouldBeTrue();
            ParameterShown(view).ShouldBe("number");

            // Overloads one per line; the database's own function and procedure with their parameters.
            u.Write(h, console, "SELECT CONVERT");
            u.Type("(");
            SignatureShown(view).ShouldBe("CONVERT(data_type, expression): data_typeCONVERT(data_type, expression, style): data_type");
            u.Write(h, console, "SELECT dbo.add_tax(10");
            u.Type(",");
            SignatureShown(view).ShouldStartWith("dbo.add_tax(@amount decimal(10");
            ParameterShown(view)!.ShouldStartWith("@rate decimal(5");
            u.Write(h, console, "EXEC dbo.place_order N'Ann'");
            u.Type(",");
            u.Type(" ");
            ParameterShown(view)!.ShouldStartWith("@total decimal(10");
            u.Type("12.50");
            u.Press(PhysicalKey.Escape);
            await Run(u, h, console, console.Text);
            Int(ms.Scalar("SELECT COUNT(*) FROM dbo.orders WHERE customer = N'Ann'", db)).ShouldBe(1);

            // Quick info: a table and its columns, a column through an alias or alone, a variable, a function.
            const string query = "DECLARE @limit decimal(10, 2) = 5;\nSELECT o.customer, total, DATEADD(day, 1, GETDATE()) FROM dbo.orders AS o WHERE o.total > @limit;";
            u.Write(h, console, query);
            var table = await HoverOn(u, h, console, query, "orders");
            table.ShouldStartWith("Table dbo.orders\nid int NOT NULL\ncustomer nvarchar(100) NULL\ntotal decimal(10");
            h.Screenshot("mssql-quick-info");
            (await HoverOn(u, h, console, query, "customer")).ShouldBe("Column dbo.orders.customer\nnvarchar(100) NULL");
            (await HoverOn(u, h, console, query, "total")).ShouldStartWith("Column dbo.orders.total\ndecimal(10");
            (await HoverOn(u, h, console, query, "DATEADD")).ShouldBe("Built-in DATEADD\nDATEADD(datepart, number, date): type of date");
            (await HoverOn(u, h, console, query, "@limit", 2)).ShouldBe("Variable @limit\ndecimal(10, 2)");

            // Quick info at the caret (its shortcut).
            u.ClickAt(h.EditorOf(console).TextArea.TextView, On(h.EditorOf(console), query, "customer"));
            u.Press(PhysicalKey.I, Ctrl | Alt);
            view.FindControl<Popup>("QuickInfoPopup")!.IsOpen.ShouldBeTrue();
            view.FindControl<SelectableTextBlock>("QuickInfoText")!.Text.ShouldBe("Column dbo.orders.customer\nnvarchar(100) NULL");
            u.Press(PhysicalKey.Home);
            u.Press(PhysicalKey.I, Ctrl | Alt);
            view.FindControl<Popup>("QuickInfoPopup")!.IsOpen.ShouldBeFalse("SELECT is no name to tell about");

            // Complete Word: one match goes in at once; several open the list.
            u.Write(h, console, "SELECT * FROM dbo.order_");
            u.Press(PhysicalKey.Space, Ctrl | Alt);
            console.Text.ShouldBe("SELECT * FROM dbo.order_lines");
            u.Write(h, console, "SELECT * FROM dbo.ord");
            u.Press(PhysicalKey.Space, Ctrl | Alt);
            console.Text.ShouldBe("SELECT * FROM dbo.ord");
            u.Type("ers");
            u.Press(PhysicalKey.Enter);
            console.Text.ShouldBe("SELECT * FROM dbo.orders");

            // Refresh IntelliSense cache: a table made outside the console is unknown until the cache is reloaded.
            await ms.SqlAsync("CREATE TABLE dbo.late_arrival (id int)", db);
            u.Write(h, console, "SELECT * FROM dbo.late_arrival;");
            await Until(() => console.Problems.Any(p => p.Message == Dude.App.Localization.Loc.Instance.Format("Inspect.UnknownObject", "dbo.late_arrival")), "the unknown object");
            u.Write(h, console, "SELECT * FROM dbo.late_a");
            u.Press(PhysicalKey.Space, Ctrl | Alt);
            console.Text.ShouldBe("SELECT * FROM dbo.late_a");
            u.Press(PhysicalKey.Escape);
            u.RunFromPalette(T("Console.RefreshIntelliSense"));
            await Until(() => console.Output.Count(o => o == T("Console.IntelliSenseRefreshed")) == 2, "the second refresh");
            u.Click(h.EditorOf(console));
            u.Press(PhysicalKey.End, Ctrl);
            u.Press(PhysicalKey.Space, Ctrl | Alt);
            console.Text.ShouldBe("SELECT * FROM dbo.late_arrival");
            console.Problems.ShouldBeEmpty();
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            await ms.DropDatabaseAsync(db);
        }
    }

    [AvaloniaFact]
    [Feature("CODE-0183", "CODE-0184", "CODE-0186")]
    public async Task Errors_are_underlined_and_listed_pairs_are_highlighted_and_the_intellisense_options_apply()
    {
        var db = await ms.NewDatabaseAsync("err", Schema);
        try
        {
            using var h = new Harness();
            var u = new User(h);
            var console = h.ViewModel.OpenConsole(ms.Add(h, database: db));
            await RefreshIntelliSense(u, h, console);
            var view = h.ViewOf(console);

            // A syntax error and an unknown object: underlined, in the Problems list, counted by the health marker.
            u.Write(h, console, "SELEC name FROM dbo.orders;\nGO\nSELECT * FROM dbo.missing_table;");
            await Until(() => console.Problems.Count == 2, "the two problems");
            console.Problems[0].Kind.ShouldBe(ProblemKind.Syntax);
            console.Problems[0].Line.ShouldBe(1);
            console.Problems[1].Kind.ShouldBe(ProblemKind.Semantic);
            console.Problems[1].Message.ShouldBe(Dude.App.Localization.Loc.Instance.Format("Inspect.UnknownObject", "dbo.missing_table"));
            console.UnderlineErrors.ShouldBeTrue();
            u.Click(h.In<Button>(console, T("Console.HealthMarker")));
            h.Screenshot("mssql-error-list");
            var list = h.In<ListBox>(console, T("Console.Problems"));
            list.ItemCount.ShouldBe(2);
            u.Click(list.GetVisualDescendants().OfType<ListBoxItem>().Last());
            (console.SelectionStart, console.SelectionLength).ShouldBe((console.Text.IndexOf("dbo.missing_table", StringComparison.Ordinal), "dbo.missing_table".Length));

            // Temporary tables, CTEs, system views and what the script creates are known.
            u.Write(h, console, "CREATE TABLE #t (id int);\nSELECT * FROM #t;\nWITH recent AS (SELECT id FROM dbo.orders)\nSELECT * FROM recent JOIN sys.objects ON 1 = 0;\nSELECT TRIM(' ' FROM customer) INTO dbo.copy FROM dbo.orders;\nSELECT * FROM dbo.copy;");
            await Until(() => console.Problems.Count == 0, "no problems");

            // Pairs: BEGIN and its END, CASE and its END, the quotes of a string, brackets.
            const string block = "BEGIN\n    SELECT CASE WHEN 1 = 1 THEN 'yes' END AS answer, (1 + 2);\nEND";
            u.Write(h, console, block);
            u.Press(PhysicalKey.Home, Ctrl);
            console.Pair.ShouldBe(new TextPair(0, 5, block.LastIndexOf("END", StringComparison.Ordinal), 3));
            h.Screenshot("mssql-begin-end-pair");
            u.ClickAt(h.EditorOf(console).TextArea.TextView, On(h.EditorOf(console), block, "CASE"));
            console.Pair.ShouldBe(new TextPair(block.IndexOf("CASE", StringComparison.Ordinal), 4, block.IndexOf("END", StringComparison.Ordinal), 3));
            u.ClickAt(h.EditorOf(console).TextArea.TextView, On(h.EditorOf(console), block, "yes"));
            console.Pair.ShouldBe(new TextPair(block.IndexOf('\'', StringComparison.Ordinal), 1, block.LastIndexOf('\''), 1));
            u.Press(PhysicalKey.End);
            u.Press(PhysicalKey.ArrowLeft);
            console.Pair.ShouldBe(new TextPair(block.IndexOf('(', StringComparison.Ordinal), 1, block.IndexOf(')', StringComparison.Ordinal), 1));

            // The options: completion while typing, lower-case suggestions, no underline, and the size limit.
            u.OpenSettingsPage(T("Settings.Page.Editor"));
            u.Check(T("Settings.CompletionOnTyping"));
            u.Check(T("Settings.UnderlineErrors"), false);
            u.Pick(T("Settings.SuggestionCase"), T("Enum.WordCase.Lower"));
            u.Check(T("Settings.ParameterInfoOnTyping"), false);
            h.Screenshot("mssql-intellisense-options");
            h.ViewModel.Factory.Show(console);
            u.Write(h, console, string.Empty);
            u.Type("S");
            u.Type(" ");
            u.Type("S");
            u.Type("E");
            u.Type("L");
            u.Press(PhysicalKey.Enter);
            console.Text.ShouldBe("S SELECT * FROM table;", "two letters opened the list, which took the \"sel\" template");
            u.Write(h, console, "SELECT * FROM dbo");
            u.Type(".");
            u.Type("o");
            u.Type("r");
            u.Type("ders");
            u.Press(PhysicalKey.Enter);
            console.Text.ShouldBe("SELECT * FROM dbo.orders");
            u.Write(h, console, "SELECT SYSUTCD");
            u.Press(PhysicalKey.Space, Ctrl | Alt);
            console.Text.ShouldBe("SELECT sysutcdatetime(");
            console.UnderlineErrors.ShouldBeFalse();
            u.Write(h, console, "SELECT DATEADD");
            u.Type("(");
            view.FindControl<Popup>("SignaturePopup")!.IsOpen.ShouldBeFalse();
            u.Press(PhysicalKey.Escape);

            u.OpenSettingsPage(T("Settings.Page.Editor"));
            u.SetNumber(T("Settings.IntelliSenseMaxKb"), 1);
            u.Check(T("Settings.CompletionOnTyping"), false);
            h.ViewModel.Factory.Show(console);
            u.Write(h, console, "SELEC name FROM dbo.orders;\n" + new string('-', 1100));
            console.Problems.ShouldBeEmpty();
            u.Write(h, console, "SELEC name FROM dbo.orders;");
            console.Problems.Single().Kind.ShouldBe(ProblemKind.Syntax);
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            await ms.DropDatabaseAsync(db);
        }
    }

    [AvaloniaFact]
    [Feature("EDIT-0001")]
    public async Task A_consoles_own_batch_separator_bounds_completion_and_the_syntax_check()
    {
        using var h = new Harness();
        var u = new User(h);
        var console = h.ViewModel.OpenConsole(ms.Add(h));
        const string script = "DECLARE @alpha int = 1;\nRUN\nDECLARE @also int = 2;\nSELECT @al";

        // With GO as the separator, RUN is a syntax error and both variables are in scope.
        u.Write(h, console, script);
        await Until(() => console.Problems.Any(p => p.Kind == ProblemKind.Syntax), "the syntax error");
        u.Press(PhysicalKey.Space, Ctrl | Alt);
        console.Text.ShouldBe(script);
        u.Press(PhysicalKey.Escape);

        // RUN as the console's batch separator: a batch of its own, and only @also is in scope.
        u.Click(h.In<ToggleButton>(console, T("Console.Options")));
        u.TypeInto(h.In<TextBox>(console, T("Console.BatchSeparator")), "RUN");
        u.Click(h.In<ToggleButton>(console, T("Console.Options")));
        u.Click(h.EditorOf(console));
        u.Press(PhysicalKey.End, Ctrl);
        u.Press(PhysicalKey.Space, Ctrl | Alt);
        console.Text.ShouldBe(script + "so");
        console.Problems.ShouldNotContain(p => p.Kind == ProblemKind.Syntax);
        await Run(u, h, console, console.Text);
        Int(console.Results[^1].Rows[0][0]).ShouldBe(2);
        await h.Services.Connections.DisconnectAllAsync();
    }
}
