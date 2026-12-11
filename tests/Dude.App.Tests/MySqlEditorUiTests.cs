using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Dude.App.ViewModels;
using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// The SQL editor's M3 features on MySQL and MariaDB, as a user drives them: inspections, error markers, help, snippets,
/// the statement chooser and the run progress. Servers come from <see cref="MySqlConsoleServers"/> (one at a time).
/// </summary>
[Collection(MySqlConsoleCollection.Name)]
public class MySqlEditorUiTests(MySqlConsoleServers servers)
{
    private const RawInputModifiers Ctrl = RawInputModifiers.Control;

    private static string Loc(string key, params object[] args) => Dude.App.Localization.Loc.Instance.Format(key, args);

    /// <summary>A console on <paramref name="image"/> that has run once, so that its dialect follows the server.</summary>
    private async Task<(Harness H, User U, QueryConsoleViewModel Console)> ConsoleAsync(string image, string name)
    {
        await servers.StartAsync(image);
        var h = new Harness();
        var u = new User(h);
        var source = servers.Add(h, name);
        await u.ExpandSource(h, name);
        var console = h.ViewModel.OpenConsole(source);
        u.Write(h, console, "SELECT 1");
        u.Press(PhysicalKey.Enter, Ctrl);
        await Until(() => !console.IsRunning && console.Results.Count == 1, "the first run");
        return (h, u, console);
    }

    [AvaloniaFact]
    [Feature("CODE-0121")]
    public Task Mysql_inspections_flag_load_paths_old_syntax_and_function_spacing() => InspectionsAsync(MySqlConsoleServers.MySqlImage, "My shop");

    [AvaloniaFact]
    [Feature("CODE-0121")]
    public Task Mariadb_inspections_flag_load_paths_and_function_spacing() => InspectionsAsync(MySqlConsoleServers.MariaDbImage, "Maria shop");

    private async Task InspectionsAsync(string image, string name)
    {
        var (h, u, console) = await ConsoleAsync(image, name);
        using var _ = h;
        var mariaDb = console.Dialect.Product == "MariaDB";
        var old = !mariaDb && console.Dialect.ServerVersion!.Major < 8;

        u.Write(h, console, "LOAD DATA INFILE 'C:\\temp\\orders.csv' INTO TABLE orders;\nSELECT COUNT (*) FROM orders;\nWITH t AS (SELECT 1 AS a) SELECT a FROM t;");
        u.RunFromPalette(T("Cmd.InspectScript"));
        await Until(() => h.ViewModel.Toasts.Any(t => t.Message == Loc("Inspect.FunctionSpace", "COUNT")), "the spacing warning");
        h.ViewModel.Toasts.ShouldContain(t => t.Message == Loc("Inspect.LoadBackslash", "'C:\\temp\\orders.csv'"));
        (h.Services.Notifications.History.Any(n => n.Message == Loc("Inspect.MySql8", "WITH", console.Dialect.ServerVersion!))).ShouldBe(old, "CTEs only before MySQL 8.0");
        h.Screenshot(mariaDb ? "mariadb-inspections" : "mysql-inspections");

        // The fixes change the script in place.
        u.Click(u.Find<Button>(T("Inspect.RemoveSpace")));
        console.Text.ShouldContain("SELECT COUNT(*) FROM orders;");
        u.DismissToasts();
        u.RunFromPalette(T("Cmd.InspectScript"));
        await Until(() => u.TryFind<Button>(T("Inspect.UseSlashes")) is not null, "the path warning again");
        u.Click(u.Find<Button>(T("Inspect.UseSlashes")));
        console.Text.ShouldStartWith("LOAD DATA INFILE 'C:/temp/orders.csv'");
        u.DismissToasts();

        // A relative path without LOCAL is read on the server; with LOCAL it is fine. IGNORE_SPACE allows the space.
        u.Write(h, console, "SET SESSION sql_mode = CONCAT(@@sql_mode, ',IGNORE_SPACE')");
        u.Press(PhysicalKey.Enter, Ctrl);
        await Until(() => !console.IsRunning && console.Dialect.Modes.Contains("IGNORE_SPACE"), "the new sql_mode");
        u.Write(h, console, "LOAD DATA INFILE 'orders.csv' INTO TABLE orders;\nLOAD DATA LOCAL INFILE 'more.csv' INTO TABLE orders;\nSELECT COUNT (*) FROM orders;");
        u.RunFromPalette(T("Cmd.InspectScript"));
        await Until(() => h.ViewModel.Toasts.Any(t => t.Message == Loc("Inspect.LoadRelative", "'orders.csv'")), "the relative path warning");
        h.Services.Notifications.History.ShouldNotContain(n => n.Message == Loc("Inspect.LoadRelative", "'more.csv'"));
        h.Services.Notifications.History.Count(n => n.Message == Loc("Inspect.FunctionSpace", "COUNT")).ShouldBe(1, "fixed, then allowed by IGNORE_SPACE");
        u.DismissToasts();
        await h.Services.Connections.DisconnectAllAsync();
    }

    [AvaloniaFact]
    [Feature("CODE-0137")]
    public Task Mysql_errors_are_marked_in_the_gutter_and_listed_with_inspections_and_spelling() => ProblemsAsync(MySqlConsoleServers.MySqlImage, "My shop");

    [AvaloniaFact]
    [Feature("CODE-0137")]
    public Task Mariadb_errors_are_marked_in_the_gutter_and_listed_with_inspections_and_spelling() => ProblemsAsync(MySqlConsoleServers.MariaDbImage, "Maria shop");

    private async Task ProblemsAsync(string image, string name)
    {
        var (h, u, console) = await ConsoleAsync(image, name);
        using var _ = h;

        // A failing statement on line 3: the server says where ("near 'FORM orders' at line 1").
        u.Write(h, console, "-- teh totals\nSELECT COUNT (*) FROM orders;\nSELECT * FORM orders;");
        u.Press(PhysicalKey.Enter, Ctrl);
        await Until(() => console.Question is { IsError: true }, "the question what to do");
        console.Problems.ShouldContain(p => p.Kind == ProblemKind.Server, "marked as soon as the statement fails");
        u.Click(h.In<Button>(console, T("Console.Stop")));
        await Until(() => !console.IsRunning, "the end of the run");
        var error = console.Problems.Single(p => p.Kind == ProblemKind.Server);
        error.Line.ShouldBe(3);
        console.Text.Substring(error.Start, error.Length).ShouldBe("FORM");
        error.Message.ShouldContain("1064");
        console.Problems.Select(p => (p.Kind, p.Line)).ShouldBe([(ProblemKind.Spelling, 1), (ProblemKind.Semantic, 2), (ProblemKind.Server, 3)]);

        // The gutter marks lines 2 and 3; hovering a mark tells what is wrong.
        var editor = h.EditorOf(console);
        var textView = editor.TextArea.TextView;
        var margin = editor.TextArea.LeftMargins.OfType<AvaloniaEdit.Editing.AbstractMargin>().Single(m => m.GetType().Name == "StatementMargin");
        double Middle(int line) => textView.GetVisualLine(line)!.VisualTop - textView.ScrollOffset.Y + (textView.DefaultLineHeight / 2);
        u.Hover(margin, new Avalonia.Point(7, Middle(3)));
        ToolTip.GetTip(margin).ShouldBe(error.Message);
        u.Hover(margin, new Avalonia.Point(7, Middle(2)));
        ToolTip.GetTip(margin).ShouldBe(Loc("Inspect.FunctionSpace", "COUNT"));
        u.Hover(margin, new Avalonia.Point(7, Middle(1)));
        ToolTip.GetTip(margin).ShouldBeNull("spelling is listed, not marked");
        u.Hover(margin, new Avalonia.Point(7, margin.Bounds.Height - 2));
        ToolTip.GetTip(margin).ShouldBeNull("below the text");
        h.Screenshot(console.Dialect.Product == "MariaDB" ? "mariadb-problems" : "mysql-problems");

        // The Problems tab lists them; picking one selects the offending text.
        u.ResultTab(h, console, T("Console.Problems"));
        var list = h.In<ListBox>(console, T("Console.Problems"));
        u.ClickRow(list, error.Text);
        editor.SelectedText.ShouldBe("FORM");
        u.ClickRow(list, console.Problems[0].Text);
        editor.SelectedText.ShouldBe("teh");

        // Fixing the text clears the server's error; the next run checks again.
        u.Write(h, console, "SELECT * FROM orders;");
        console.Problems.ShouldBeEmpty();
        u.Press(PhysicalKey.Enter, Ctrl);
        await Until(() => !console.IsRunning && console.Results.Count == 1, "the fixed statement");
        console.Problems.ShouldBeEmpty();
        await h.Services.Connections.DisconnectAllAsync();
    }

    [AvaloniaFact]
    [Feature("EXEC-0013")]
    public Task Mysql_run_at_the_caret_offers_the_subquery_the_statement_or_all() => ChoicesAsync(MySqlConsoleServers.MySqlImage, "My shop");

    [AvaloniaFact]
    [Feature("EXEC-0013")]
    public Task Mariadb_run_at_the_caret_offers_the_subquery_the_statement_or_all() => ChoicesAsync(MySqlConsoleServers.MariaDbImage, "Maria shop");

    private async Task ChoicesAsync(string image, string name)
    {
        var (h, u, console) = await ConsoleAsync(image, name);
        using var _ = h;
        u.OpenSettingsPage(T("Settings.Page.Execution"));
        u.Check(T("Settings.ChooseStatement"));
        h.Services.Settings.Current.Execution.ChooseStatement.ShouldBeTrue();
        u.Click(u.TabHeader(h, console));

        // The caret in the subquery: Ctrl+Enter asks what to run.
        const string Script = "SELECT id FROM orders WHERE total > (SELECT AVG(total) AS average FROM orders);\nSELECT 2 AS two;";
        u.Write(h, console, Script);
        u.CaretTo(Script.IndexOf("AVG", StringComparison.Ordinal));
        u.Press(PhysicalKey.Enter, Ctrl);
        console.RunChoices.Select(c => c.Label).ShouldBe(
        [
            Loc("Console.RunChoiceSubquery", "SELECT AVG(total) AS average FROM orders"),
            Loc("Console.RunChoiceStatement", "SELECT id FROM orders WHERE total > (SELECT AVG(total) AS average FROM orders)"),
            Loc("Console.RunChoiceAll", 2),
        ]);
        h.Screenshot(console.Dialect.Product == "MariaDB" ? "mariadb-run-choices" : "mysql-run-choices");
        u.Click(u.Find<Button>(console.RunChoices[0].Label));
        await Until(() => !console.IsRunning && console.Results.Count == 1, "the subquery's result");
        console.Results[0].Columns[0].Name.ShouldBe("average");
        console.HasRunChoices.ShouldBeFalse();

        u.Click(h.EditorOf(console));
        u.CaretTo(Script.IndexOf("AVG", StringComparison.Ordinal));
        u.Press(PhysicalKey.Enter, Ctrl);
        u.Click(u.Find<Button>(console.RunChoices[1].Label));
        await Until(() => !console.IsRunning && console.Results.Count == 1 && console.Results[0].Columns[0].Name == "id", "the statement's result");
        console.Results[0].Rows.Count.ShouldBe(1, "only the order above the average");

        u.Click(h.EditorOf(console));
        u.CaretTo(3);
        u.Press(PhysicalKey.Enter, Ctrl);
        console.RunChoices.Count.ShouldBe(2, "no subquery at the caret: the statement or all");
        u.Click(u.Find<Button>(Loc("Console.RunChoiceAll", 2)));
        await Until(() => !console.IsRunning && console.Results.Count == 2, "both results");

        // Closing the choices runs nothing; a selection runs as it is.
        u.Click(h.EditorOf(console));
        u.CaretTo(3);
        u.Press(PhysicalKey.Enter, Ctrl);
        u.Click(u.Find<Button>(T("Console.CloseRunChoices")));
        console.HasRunChoices.ShouldBeFalse();
        console.IsRunning.ShouldBeFalse();
        u.Click(h.EditorOf(console));
        u.Press(PhysicalKey.End, Ctrl);
        u.Press(PhysicalKey.Home, RawInputModifiers.Shift);
        u.Press(PhysicalKey.Enter, Ctrl);
        await Until(() => !console.IsRunning && console.Results.Count == 1 && console.Results[0].Columns[0].Name == "two", "the selection's result");

        // Without the setting Ctrl+Enter runs the statement; the editor's menu still offers the choice.
        u.OpenSettingsPage(T("Settings.Page.Execution"));
        u.Check(T("Settings.ChooseStatement"), false);
        u.Click(u.TabHeader(h, console));
        u.Click(h.EditorOf(console));
        u.CaretTo(Script.IndexOf("AVG", StringComparison.Ordinal));
        u.Press(PhysicalKey.Enter, Ctrl);
        await Until(() => !console.IsRunning && console.Results.Count == 1 && console.Results[0].Columns[0].Name == "id", "the statement at once");
        console.HasRunChoices.ShouldBeFalse();
        u.ChooseFromMenu(h.EditorOf(console), T("Console.RunChoose"));
        console.RunChoices.Count.ShouldBe(3);
        u.Click(u.Find<Button>(console.RunChoices[0].Label));
        await Until(() => !console.IsRunning && console.Results.Count == 1 && console.Results[0].Columns[0].Name == "average", "the subquery again");
        await h.Services.Connections.DisconnectAllAsync();
    }

    [AvaloniaFact]
    [Feature("EXEC-0133")]
    public Task Mysql_progress_updates_at_the_chosen_interval() => ProgressAsync(MySqlConsoleServers.MySqlImage, "My shop");

    [AvaloniaFact]
    [Feature("EXEC-0133")]
    public Task Mariadb_progress_updates_at_the_chosen_interval() => ProgressAsync(MySqlConsoleServers.MariaDbImage, "Maria shop");

    private async Task ProgressAsync(string image, string name)
    {
        var (h, u, console) = await ConsoleAsync(image, name);
        using var _ = h;
        var updates = new List<string>();
        console.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(QueryConsoleViewModel.Progress) && console.Progress is { } progress)
            {
                updates.Add(progress);
            }
        };

        // Every 200 ms: the statement running, the time so far and the rows read show beside the toolbar.
        u.OpenSettingsPage(T("Settings.Page.Execution"));
        u.SetNumber(T("Settings.ProgressInterval"), 200);
        h.Services.Settings.Current.Execution.ProgressIntervalMs.ShouldBe(200);
        u.Click(u.TabHeader(h, console));
        u.Write(h, console, "SELECT id FROM orders;\nSELECT SLEEP(1.5) AS slept;");
        u.Click(h.In<Button>(console, T("Console.RunScript")));
        await Until(() => console.Progress?.StartsWith(Loc("Console.Progress", 2, 2, "§", 3).Split('§')[0], StringComparison.Ordinal) == true, "the second statement's progress");
        h.In<TextBlock>(console, "RunProgress").Text.ShouldBe(console.Progress);
        console.Progress.ShouldEndWith(Loc("Console.Progress", 2, 2, "§", 3).Split('§')[1], Case.Sensitive, "three rows read so far");
        h.Screenshot(console.Dialect.Product == "MariaDB" ? "mariadb-run-progress" : "mysql-run-progress");
        await Until(() => !console.IsRunning, "the end of the run", seconds: 30);
        console.Progress.ShouldBeNull();
        updates.Count.ShouldBeGreaterThanOrEqualTo(4, "about seven updates in 1.5 s");

        // 0: no progress while running.
        u.OpenSettingsPage(T("Settings.Page.Execution"));
        u.SetNumber(T("Settings.ProgressInterval"), 0);
        u.Click(u.TabHeader(h, console));
        updates.Clear();
        u.Click(h.In<Button>(console, T("Console.RunScript")));
        await Until(() => !console.IsRunning && console.Results.Count == 2, "the quiet run", seconds: 30);
        updates.ShouldBeEmpty();
        await h.Services.Connections.DisconnectAllAsync();
    }

    [AvaloniaFact]
    [Feature("EDIT-0150", "EDIT-0151")]
    public Task Mysql_context_help_follows_the_caret_or_waits_to_be_asked() => ContextHelpAsync(MySqlConsoleServers.MySqlImage, "My shop");

    [AvaloniaFact]
    [Feature("EDIT-0150", "EDIT-0151")]
    public Task Mariadb_context_help_follows_the_caret_or_waits_to_be_asked() => ContextHelpAsync(MySqlConsoleServers.MariaDbImage, "Maria shop");

    private async Task ContextHelpAsync(string image, string name)
    {
        var (h, u, console) = await ConsoleAsync(image, name);
        using var _ = h;
        var product = console.Dialect.Product!;
        const string Script = "SELECT CONCAT(note, 'x') FROM orders;\nALTER TABLE orders COMMENT 'x';";
        u.Write(h, console, Script);
        u.CaretTo(Script.IndexOf("CONCAT", StringComparison.Ordinal) + 2);

        // The panel opens on the function at the caret, from this server's own help.
        u.Click(h.In<Avalonia.Controls.Primitives.ToggleButton>(console, T("Console.HelpPanel")));
        await Until(() => console.HelpPage?.Topic == "CONCAT", "the help for CONCAT");
        h.In<TextBlock>(console, "HelpStatus").Text.ShouldBe(Loc("Help.Reference", product, console.Dialect.ServerVersion!));
        h.In<SelectableTextBlock>(console, "HelpDescription").Text!.ShouldContain("CONCAT(str1,str2,...)");
        h.Screenshot(product == "MariaDB" ? "mariadb-context-help" : "mysql-context-help");

        // It follows the caret: keywords and statements too.
        u.Click(h.EditorOf(console));
        u.CaretTo(2);
        await Until(() => console.HelpPage?.Topic == "SELECT", "the help for SELECT");
        u.CaretTo(Script.IndexOf("TABLE", StringComparison.Ordinal) + 1);
        await Until(() => console.HelpPage?.Topic == "ALTER TABLE", "the help for ALTER TABLE");
        u.CaretTo(Script.LastIndexOf("orders", StringComparison.Ordinal) + 1);
        await Task.Delay(300, TestContext.Current.CancellationToken);
        Harness.Pump();
        console.HelpPage!.Topic.ShouldBe("ALTER TABLE", "a table name has no help: the page stays");

        // Asked only: moving the caret changes nothing until Shift+F1 or the button.
        u.Check(T("Console.HelpFollowsCaret"), false);
        h.Services.Settings.Current.Editor.ContextHelpFollowsCaret.ShouldBeFalse();
        u.Click(h.EditorOf(console));
        u.CaretTo(Script.IndexOf("CONCAT", StringComparison.Ordinal));
        await Task.Delay(300, TestContext.Current.CancellationToken);
        Harness.Pump();
        console.HelpPage!.Topic.ShouldBe("ALTER TABLE");
        u.Press(PhysicalKey.F1, RawInputModifiers.Shift);
        await Until(() => console.HelpPage?.Topic == "CONCAT", "the help asked for");
        u.CaretTo(2);
        u.Click(h.In<Button>(console, T("Console.ContextHelp")));
        await Until(() => console.HelpPage?.Topic == "SELECT", "the help asked with the button");

        // A word with several topics lists them; picking one shows it.
        u.Write(h, console, "DROP");
        u.Click(h.In<Button>(console, T("Console.ContextHelp")));
        await Until(() => console.HelpPage is { IsTopic: false, HasEntries: true }, "the DROP topics");
        u.Click(h.In<Button>(console, "DROP DATABASE"));
        await Until(() => console.HelpPage?.Topic == "DROP DATABASE", "the picked topic");

        // Each answer is kept for this server version: asked again, it needs no server.
        Directory.EnumerateFiles(h.Services.ServerHelp.CacheFolder(product, console.Dialect.ServerVersion!)).ShouldNotBeEmpty();
        var offline = console.Source with { Port = 1 };
        (await h.Services.ServerHelp.LookUpAsync(offline, product, console.Dialect.ServerVersion, "concat")).Topic.ShouldBe("CONCAT");
        File.WriteAllText(Directory.EnumerateFiles(h.Services.ServerHelp.CacheFolder(product, console.Dialect.ServerVersion!)).First(), "{ broken");
        u.Write(h, console, "SELECT 1;");
        u.CaretTo(2);
        u.Click(h.In<Button>(console, T("Console.ContextHelp")));
        await Until(() => console.HelpPage?.Topic == "SELECT", "SELECT read again");

        // An unreachable server without a kept copy: the panel says so. Then the browser, and closing.
        h.Services.Settings.Current.Editor.ContextHelpFollowsCaret = true;
        u.Click(h.In<Button>(console, T("Help.Browse")));
        h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<ServerHelpViewModel>();
        u.Click(u.TabHeader(h, console));
        u.Click(h.In<Button>(console, T("Console.CloseHelp")));
        console.ShowHelp.ShouldBeFalse();
        await h.Services.Connections.DisconnectAllAsync();
    }

    [AvaloniaFact]
    [Feature("CODE-0153")]
    public Task Mariadb_help_topics_are_browsed_by_category_and_search() => HelpBrowserAsync(MySqlConsoleServers.MariaDbImage, "Maria shop");

    [AvaloniaFact]
    [Feature("CODE-0153")]
    public Task Mysql_help_topics_are_browsed_by_category_and_search() => HelpBrowserAsync(MySqlConsoleServers.MySqlImage, "My shop");

    private async Task HelpBrowserAsync(string image, string name)
    {
        var (h, u, console) = await ConsoleAsync(image, name);
        using var _ = h;
        u.RunFromPalette(T("Help.Browse"));
        var browser = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<ServerHelpViewModel>();
        await Until(() => browser.Entries.Any(e => e.Name == "Data Types"), "the categories");
        var list = u.Find<ListBox>(T("Help.Topics"));
        u.ClickRow(list, "Data Types");
        await Until(() => browser.Entries.Any(e => e.Name == "VARCHAR"), "the data types");
        browser.Location.ShouldBe("contents › Data Types");
        u.ClickRow(u.Find<ListBox>(T("Help.Topics")), "VARCHAR");
        await Until(() => browser.Topic?.Topic == "VARCHAR", "the VARCHAR topic");
        u.Find<SelectableTextBlock>("HelpDescription").Text!.ShouldContain("VARCHAR");
        h.Screenshot(console.Dialect.Product == "MariaDB" ? "mariadb-help-browser" : "mysql-help-browser");

        u.Click(u.Find<Button>(T("Help.Back")));
        await Until(() => browser.Entries.Any(e => e.Name == "Functions"), "the categories again");
        browser.CanGoBack.ShouldBeFalse();
        u.TypeInto(u.Find<TextBox>(T("Help.Search")), "CONCAT%");
        u.Click(u.Find<Button>(T("Help.Find")));
        await Until(() => browser.Entries.Any(e => e.Name == "CONCAT_WS"), "the matching topics");
        u.ClickRow(u.Find<ListBox>(T("Help.Topics")), "CONCAT_WS");
        await Until(() => browser.Topic?.Topic == "CONCAT_WS", "the CONCAT_WS topic");
        u.TypeInto(u.Find<TextBox>(T("Help.Search")), "nothing_like_this");
        u.Click(u.Find<Button>(T("Help.Find")));
        await Until(() => browser.Status == Loc("Help.NothingFound", "nothing_like_this"), "nothing found");

        // A topic entry that names several topics leaves the list as it is.
        var shown = browser.Entries.ToList();
        browser.SelectedEntry = new Dude.App.Services.HelpEntry("CONCAT%", false);
        await Until(() => browser.Status is null, "the topics found");
        browser.Entries.ShouldBe(shown);
        u.Click(u.Find<Button>(T("Help.Contents")));
        await Until(() => browser.Location == "contents", "the contents");
        await h.Services.Connections.DisconnectAllAsync();
    }

    [AvaloniaFact]
    [Feature("EDIT-0147", "EDIT-0148", "EDIT-0149")]
    public Task Mysql_snippets_are_kept_edited_inserted_copied_and_shared_on_the_server() => SnippetsAsync(MySqlConsoleServers.MySqlImage, "My shop");

    [AvaloniaFact]
    [Feature("EDIT-0147", "EDIT-0148", "EDIT-0149")]
    public Task Mariadb_snippets_are_kept_edited_inserted_copied_and_shared_on_the_server() => SnippetsAsync(MySqlConsoleServers.MariaDbImage, "Maria shop");

    private async Task SnippetsAsync(string image, string name)
    {
        var product = string.Empty;
        using (var h = (await ConsoleAsync(image, name)).H)
        {
            var u = new User(h);
            var console = (QueryConsoleViewModel)h.ViewModel.Factory.ActiveDocument!;
            product = console.Dialect.Product!;
            u.Write(h, console, "SELECT id, note FROM orders WHERE id > 10;");
            u.Click(h.In<Avalonia.Controls.Primitives.ToggleButton>(console, T("Snippets.Title")));
            await Until(() => console.Snippets.Any(s => s.Origin == SnippetOrigin.BuiltIn), "the snippets");
            console.Snippets.ShouldNotContain(s => s.Origin == SnippetOrigin.Shared, "nobody has shared one yet");

            // Mine: added from the editor's text, then renamed and edited.
            u.Click(h.In<Button>(console, T("Snippets.Add")));
            await u.AnswerPrompt(h, "late_orders");
            console.SelectedSnippet.ShouldNotBeNull().Name.ShouldBe("late_orders");
            console.SelectedSnippet.Origin.ShouldBe(SnippetOrigin.Mine);
            u.TypeInto(h.In<TextBox>(console, T("Settings.TemplateName")), "big_orders");
            u.TypeInto(h.In<TextBox>(console, T("Settings.TemplateBody")), "SELECT id, note FROM orders WHERE id > $amount$$END$;");
            u.Click(h.In<Button>(console, T("Snippets.Save")));
            var mine = h.Services.Settings.Current.Templates.ShouldHaveSingleItem();
            mine.Name.ShouldBe("big_orders");
            mine.Body.ShouldBe("SELECT id, note FROM orders WHERE id > $amount$$END$;");
            console.Snippets.ShouldNotContain(s => s.Name == "late_orders");

            // Inserted at the caret (its field ready to type over), or copied to the clipboard.
            u.Write(h, console, "-- report\n");
            u.CaretTo(console.Text.Length);
            u.Click(h.In<Button>(console, T("Snippets.Insert")));
            console.Text.ShouldBe("-- report\nSELECT id, note FROM orders WHERE id > amount;");
            u.Click(h.In<Button>(console, T("Snippets.Copy")));
            (await h.ClipboardText()).ShouldBe("SELECT id, note FROM orders WHERE id > amount;");
            h.In<TextBlock>(console, "SnippetStatus").Text.ShouldBe(Loc("Snippets.Copied", "big_orders"));
            console.Templates.ShouldContain(t => t.Name == "big_orders", "typed by name too");

            // Shared on the server: everyone who uses it sees it.
            u.Click(h.In<Button>(console, T("Snippets.Share")));
            await Until(() => console.SelectedSnippet is { Origin: SnippetOrigin.Shared, Name: "big_orders" }, "the shared snippet");
            h.Screenshot(product == "MariaDB" ? "mariadb-snippets" : "mysql-snippets");
            await h.Services.Connections.DisconnectAllAsync();
        }

        // Another user, with settings of their own, finds the shared snippet; the schema that keeps it stays out of sight.
        using (var h = (await ConsoleAsync(image, name)).H)
        {
            var u = new User(h);
            var console = (QueryConsoleViewModel)h.ViewModel.Factory.ActiveDocument!;
            h.Services.Settings.Current.Templates.ShouldBeEmpty();
            console.Schemas.ShouldContain("shop");
            console.Schemas.ShouldNotContain(".dude");
            u.RunFromPalette(T("Snippets.Title"));
            await Until(() => console.Snippets.Any(s => s.Origin == SnippetOrigin.Shared), "the server's snippets");
            u.ClickRow(h.In<ListBox>(console, T("Snippets.List")), "big_orders");
            console.SelectedSnippet!.Origin.ShouldBe(SnippetOrigin.Shared);
            u.TryFind<Button>(T("Snippets.Share")).ShouldBeNull("it is shared already");

            // Edited and renamed for everyone, then removed.
            u.TypeInto(h.In<TextBox>(console, T("Settings.TemplateName")), "orders_over");
            u.TypeInto(h.In<TextBox>(console, T("Settings.TemplateDescription")), "Orders over an amount");
            u.Click(h.In<Button>(console, T("Snippets.Save")));
            await Until(() => console.SelectedSnippet is { Origin: SnippetOrigin.Shared, Name: "orders_over" }, "the renamed snippet");
            u.Write(h, console, "SELECT name, description FROM `.dude`.snippets");
            u.Press(PhysicalKey.Enter, Ctrl);
            await Until(() => !console.IsRunning && console.Results.Any(r => r.Columns.Count == 2 && r.Columns[0].Name == "name"), "the snippets table");
            console.Results.Last(r => r.Columns[0].Name == "name").Rows.ShouldHaveSingleItem()[0].ShouldBe("orders_over");
            u.Click(h.In<Button>(console, T("Snippets.Refresh")));
            await Until(() => console.Snippets.Any(s => s.Name == "orders_over" && s.Description == "Orders over an amount"), "the description");
            u.ClickRow(h.In<ListBox>(console, T("Snippets.List")), "orders_over");
            u.Click(h.In<Button>(console, T("Snippets.Delete")));
            await Until(() => console.Snippets.All(s => s.Origin != SnippetOrigin.Shared), "the shared snippet removed");

            // One of mine for every dialect (made on the settings page) is shared for every dialect.
            h.Services.Settings.Current.Templates.Add(new Dude.Sql.Editing.SqlTemplate("any_db", string.Empty, "SELECT 1"));
            u.Click(h.In<Button>(console, T("Snippets.Refresh")));
            await Until(() => console.Snippets.Any(s => s.Name == "any_db"), "the snippet of mine");
            u.ClickRow(h.In<ListBox>(console, T("Snippets.List")), "any_db");
            u.Click(h.In<Button>(console, T("Snippets.Share")));
            await Until(() => console.SelectedSnippet is { Origin: SnippetOrigin.Shared, Name: "any_db" }, "the shared snippet");
            console.SelectedSnippet!.Template.Dialect.ShouldBeNull();
            u.Click(h.In<Button>(console, T("Snippets.Delete")));
            await Until(() => console.Snippets.All(s => s.Origin != SnippetOrigin.Shared), "the shared snippet removed");
            u.ClickRow(h.In<ListBox>(console, T("Snippets.List")), "any_db");
            u.Click(h.In<Button>(console, T("Snippets.Delete")));

            // Mine are removed the same way; built-in ones cannot be changed.
            u.Click(h.In<Button>(console, T("Snippets.Add")));
            await u.AnswerPrompt(h, "scratch");
            u.Click(h.In<Button>(console, T("Snippets.Delete")));
            h.Services.Settings.Current.Templates.ShouldBeEmpty();
            u.ClickRow(h.In<ListBox>(console, T("Snippets.List")), "sel");
            console.CanEditSnippet.ShouldBeFalse();
            u.Click(h.In<Button>(console, T("Snippets.Close")));
            console.ShowSnippets.ShouldBeFalse();
            await h.Services.Connections.DisconnectAllAsync();
        }
    }

    [AvaloniaFact]
    [Feature("EDIT-0152")]
    public Task Mysql_console_fonts_and_sql_colours_follow_the_settings() => FontsAndColoursAsync(MySqlConsoleServers.MySqlImage, "My shop");

    [AvaloniaFact]
    [Feature("EDIT-0152")]
    public Task Mariadb_console_fonts_and_sql_colours_follow_the_settings() => FontsAndColoursAsync(MySqlConsoleServers.MariaDbImage, "Maria shop");

    private async Task FontsAndColoursAsync(string image, string name)
    {
        var (h, u, console) = await ConsoleAsync(image, name);
        using var _ = h;
        try
        {
            u.Write(h, console, "SELECT 'a' AS t, 42 AS n -- note");
            u.Press(PhysicalKey.Enter, Ctrl);
            await Until(() => !console.IsRunning && console.Results.Any(r => r.Columns.Count == 2), "the result");
            var editor = h.EditorOf(console);
            Brush(editor).ShouldBe(Avalonia.Media.Color.Parse("#4F8FE8"), "DUDE's own keyword colour first");

            // Editor, grid and terminal fonts, and the SQL colours.
            u.OpenSettingsPage(T("Settings.Page.Appearance"));
            u.Fill(T("Settings.EditorFont"), "DejaVu Sans Mono");
            u.SetNumber(T("Settings.EditorFontSize"), 16);
            u.Fill(T("Settings.GridFont"), "DejaVu Sans");
            u.SetNumber(T("Settings.GridFontSize"), 14);
            u.Fill(T("Settings.ShellFont"), "Liberation Mono");
            u.SetNumber(T("Settings.ShellFontSize"), 15);
            u.Pick(T("Settings.SyntaxScheme"), T("Settings.Syntax.Vivid"));
            u.Find<ItemsControl>("SyntaxPreview").ItemsSource.ShouldBeAssignableTo<IReadOnlyList<SyntaxSample>>()!.First().Brush
                .ShouldBeOfType<Avalonia.Media.SolidColorBrush>().Color.ShouldBe(Avalonia.Media.Color.Parse("#1F6FEB"));
            var appearance = h.Services.Settings.Current.Appearance;
            appearance.SyntaxScheme.ShouldBe(Core.Settings.SyntaxScheme.Vivid);
            appearance.ShellFontFamily.ShouldBe("Liberation Mono");
            appearance.ShellFontSize.ShouldBe(15);

            u.Click(u.TabHeader(h, console));
            editor = h.EditorOf(console);
            editor.FontFamily.Name.ShouldBe("DejaVu Sans Mono");
            editor.FontSize.ShouldBe(16);
            Brush(editor).ShouldBe(Avalonia.Media.Color.Parse("#1F6FEB"), "keywords in the Vivid blue");
            var grid = h.In<DataGrid>(console, console.Results.First(r => r.Columns.Count == 2).Title);
            grid.FontFamily.Name.ShouldStartWith("DejaVu Sans");
            grid.FontSize.ShouldBe(14);
            h.Screenshot(console.Dialect.Product == "MariaDB" ? "mariadb-fonts-colours" : "mysql-fonts-colours");

            u.RunFromPalette(T("Terminal.Title"));
            var terminal = u.Find<TextBox>("TerminalOutput");
            terminal.FontFamily.Name.ShouldBe("Liberation Mono");
            terminal.FontSize.ShouldBe(15);

            // Monochrome keeps the kinds in greys.
            u.OpenSettingsPage(T("Settings.Page.Appearance"));
            u.Pick(T("Settings.SyntaxScheme"), T("Settings.Syntax.Monochrome"));
            u.Click(u.TabHeader(h, console));
            Brush(h.EditorOf(console)).ShouldBe(Avalonia.Media.Color.Parse("#7F7F7F"));
            await h.Services.Connections.DisconnectAllAsync();
        }
        finally
        {
            Dude.App.Services.ThemeService.Apply(Avalonia.Application.Current!, new Core.Settings.AppearanceSettings());
        }
    }

    /// <summary>The colour the editor paints the first word of its first line with.</summary>
    private static Avalonia.Media.Color Brush(AvaloniaEdit.TextEditor editor)
    {
        Harness.Pump();
        var line = editor.TextArea.TextView.GetOrConstructVisualLine(editor.Document.GetLineByNumber(1));
        return line.Elements[0].TextRunProperties.ForegroundBrush.ShouldBeAssignableTo<Avalonia.Media.ISolidColorBrush>()!.Color;
    }

    [AvaloniaFact]
    [Feature("EDIT-0137", "EDIT-0138")]
    public Task Mysql_console_text_survives_a_crash_and_query_files_save_themselves() => SnapshotsAsync(MySqlConsoleServers.MySqlImage, "My shop");

    [AvaloniaFact]
    [Feature("EDIT-0137", "EDIT-0138")]
    public Task Mariadb_console_text_survives_a_crash_and_query_files_save_themselves() => SnapshotsAsync(MySqlConsoleServers.MariaDbImage, "Maria shop");

    private async Task SnapshotsAsync(string image, string name)
    {
        var (h, u, console) = await ConsoleAsync(image, name);
        using var _ = h;
        const string Kept = "SELECT note FROM orders -- kept after a crash";
        u.Write(h, console, Kept);

        // Every few seconds the open tabs are kept, so a crash (no clean exit) still brings the console back with its text.
        u.OpenSettingsPage(T("Settings.Page.Language"));
        u.SetNumber(T("Settings.Recovery"), 1);
        await Until(() => h.Services.Session.Load().Windows.SelectMany(w => w.Documents).Any(d => d.State.GetValueOrDefault("text") == Kept), "the snapshot", 30);
        var restarted = h.ViewModel.Windows!.OpenStartupWindows();
        var restored = ((MainWindowViewModel)restarted.DataContext!).Factory.OpenDocuments.OfType<QueryConsoleViewModel>().ShouldHaveSingleItem();
        restored.Text.ShouldBe(Kept);
        restored.Source.Name.ShouldBe(name);
        restarted.Close();

        // A query file of this data source saves itself after a pause of the chosen length.
        u.SetNumber(T("Settings.AutoSave"), 1);
        h.Services.Settings.Current.Text.AutoSaveSeconds.ShouldBe(1);
        u.Click(u.TabHeader(h, console));
        u.RunFromPalette(T("Cmd.NewQueryFile"));
        await u.AnswerPrompt(h, Path.Combine(h.Services.FilesFolderOf(console.Source), "nightly.sql"));
        var file = h.ViewModel.Factory.OpenDocuments.OfType<FileDocumentViewModel>().ShouldHaveSingleItem();
        file.Target.Selected!.Value.ShouldBe(console.Source.Id);
        var editor = u.Find<TextBox>(file.Title!);
        u.Click(editor);
        u.Type("SELECT count(*) FROM orders;");
        file.IsModified.ShouldBeTrue();
        await Until(() => !file.IsModified && File.ReadAllText(file.Path!) == "SELECT count(*) FROM orders;", "the autosave", 30);
        h.Screenshot(console.Dialect.Product == "MariaDB" ? "mariadb-autosave" : "mysql-autosave");
        await h.Services.Connections.DisconnectAllAsync();
    }

    [AvaloniaFact]
    [Feature("EDIT-0123")]
    public Task Mysql_scripts_open_by_drop_or_recent_list_and_save_with_chosen_line_breaks() => ScriptsAsync(MySqlConsoleServers.MySqlImage, "My shop");

    [AvaloniaFact]
    [Feature("EDIT-0123")]
    public Task Mariadb_scripts_open_by_drop_or_recent_list_and_save_with_chosen_line_breaks() => ScriptsAsync(MySqlConsoleServers.MariaDbImage, "Maria shop");

    private async Task ScriptsAsync(string image, string name)
    {
        var (h, u, console) = await ConsoleAsync(image, name);
        using var _ = h;
        var folder = Directory.CreateDirectory(Path.Combine(h.Root, "scripts")).FullName; // outside the repository and its .editorconfig
        var path = Path.Combine(folder, "orders.sql");
        File.WriteAllText(path, "SELECT id FROM orders;\r\nSELECT note FROM orders;\r\n");

        // Dropped on the window, the script opens in a tab that keeps its Windows line breaks.
        var data = new Avalonia.Input.DataTransfer();
        var item = new Avalonia.Input.DataTransferItem();
        item.Set(Avalonia.Input.DataFormat.File, (await h.Window.StorageProvider.TryGetFileFromPathAsync(new Uri(path))).ShouldNotBeNull());
        data.Add(item);
        h.DropOn(u.TabHeader(h, console), data, RawInputModifiers.None);
        var file = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<FileDocumentViewModel>();
        file.Path.ShouldBe(path);
        file.LineBreak.ShouldBe("CRLF");
        h.Services.Settings.Current.RecentScripts.ShouldBe([path]);

        // Run on this data source, then saved with Unix line breaks.
        u.Pick(T("File.DataSource"), name);
        file.Target.IsAttached.ShouldBeTrue();
        u.Pick(T("File.LineBreaks"), "LF");
        file.IsModified.ShouldBeTrue();
        u.Press(PhysicalKey.S, Ctrl);
        await Until(() => !file.IsModified, "the save");
        File.ReadAllText(path).ShouldBe("SELECT id FROM orders;\nSELECT note FROM orders;\n");
        h.Screenshot(console.Dialect.Product == "MariaDB" ? "mariadb-script-line-breaks" : "mysql-script-line-breaks");

        // Closed, it comes back from the recent scripts.
        u.Press(PhysicalKey.W, Ctrl);
        h.ViewModel.Factory.OpenDocuments.OfType<FileDocumentViewModel>().ShouldBeEmpty();
        u.RunFromPalette(T("Cmd.OpenRecentScript"));
        h.ViewModel.Palette.Results.ShouldHaveSingleItem().Title.ShouldBe("1. orders.sql");
        u.Press(PhysicalKey.Enter);
        var reopened = h.ViewModel.Factory.OpenDocuments.OfType<FileDocumentViewModel>().ShouldHaveSingleItem();
        reopened.LineBreak.ShouldBe("LF");
        reopened.Target.Selected!.Value.ShouldBe(console.Source.Id, "the script stays attached to its data source");
        await h.Services.Connections.DisconnectAllAsync();
    }

    [AvaloniaFact]
    [Feature("EDIT-0060")]
    public Task Mysql_scripts_of_a_data_source_are_searched_and_replaced_in_place() => ReplaceInFilesAsync(MySqlConsoleServers.MySqlImage, "My shop");

    [AvaloniaFact]
    [Feature("EDIT-0060")]
    public Task Mariadb_scripts_of_a_data_source_are_searched_and_replaced_in_place() => ReplaceInFilesAsync(MySqlConsoleServers.MariaDbImage, "Maria shop");

    private async Task ReplaceInFilesAsync(string image, string name)
    {
        var (h, u, console) = await ConsoleAsync(image, name);
        using var _ = h;
        var other = servers.Add(h, "Other shop");
        var table = "t_" + Guid.NewGuid().ToString("N")[..8];
        var mine = Directory.CreateDirectory(h.Services.FilesFolderOf(console.Source)).FullName;
        var theirs = Directory.CreateDirectory(h.Services.FilesFolderOf(other)).FullName;
        var tables = Path.Combine(mine, "tables.sql");
        var more = Path.Combine(mine, "more.sql");
        File.WriteAllText(tables, "CREATE TABLE a (id int) ENGINE=MyISAM;\nCREATE TABLE b (id int) ENGINE=MyISAM;\n");
        File.WriteAllText(more, $"CREATE TABLE {table} (id int) ENGINE=MyISAM;\n");
        File.WriteAllText(Path.Combine(theirs, "other.sql"), "CREATE TABLE c (id int) ENGINE=MyISAM;\n");

        // Only this data source's query files are searched.
        u.Click(u.Find<Avalonia.Controls.Primitives.ToggleButton>(T("Files.Title")));
        u.Click(u.Find<Button>(T("Files.Find")));
        var find = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<FindInFilesViewModel>();
        u.TypeInto(u.Find<TextBox>(T("Files.FindText")), "ENGINE=MyISAM");
        u.Pick(T("Files.Scope"), Loc("Files.ScopeQueries", name));
        u.Click(u.Find<Button>(T("Files.Search")));
        await Until(() => find.Results.Count == 3, "the three matches of this data source");

        // One match, then all of them.
        u.TypeInto(u.Find<TextBox>(T("Files.ReplaceWith")), "ENGINE=InnoDB");
        u.Click(u.Find<TextBlock>("tables.sql:1"));
        u.Click(u.Find<Button>(T("Files.Replace")));
        await Until(() => find.Results.Count == 2, "one match replaced");
        File.ReadAllText(tables).ShouldBe("CREATE TABLE a (id int) ENGINE=InnoDB;\nCREATE TABLE b (id int) ENGINE=MyISAM;\n");
        u.Click(u.Find<Button>(T("Files.ReplaceAll")));
        await Until(() => find.Results.Count == 0, "every match replaced");
        find.Status.ShouldBe(Loc("Files.Replaced", 2, 2));
        File.ReadAllText(Path.Combine(theirs, "other.sql")).ShouldContain("MyISAM", customMessage: "another data source's files are left alone");

        // With a regular expression, groups carry over.
        u.Check(T("Files.Regex"));
        u.TypeInto(u.Find<TextBox>(T("Files.FindText")), @"ENGINE=(\w+);");
        u.TypeInto(u.Find<TextBox>(T("Files.ReplaceWith")), "ENGINE=$1 ROW_FORMAT=DYNAMIC;");
        u.Click(u.Find<Button>(T("Files.Search")));
        await Until(() => find.Results.Count == 3, "the regex matches");
        u.Click(u.Find<Button>(T("Files.ReplaceAll")));
        await Until(() => find.Results.Count == 0, "the regex replaced");
        File.ReadAllText(more).ShouldBe($"CREATE TABLE {table} (id int) ENGINE=InnoDB ROW_FORMAT=DYNAMIC;\n");
        h.Screenshot(console.Dialect.Product == "MariaDB" ? "mariadb-replace-in-files" : "mysql-replace-in-files");

        // The changed script runs on the server as it now reads.
        u.Click(u.TabHeader(h, console));
        u.Write(h, console, File.ReadAllText(more) + $"SELECT ENGINE, ROW_FORMAT FROM information_schema.TABLES WHERE TABLE_NAME = '{table}';\nDROP TABLE {table};");
        u.RunFromPalette(T("Console.RunScript"));
        await Until(() => !console.IsRunning && console.Results.Any(r => r.Columns.Count == 2 && r.Columns[0].Name.Equals("ENGINE", StringComparison.OrdinalIgnoreCase)), "the table's engine");
        console.Results.Last(r => r.Columns.Count == 2).Rows.ShouldHaveSingleItem().Select(v => v?.ToString()).ShouldBe(["InnoDB", "Dynamic"]);
        await h.Services.Connections.DisconnectAllAsync();
    }

    [AvaloniaFact]
    [Feature("CODE-0156")]
    public Task Mysql_trigger_bodies_complete_in_the_table_designer_and_in_models() => ObjectEditorCompletionAsync(MySqlConsoleServers.MySqlImage, "My shop");

    [AvaloniaFact]
    [Feature("CODE-0156")]
    public Task Mariadb_trigger_bodies_complete_in_the_table_designer_and_in_models() => ObjectEditorCompletionAsync(MySqlConsoleServers.MariaDbImage, "Maria shop");

    /// <summary>Waits until a tree row with this label is shown.</summary>
    private static async Task<Control> TreeRowAsync(User u, string label)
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

    private async Task ObjectEditorCompletionAsync(string image, string name)
    {
        var (h, u, console) = await ConsoleAsync(image, name);
        using var _ = h;

        // The live table designer knows the data source's tables and columns.
        u.Open("shop");
        await TreeRowAsync(u, T("Explorer.Tables"));
        u.Open(T("Explorer.Tables"));
        u.ChooseFromMenu(await TreeRowAsync(u, "orders"), T("Explorer.EditObject"));
        var design = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<TableDesignDocumentViewModel>();
        await Until(() => !design.IsWorking && design.Designer.Table.Name == "orders", "the table to load");
        u.HeaderTab(h, T("Explorer.Triggers"));
        u.Tap(T("Model.AddTrigger"));
        var body = u.Find<TextBox>(T("Design.Field.body"));
        u.Click(body);
        u.SelectAllAndType("INSERT INTO ord");
        u.Press(PhysicalKey.Space, Ctrl);
        var list = SqlCompletionList(body);
        list.Items.OfType<Dude.Sql.Completion.CompletionItem>().Select(i => i.Label).ShouldContain("orders");
        u.Press(PhysicalKey.Enter);
        body.Text.ShouldBe("INSERT INTO orders");
        Dude.App.Controls.SqlCompletion.OpenList(body).ShouldBeNull();
        u.SelectAllAndType("SELECT  FROM orders");
        body.CaretIndex = 7;
        u.Press(PhysicalKey.Space, Ctrl);
        list = SqlCompletionList(body);
        var labels = list.Items.OfType<Dude.Sql.Completion.CompletionItem>().Select(i => i.Label).ToList();
        labels.ShouldContain("note");
        h.Screenshot(console.Dialect.Product == "MariaDB" ? "mariadb-designer-completion" : "mysql-designer-completion");
        u.Press(PhysicalKey.ArrowDown);
        u.Press(PhysicalKey.ArrowUp);
        list.SelectedIndex = labels.IndexOf("note");
        u.Press(PhysicalKey.Tab);
        body.Text.ShouldBe("SELECT note FROM orders");
        u.Press(PhysicalKey.Space, Ctrl);
        u.Press(PhysicalKey.Escape);
        Dude.App.Controls.SqlCompletion.OpenList(body).ShouldBeNull("Escape closes the list");
        u.Press(PhysicalKey.Space, Ctrl);
        u.Type("x");
        Dude.App.Controls.SqlCompletion.OpenList(body).ShouldBeNull("typing on closes the list");
        body.Text.ShouldBe("SELECT notex FROM orders", "the typed letter goes in at the caret");

        // A model made from this database completes with its own tables.
        var model = await u.NewModel(h);
        u.ModelMenu("Model.Menu.Engineering", T("Model.ReverseEngineer"));
        var reverse = model.ActiveTask.ShouldBeOfType<ReverseEngineerViewModel>();
        u.Pick(T("Console.DataSource"), name);
        u.Tap(T("Model.LoadObjects"));
        await Until(() => reverse.IsIdle && reverse.HasObjects, "the database's objects");
        u.Tap(T("Model.Import"));
        await Until(() => reverse.IsIdle && model.Model.Schemas.Any(s => s.Name == "shop"), "the objects to be imported");
        var orders = model.Model.Schemas.Single(s => s.Name == "shop").Tables.Single(t => t.Name == "orders");
        u.ToggleExpanded(name); // the explorer's own "shop" out of the way
        u.HeaderTab(h, T("Model.Catalog"));
        u.ToggleExpanded("shop");
        u.DoubleClick(u.TreeRow("orders"));
        model.Editor.ShouldBeOfType<TableDesignViewModel>().Table.ShouldBe(orders);
        u.HeaderTab(h, T("Explorer.Triggers"));
        u.Tap(T("Model.AddTrigger"));
        body = u.Find<TextBox>(T("Design.Field.body"));
        u.Click(body);
        u.SelectAllAndType("UPDATE orders SET to");
        u.Press(PhysicalKey.Space, Ctrl);
        var suggestions = SqlCompletionList(body);
        var total = suggestions.Items.OfType<Dude.Sql.Completion.CompletionItem>().Select(i => i.Label).ToList().IndexOf("total");
        total.ShouldBeGreaterThanOrEqualTo(0);

        // A suggestion clicked goes in too.
        suggestions.ScrollIntoView(total);
        Harness.Pump();
        u.Click(suggestions.ContainerFromIndex(total)!);
        body.Text.ShouldBe("UPDATE orders SET total");
        await h.Services.Connections.DisconnectAllAsync();
    }

    private static ListBox SqlCompletionList(TextBox box)
    {
        Harness.Pump();
        return Dude.App.Controls.SqlCompletion.OpenList(box).ShouldNotBeNull("the suggestions are shown");
    }
}
