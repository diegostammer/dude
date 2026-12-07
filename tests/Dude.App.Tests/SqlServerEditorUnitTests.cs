using Avalonia.Headless.XUnit;
using Dude.App.ViewModels;
using Dude.Core.Connections;
using Dude.Sql.Editing;

namespace Dude.App.Tests;

/// <summary>The SQL editor features of the SQL Server milestone without a server: argument forms, fallbacks and guards.</summary>
public class SqlServerEditorUnitTests
{
    private static DataSource Saved(Harness h, string name, string driver = "sqlserver", string host = "db.example", int? port = 1433, string? user = "sa", string? database = "shop") =>
        h.Services.DataSources.Save(new DataSource { Name = name, DriverId = driver, Host = host, Port = port, Database = database, User = user, PasswordSource = PasswordSource.None });

    [Fact]
    [Feature("EDIT-0221")]
    public void Connect_arguments_name_the_server_instance_port_login_and_timeout()
    {
        QueryConsoleViewModel.ParseConnect(string.Empty).ShouldBeNull();
        QueryConsoleViewModel.ParseConnect("-U sa").ShouldBeNull();
        QueryConsoleViewModel.ParseConnect("\"db1\\sales,1500\" -U ann -P secret -l 7").ShouldBe(new("db1\\sales,1500", "db1", 1500, "sales", "ann", "secret", 7));
        QueryConsoleViewModel.ParseConnect("db1,port -l soon -x 1 -U").ShouldBe(new("db1,port", "db1,port", null, null, null, null, null));
    }

    [AvaloniaFact]
    [Feature("EDIT-0221")]
    public void Connect_reaches_a_saved_data_source_by_name_or_address_or_a_new_one()
    {
        using var h = new Harness();
        var console = h.ViewModel.OpenConsole(Saved(h, "Here", host: "here.example"));
        var sales = Saved(h, "Sales", host: "sales.example", port: 1500);
        Saved(h, "Pg", driver: "postgresql", host: "pg.example", port: 5432);

        console.ConnectSource(QueryConsoleViewModel.ParseConnect("sales")!).Id.ShouldBe(sales.Id);
        console.ConnectSource(QueryConsoleViewModel.ParseConnect("SALES.example,1500")!).Id.ShouldBe(sales.Id);
        console.ConnectSource(QueryConsoleViewModel.ParseConnect("sales.example")!).Id.ShouldBe(sales.Id);
        var moved = console.ConnectSource(QueryConsoleViewModel.ParseConnect("pg.example\\inst,1600 -l 9")!);
        (moved.Name, moved.Host, moved.Port, moved.Properties["instance"], moved.ConnectTimeoutSeconds, moved.Database).ShouldBe(("pg.example\\inst,1600", "pg.example", 1600, "inst", 9, "shop"));
        var prompted = console.ConnectSource(QueryConsoleViewModel.ParseConnect("sales -U ann")!);
        (prompted.User, prompted.PasswordSource, prompted.Id == sales.Id).ShouldBe(("ann", PasswordSource.Prompt, false));
        console.ConnectSource(QueryConsoleViewModel.ParseConnect("sales -U ann -P pw")!).PasswordSource.ShouldBe(PasswordSource.Saved);
    }

    [AvaloniaFact]
    [Feature("EDIT-0009", "EDIT-0218")]
    public void The_status_bar_shows_the_port_only_when_it_is_not_the_default()
    {
        using var h = new Harness();
        var plain = h.ViewModel.OpenConsole(Saved(h, "Plain", user: null, database: null));
        (plain.StatusServer, plain.StatusLogin, plain.StatusDatabase, plain.StatusSession, plain.StatusElapsed, plain.StatusRows).ShouldBe(("db.example", string.Empty, string.Empty, string.Empty, string.Empty, string.Empty));
        h.ViewModel.OpenConsole(Saved(h, "Other port", port: 1500)).StatusServer.ShouldBe("db.example,1500");
        h.ViewModel.OpenConsole(Saved(h, "Pg", driver: "postgresql", port: 6432)).StatusServer.ShouldBe("db.example:6432");
        h.ViewModel.OpenConsole(Saved(h, "No port", port: null)).StatusServer.ShouldBe("db.example");
        h.ViewModel.OpenConsole(Saved(h, "Zero port", port: 0)).StatusServer.ShouldBe("db.example");
        new QueryConsoleViewModel(h.Services, Saved(h, "Viewless")).ShowProblemsCommand.Execute(null);
        h.ViewModel.OpenConsole(Saved(h, "Unknown", driver: "nodriver", port: 1)).StatusServer.ShouldBe("db.example:1");
        plain.StatusBarBrush.ShouldBe("#00000000");
    }

    [AvaloniaFact]
    [Feature("EDIT-0230", "EDIT-0199")]
    public void Templates_insert_over_the_selection_and_lines_indent_with_tabs_when_tab_inserts_tabs()
    {
        using var h = new Harness();
        var console = new QueryConsoleViewModel(h.Services, Saved(h, "Bare")) { Text = "SELECT 1" };
        console.SelectionStart = 7;
        console.SelectionLength = 1;
        console.InsertText("2");
        console.SpecifyTemplateValues();
        console.Output[^1].ShouldBe(Dude.App.Localization.Loc.Instance["Templates.NoParameters"]);
        h.Services.Settings.Current.Editor.TabInsertsSpaces = false;
        console.Text = "SELECT 1";
        console.SelectionStart = 0;
        console.SelectionLength = 8;
        console.IndentLines();
        console.Text.ShouldBe("\tSELECT 1");
    }

    [AvaloniaFact]
    [Feature("EDIT-0001")]
    public void A_non_sql_server_console_keeps_its_dialect_and_go_is_no_custom_separator()
    {
        using var h = new Harness();
        var pg = h.ViewModel.OpenConsole(Saved(h, "Pg", driver: "postgresql", port: 5432));
        pg.BatchSeparator = "RUN";
        pg.Dialect.BatchSeparator.ShouldBeNull();
        var ms = h.ViewModel.OpenConsole(Saved(h, "Ms"));
        ms.BatchSeparator = "go";
        ms.Dialect.BatchSeparator.ShouldBe("GO");
    }

    [AvaloniaFact]
    [Feature("CODE-0186", "EDIT-0007")]
    public void Code_insight_stays_out_of_texts_over_the_size_limit_and_sqlcmd_mode_follows_the_console()
    {
        using var h = new Harness();
        var console = new QueryConsoleViewModel(h.Services, Saved(h, "Big")) { Text = "SELECT ABS(1) FROM t;" + new string(' ', 2048) };
        h.Services.Settings.Current.Editor.IntelliSenseMaxKb = 1;
        console.Caret = 11;
        console.ShowParameterInfo();
        console.Signature.ShouldBeNull();
        console.QuickInfoText(8).ShouldBeNull();
        console.Complete().Items.ShouldBeEmpty();
        console.ShowQuickInfo();
        h.Services.Settings.Current.Editor.IntelliSenseMaxKb = 0;
        console.ShowParameterInfo();
        console.Signature.ShouldNotBeNull();
        console.QuickInfoText(8).ShouldNotBeNull();
        console.SqlCmdMode = false;
        ((Dude.Sdk.Dialects.TSqlDialect)console.Dialect).SqlCmdCommands.ShouldBeFalse();
        console.SqlCmdMode = true;
        ((Dude.Sdk.Dialects.TSqlDialect)console.Dialect).SqlCmdCommands.ShouldBeTrue();
    }

    [AvaloniaFact]
    [Feature("EXEC-0147")]
    public void A_group_query_needs_a_folder_and_someone_to_open_it()
    {
        using var h = new Harness();
        var explorer = new ExplorerToolViewModel(h.Services);
        Saved(h, "Member");
        h.Services.DataSources.Save(h.Services.DataSources.All.Single() with { Folder = "Fleet" });
        explorer.Selected = null;
        explorer.QueryGroup();
        explorer.Selected = new FolderNode("Fleet");
        explorer.QueryGroup();
        GroupConsoleRequest? asked = null;
        explorer.GroupConsoleRequested += (_, request) => asked = request;
        explorer.QueryGroup();
        asked.ShouldNotBeNull().Members.Single().Name.ShouldBe("Member");
    }

    [AvaloniaFact]
    [Feature("EXEC-0004")]
    public void History_entries_go_into_no_console_when_none_is_active()
    {
        using var h = new Harness();
        h.Services.History.Add(new Core.History.HistoryEntry { Sql = "SELECT 1;", Origin = "console:x" });
        var history = new HistoryToolViewModel(h.Services);
        history.Refresh();
        history.Selected = history.Entries.Single();
        history.InsertIntoConsole();
        history.ActiveConsole = () => new QueryConsoleViewModel(h.Services, Saved(h, "Idle"));
        history.Selected = null;
        history.InsertIntoConsole();
        history.ThisConsoleOnly = true;
        history.Entries.ShouldBeEmpty();
    }

    [AvaloniaFact]
    [Feature("EDIT-0229", "EDIT-0231")]
    public async Task The_template_explorer_does_nothing_without_a_template_a_console_or_an_answer()
    {
        using var h = new Harness();
        var explorer = new TemplateExplorerToolViewModel(h.Services);
        explorer.Open();
        explorer.Insert();
        explorer.Delete();
        await explorer.NewFolderAsync();
        await explorer.NewTemplateAsync();
        explorer.Selected = explorer.Folders[0].Children[0];
        explorer.Open();
        explorer.Insert();
        explorer.Delete();
        explorer.CanDelete.ShouldBeFalse();
        explorer.ActiveConsole = () => new QueryConsoleViewModel(h.Services, Saved(h, "Bare")) { Text = "  " };
        explorer.AskText = (_, _) => Task.FromResult<string?>(" ");
        await explorer.NewTemplateAsync();
        await explorer.NewFolderAsync();
        explorer.ActiveConsole = () => new QueryConsoleViewModel(h.Services, Saved(h, "Other")) { Text = "SELECT 1" };
        await explorer.NewTemplateAsync();
        explorer.AskText = (_, _) => Task.FromResult<string?>("Table");
        await explorer.NewFolderAsync();
        h.Services.Settings.Current.ScriptTemplates.ShouldBeEmpty();
        h.Services.Settings.Current.ScriptTemplateFolders.ShouldBeEmpty();

        // A template made with a built-in template selected goes into that template's folder.
        explorer.Selected = explorer.Folders[0].Children[0];
        explorer.AskText = (_, _) => Task.FromResult<string?>("Mine");
        await explorer.NewTemplateAsync();
        h.Services.Settings.Current.ScriptTemplates.Single().Folder.ShouldBe(ScriptTemplates.BuiltIn[0].Folder);

        // The same name again (in any case) replaces it; another name, or the same name in another folder, is added.
        explorer.Selected = explorer.Folders[0].Children[0];
        explorer.AskText = (_, _) => Task.FromResult<string?>("MINE");
        await explorer.NewTemplateAsync();
        h.Services.Settings.Current.ScriptTemplates.Single().Name.ShouldBe("MINE");
        explorer.Selected = explorer.Folders[0].Children[0];
        explorer.AskText = (_, _) => Task.FromResult<string?>("Yours");
        await explorer.NewTemplateAsync();
        explorer.Selected = null;
        explorer.AskText = (_, _) => Task.FromResult<string?>("Mine");
        await explorer.NewTemplateAsync();
        h.Services.Settings.Current.ScriptTemplates.Count.ShouldBe(3);
        explorer.Filter = "nothing like this";
        explorer.Folders.ShouldBeEmpty();
    }

    [AvaloniaFact]
    [Feature("EDIT-0204", "EDIT-0200", "EDIT-0059")]
    public void Moving_and_finding_in_the_selection_work_without_an_editor_shown()
    {
        using var h = new Harness();
        var console = new QueryConsoleViewModel(h.Services, Saved(h, "Viewless")) { Text = "SELECT (1) AS a;\nSELECT 2 AS b;" };
        console.GoTo("2:3").ShouldBeTrue();
        console.GoTo("0").ShouldBeFalse();
        console.Caret = 0;
        console.CaretPosition.ShouldBe("1:1");
        console.Caret = 7;
        console.GoToMatchingBracket();
        console.RememberEdit(3);
        console.RememberEdit(20);
        console.NavigateBack();
        console.NavigateForward();
        console.GoToOutput(null);
        console.GoToOutput("no error line");
        console.CaretPosition.ShouldBe("1:8");

        // No editor applies the change: the text is changed directly.
        console.FindInSelection();
        console.SelectionFindText = "select";
        console.FindNextInSelection();
        console.SelectionReplaceText = "select";
        console.ReplaceAllInSelection();
        console.Text.ShouldBe("select (1) AS a;\nselect 2 AS b;");
        console.Output.ShouldContain(Localization.Loc.Instance.Format("Console.Replaced", 2));
    }

    [AvaloniaFact]
    public void Sorting_tabs_without_a_tab_does_nothing()
    {
        using var h = new Harness();
        var f = h.ViewModel.Factory;
        f.CloseAllTabs();
        f.OpenDocuments.ShouldBeEmpty();
        f.SortTabs();
        f.OpenDocuments.ShouldBeEmpty();
    }
}
