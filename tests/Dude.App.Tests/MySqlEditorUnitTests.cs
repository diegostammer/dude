using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using AvaloniaEdit.Editing;
using Dude.App.Controls;
using Dude.App.Services;
using Dude.App.ViewModels;
using Dude.App.Views;
using Dude.Core.Connections;
using Dude.Sdk.Modeling;
using Dude.Sdk.Sessions;
using Dude.Sql.Analysis;
using Dude.Sql.Completion;

namespace Dude.App.Tests;

/// <summary>The editor features of the MySQL milestone without a server: guards, fallbacks and edge cases.</summary>
public class MySqlEditorUnitTests
{
    private static string Loc(string key, params object[] args) => Dude.App.Localization.Loc.Instance.Format(key, args);

    private static DataSource Unreachable(Harness h, string driver = "mysql") =>
        h.Services.DataSources.Save(new DataSource { Name = "Edge " + driver, DriverId = driver, Host = "127.0.0.1", Port = 1, Database = "db", User = "root", PasswordSource = PasswordSource.None });

    /// <summary>Completes with two suggestions at the caret, or none when the text is "none".</summary>
    private sealed class FakeHost : ISqlCompletionHost
    {
        public string? LastText { get; private set; }

        public CompletionResult CompleteSql(string text, int caret)
        {
            LastText = text;
            return text == "none"
                ? new CompletionResult([], caret, 0)
                : new CompletionResult([new CompletionItem("orders", CompletionKind.Table) { InsertText = "`orders`" }, new CompletionItem("note", CompletionKind.Column)], caret, 0);
        }
    }

    [AvaloniaFact]
    [Feature("CODE-0156")]
    public void Completion_in_a_text_box_inserts_labels_or_their_text_and_ignores_what_it_cannot_complete()
    {
        var host = new FakeHost();
        var box = new TextBox { AcceptsReturn = true };
        SqlCompletion.SetIsEnabled(box, true);
        SqlCompletion.GetIsEnabled(box).ShouldBeTrue();
        var window = new Window { Width = 600, Height = 400, Content = new Border { DataContext = host, Child = box } };
        window.Show();
        box.Focus();
        Harness.Pump();
        void Key(PhysicalKey key, RawInputModifiers modifiers = RawInputModifiers.None)
        {
            window.KeyPressQwerty(key, modifiers);
            Harness.Pump();
        }

        // Nothing to suggest: no list.
        box.Text = "none";
        Key(PhysicalKey.Space, RawInputModifiers.Control);
        SqlCompletion.OpenList(box).ShouldBeNull();

        // An empty box asks with empty text; a suggestion with its own text inserts that text.
        box.Text = null;
        Key(PhysicalKey.Space, RawInputModifiers.Control);
        host.LastText.ShouldBe(string.Empty);
        Key(PhysicalKey.ArrowLeft); // other keys go on to the text box; the list stays
        Key(PhysicalKey.Backspace);
        Key(PhysicalKey.Delete);
        Key(PhysicalKey.Escape);
        Key(PhysicalKey.Space, RawInputModifiers.Control);
        SqlCompletion.OpenList(box).ShouldNotBeNull();
        Key(PhysicalKey.Enter);
        box.Text.ShouldBe("`orders`");

        // One without its own text inserts its label.
        Key(PhysicalKey.Space, RawInputModifiers.Control);
        Key(PhysicalKey.ArrowDown);
        Key(PhysicalKey.ArrowDown); // stays on the last
        Key(PhysicalKey.Tab);
        box.Text.ShouldBe("`orders`note");

        // Nothing chosen, or the text gone meanwhile: Enter only closes.
        Key(PhysicalKey.Space, RawInputModifiers.Control);
        SqlCompletion.OpenList(box)!.SelectedItem = null;
        Key(PhysicalKey.Enter);
        box.Text.ShouldBe("`orders`note");
        SqlCompletion.OpenList(box).ShouldBeNull();
        box.CaretIndex = 0;
        Key(PhysicalKey.Space, RawInputModifiers.Control);
        Key(PhysicalKey.ArrowUp); // stays on the first
        box.Text = null;
        Key(PhysicalKey.Enter);
        box.Text.ShouldBe("`orders`");

        // Without a host, or turned off, Ctrl+Space does nothing.
        var lone = new TextBox();
        SqlCompletion.SetIsEnabled(lone, true);
        window.Content = lone;
        lone.Focus();
        Key(PhysicalKey.Space, RawInputModifiers.Control);
        SqlCompletion.OpenList(lone).ShouldBeNull();
        window.Content = null;
        window.Content = new Border { DataContext = host, Child = lone };
        SqlCompletion.SetIsEnabled(lone, false);
        lone.Focus();
        Key(PhysicalKey.Space, RawInputModifiers.Control);
        SqlCompletion.OpenList(lone).ShouldBeNull();
        window.Close();
    }

    [AvaloniaFact]
    [Feature("CODE-0156")]
    public void Models_and_table_designers_complete_without_metadata()
    {
        using var h = new Harness();
        var model = new DataModel { Name = "m" };
        var schema = new ModelSchema { Name = "shop" };
        schema.Tables.Add(new ModelTable { Name = "orders", Columns = [new ModelColumn { Name = "id", NotNull = true }] });
        schema.Views.Add(new Dude.Sdk.Modeling.ModelView { Name = "big_orders" });
        model.Schemas.Add(schema);
        var database = ModelMetadata.From(model);
        var shop = database.Children.ShouldHaveSingleItem();
        shop.Children.Select(c => c.Name).ShouldBe(["orders", "big_orders"]);
        shop.Children[0].Children.ShouldHaveSingleItem().Column!.Nullable.ShouldBeFalse();
        Should.Throw<ArgumentNullException>(() => ModelMetadata.From(null!));

        // A model without schemas still completes keywords.
        var document = new ModelDocumentViewModel(h.Services, Path.Combine(h.Root, "bare" + Dude.Tools.Modeling.ModelFile.Extension));
        document.Model.Schemas.Clear();
        document.CompleteSql("SEL", 3).Items.ShouldContain(i => i.Label.Equals("SELECT", StringComparison.OrdinalIgnoreCase));

        // A table designer whose window gives no metadata completes keywords for the plain dialect.
        var design = new TableDesignDocumentViewModel(h.Services, Unreachable(h), "shop", null);
        design.CompleteSql("SEL", 3).Items.ShouldContain(i => i.Label.Equals("SELECT", StringComparison.OrdinalIgnoreCase));
        design.Metadata = () => (null, null);
        design.CompleteSql("SEL", 3).Items.ShouldNotBeEmpty();
    }

    [AvaloniaFact]
    [Feature("EDIT-0150", "EDIT-0151")]
    public async Task Help_pages_read_any_shape_and_a_damaged_copy_asks_the_server_again()
    {
        HelpPage.From("x", new TextTable(["name", "description", "example"], [])).ShouldSatisfyAllConditions(
            p => p.IsTopic.ShouldBeTrue(),
            p => p.Description.ShouldBeEmpty());
        HelpPage.From("x", new TextTable(["name", "description", "example"], [["SELECT", "Reads rows. ", "SELECT 1 "]])).ShouldSatisfyAllConditions(
            p => p.Description.ShouldBe("Reads rows."),
            p => p.Example.ShouldBe("SELECT 1"));
        HelpPage.From("x", new TextTable(["name", "is_it_category"], [["Functions", "Y"], ["ABS", "N"]])).Entries.Select(e => e.IsCategory).ShouldBe([true, false]);
        HelpPage.From("x", new TextTable(["name"], [["a"]])).IsEmpty.ShouldBeTrue("no category column");
        HelpPage.From("x", new TextTable(["is_it_category"], [["Y"]])).IsEmpty.ShouldBeTrue("no name column");
        Should.Throw<ArgumentNullException>(() => HelpPage.From("x", null!));
        ServerHelp.Supports(null!).ShouldBeFalse();
        ServerSnippets.Supports(null!).ShouldBeFalse();

        using var h = new Harness();
        var source = Unreachable(h);
        ServerHelp.Supports(source).ShouldBeTrue();
        ServerHelp.Supports(Unreachable(h, "postgresql")).ShouldBeFalse();
        var help = new ServerHelp(h.Services);
        var version = new Version(8, 4, 0);
        var folder = help.CacheFolder("MySQL", version);
        Directory.CreateDirectory(folder);
        var key = Convert.ToHexString(System.Security.Cryptography.SHA1.HashData("select"u8.ToArray()));
        await File.WriteAllTextAsync(Path.Combine(folder, key + ".json"), "{ damaged");
        await Should.ThrowAsync<Exception>(() => help.LookUpAsync(source, "MySQL", version, " SELECT "));

        // The browser: an empty search and going back with nowhere to go do nothing.
        var browser = new ServerHelpViewModel(h.Services, source) { Search = "   " };
        await browser.FindAsync();
        browser.CanGoBack.ShouldBeFalse();
        await browser.BackAsync();
        browser.Entries.ShouldBeEmpty();

        // The console: no word at the caret, no topic, nobody to open the browser.
        var console = new QueryConsoleViewModel(h.Services, source);
        console.Text = "   ";
        await console.ShowHelpAtCaretAsync();
        console.ShowHelp.ShouldBeTrue();
        await console.ShowHelpTopicAsync(null);
        console.BrowseHelp();
    }

    [AvaloniaFact]
    [Feature("EXEC-0013", "CODE-0137", "CODE-0121")]
    public async Task Run_choices_and_problems_handle_blank_text_selections_and_odd_errors()
    {
        using var h = new Harness();
        var console = new QueryConsoleViewModel(h.Services, Unreachable(h));

        // Nothing to run: no statement, a blank one, or a blank selection.
        console.Text = string.Empty;
        console.ChoicesAtCaret().ShouldBeEmpty();
        await console.ChooseAndRunAsync();
        console.Text = "   ";
        console.Caret = 1;
        console.ChoicesAtCaret().ShouldBeEmpty();
        await console.ChooseAndRunAsync();
        console.Text = "  SELECT 1";
        console.SelectionStart = 0;
        console.SelectionLength = 2;
        await console.ChooseAndRunAsync();
        console.HasRunChoices.ShouldBeFalse();
        console.IsRunning.ShouldBeFalse();
        await console.RunChoiceAsync(null);

        // A statement ended with \G is offered (and run) vertically.
        console.SelectionLength = 0;
        console.Text = "SELECT 1\\G";
        console.Caret = 3;
        console.ChoicesAtCaret().ShouldHaveSingleItem().Text.ShouldBe("SELECT 1\\G");

        // Errors of statements outside the text (an included file) are not marked; one without a code shows its text.
        console.Text = "SELECT x;";
        console.AddServerError("SELECT x;", -1, new ServerMessage(MessageSeverity.Error, "lost"));
        console.AddServerError("SELECT x; SELECT y;", 0, new ServerMessage(MessageSeverity.Error, "lost"));
        console.Problems.ShouldBeEmpty();
        console.AddServerError("SELECT x;", 0, new ServerMessage(MessageSeverity.Error, "Unknown column x"));
        var problem = console.Problems.ShouldHaveSingleItem();
        problem.Message.ShouldBe("Unknown column x");
        console.SelectedProblem = problem;
        console.SelectedProblem = null;

        // Every inspection has its message.
        var dialect = console.Dialect;
        QueryConsoleViewModel.InspectionText(new SqlInspection(SqlInspections.MySql8Syntax, 0, 4, "WITH", null), dialect).Message
            .ShouldBe(Loc("Inspect.MySql8", "WITH", dialect.ServerVersion!));
        QueryConsoleViewModel.InspectionText(new SqlInspection(SqlInspections.SelectProcedure, 0, 4, "p", "CALL p()"), dialect).Message
            .ShouldBe(Loc("Inspect.SelectProcedure", "p"));
        Should.Throw<ArgumentNullException>(() => QueryConsoleViewModel.InspectionText(null!, dialect));
        Should.Throw<ArgumentNullException>(() => QueryConsoleViewModel.InspectionText(new SqlInspection("x", 0, 0, "x", null), null!));
    }

    [AvaloniaFact]
    [Feature("EDIT-0147")]
    public async Task Snippets_insert_and_copy_without_a_view_and_stay_local_on_other_servers()
    {
        using var h = new Harness();
        var console = new QueryConsoleViewModel(h.Services, Unreachable(h, "postgresql"));
        await console.RefreshSnippetsAsync();
        console.HasSharedSnippets.ShouldBeFalse();
        console.SelectedSnippet = console.Snippets.First(s => s.Origin == SnippetOrigin.BuiltIn);
        console.Text = "orders";
        console.SelectionStart = 0;
        console.SelectionLength = 6;
        console.InsertSnippet(); // nobody listens: nothing happens
        console.CopySnippet();
        console.SelectionLength = 0;
        console.CopySnippet();
        console.SnippetStatus.ShouldBe(Loc("Snippets.Copied", console.SelectedSnippet.Name));
    }

    [AvaloniaFact]
    [Feature("EDIT-0060", "EDIT-0123", "EDIT-0137")]
    public async Task Files_take_line_breaks_from_editorconfig_and_find_in_files_guards_its_replacements()
    {
        using var h = new Harness();
        FileDocumentViewModel.LineBreakOf("a\rb").ShouldBe("CR");
        FileDocumentViewModel.LineBreakOf("a\r\nb").ShouldBe("CRLF");
        FileDocumentViewModel.LineBreakOf("ab").ShouldBe("LF");

        // An .editorconfig's end_of_line wins over the file's own breaks.
        var folder = Path.Combine(h.Root, "configured");
        Directory.CreateDirectory(folder);
        await File.WriteAllTextAsync(Path.Combine(folder, ".editorconfig"), "root = true\n[*]\nend_of_line = crlf\n");
        var script = Path.Combine(folder, "a.sql");
        await File.WriteAllTextAsync(script, "SELECT 1;\nSELECT 2;\n");
        h.ViewModel.OpenFiles([script]);
        h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<FileDocumentViewModel>().LineBreak.ShouldBe("CRLF");

        // Recent scripts keep the newest twenty.
        for (var i = 0; i <= MainWindowViewModel.RecentScriptCount; i++)
        {
            h.ViewModel.RememberScript(Path.Combine(folder, $"s{i}.sql"));
        }

        h.Services.Settings.Current.RecentScripts.Count.ShouldBe(MainWindowViewModel.RecentScriptCount);
        h.Services.Settings.Current.RecentScripts[0].ShouldEndWith($"s{MainWindowViewModel.RecentScriptCount}.sql");

        // A window without a window manager keeps its texts but has no session to save.
        new MainWindowViewModel(h.Services).KeepUnsavedTexts();

        // The workspace is a scope; nothing selected or found replaces nothing; a bad pattern says why.
        h.Services.Workspaces.Create(Path.Combine(h.Root, "ws"), "Shop work");
        var find = new FindInFilesViewModel(h.ViewModel.Factory.Files);
        find.Scopes.ShouldContain(s => s.Label == Loc("Files.ScopeWorkspace", "Shop work"));
        await find.ReplaceAsync();
        await find.ReplaceAllAsync();
        find.Status.ShouldBeNullOrEmpty();
        find.UseRegex = true;
        find.Query = "(";
        find.SelectedMatch = new FileMatch(script, 1, "SELECT 1;");
        await find.ReplaceAsync();
        find.Status.ShouldNotBeEmpty();
        File.ReadAllText(script).ShouldBe("SELECT 1;\nSELECT 2;\n");
        find.UseRegex = false;
        find.MatchCase = true;
        find.Query = "select";
        find.Replacement = "x";
        find.SelectedMatch = new FileMatch(script, 1, "SELECT 1;");
        await find.ReplaceAsync();
        File.ReadAllText(script).ShouldBe("SELECT 1;\nSELECT 2;\n", "the case differs");
    }

    [AvaloniaFact]
    [Feature("CODE-0137")]
    public void The_gutter_of_a_view_without_a_console_shows_no_tip()
    {
        using var h = new Harness();
        var console = new QueryConsoleViewModel(h.Services, Unreachable(h));
        var view = new QueryConsoleView { DataContext = console };
        var window = h.Window;
        var main = window.Content;
        window.Content = view;
        Harness.Pump();
        var margin = view.GetVisualDescendants().OfType<AbstractMargin>().First(m => m.GetType().Name == "StatementMargin");
        view.DataContext = null;
        Harness.Pump();
        window.MouseMove(margin.TranslatePoint(new Point(5, 5), window)!.Value);
        Harness.Pump();
        ToolTip.GetTip(margin).ShouldBeNull();
        window.Content = main;
    }
}
