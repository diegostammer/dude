using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.VisualTree;
using Dude.App.Localization;
using Dude.App.Services;
using Dude.App.ViewModels;
using Dude.Core.Connections;
using Dude.Core.History;
using Dude.Core.Platform;

namespace Dude.App.Tests;

/// <summary>Productivity features, as a user works them: zen mode, go to line, tab labels and clicks, links, favourites, tab windows, the query log, recovery, data source switching and split view.</summary>
public class ProductivityUiTests
{
    private const RawInputModifiers Ctrl = RawInputModifiers.Control;
    private const RawInputModifiers Shift = RawInputModifiers.Shift;
    private const RawInputModifiers Alt = RawInputModifiers.Alt;

    private static string T(string key) => Loc.Instance[key];

    private static string NewFile(Harness h, string name, string text)
    {
        var file = Path.Combine(h.Root, name);
        File.WriteAllText(file, text);
        return file;
    }

    private static void OpenFile(User u, string path)
    {
        u.Press(PhysicalKey.O, Ctrl | Shift);
        u.SelectAllAndType(path);
        u.Press(PhysicalKey.Enter);
    }

    [AvaloniaFact]
    [Feature("UIUX-0013")]
    public void Zen_mode_leaves_only_the_tabs()
    {
        using var h = new Harness();
        var u = new User(h);
        u.Press(PhysicalKey.Z, Ctrl | Alt);
        h.ViewModel.IsZenMode.ShouldBeTrue();
        u.TryFind<Border>("Header").ShouldBeNull();
        u.TryFind<Border>("StatusBar").ShouldBeNull();
        u.TryFind<Border>("LeftStripeBar").ShouldBeNull();
        h.ViewModel.Factory.IsSidebarVisible("left").ShouldBeFalse();
        h.Screenshot("60-zen-mode");
        u.Press(PhysicalKey.Z, Ctrl | Alt);
        u.Find<Border>("Header").ShouldNotBeNull();
        h.ViewModel.Factory.IsSidebarVisible("left").ShouldBeTrue();
        u.Menu("_View", T("Cmd.ZenMode"));
        h.ViewModel.IsZenMode.ShouldBeTrue();
        h.ViewModel.ShowMenuBar.ShouldBeFalse("zen mode hides the menu bar too");
        u.RunFromPalette(T("Cmd.ZenMode"));
        h.ViewModel.IsZenMode.ShouldBeFalse();
    }

    [AvaloniaFact]
    [Feature("UIUX-0027")]
    public void Go_to_line_moves_the_caret_to_a_line_and_column()
    {
        using var h = new Harness();
        var u = new User(h);
        OpenFile(u, NewFile(h, "lines.sql", "select 1;\nselect 22;\nselect 333;"));
        var file = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<FileDocumentViewModel>();
        u.Press(PhysicalKey.G, Ctrl);
        h.ViewModel.Prompt.Text.ShouldBe("1:1");
        u.SelectAllAndType("2:8");
        u.Press(PhysicalKey.Enter);
        file.CaretIndex.ShouldBe(10 + 7);
        h.Window.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "FileText" && t.DataContext == file).CaretIndex.ShouldBe(17);
        (file.CaretLine, file.CaretColumn).ShouldBe((2, 8));
        u.Menu("_View", T("Cmd.GoToLine"));
        u.SelectAllAndType("99");
        u.Press(PhysicalKey.Enter);
        (file.CaretLine, file.CaretColumn).ShouldBe((3, 1), "a line past the end goes to the last one");
        u.Press(PhysicalKey.G, Ctrl);
        u.SelectAllAndType("not a line");
        u.Press(PhysicalKey.Enter);
        (file.CaretLine, file.CaretColumn).ShouldBe((3, 1));
        u.Press(PhysicalKey.H, Ctrl | Shift);
        u.Press(PhysicalKey.G, Ctrl);
        h.ViewModel.Prompt.IsOpen.ShouldBeFalse("only file tabs have lines to go to");
        h.ViewModel.PromptGoToLine(); // asked for directly with no file tab active
        h.ViewModel.Prompt.IsOpen.ShouldBeFalse();
    }

    [AvaloniaFact]
    [Feature("UIUX-0069", "UIUX-0054", "UIUX-0095")]
    public void Console_and_table_tabs_take_the_label_pattern_and_their_connection_colour()
    {
        using var h = new Harness();
        var u = new User(h);
        h.Services.DataSources.Save(new DataSource { Name = "Warehouse", Host = "db", Database = "stock", Color = "#3FB950" });
        h.ViewModel.Factory.Explorer.Rebuild();
        u.Click(u.TreeRow("Warehouse"));
        u.Press(PhysicalKey.Q, Ctrl | Shift);
        var console = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<QueryConsoleViewModel>();
        console.Title.ShouldBe("Warehouse");
        console.TabColor.ShouldBe("#3FB950");
        u.OpenSettingsPage(T("Settings.Page.Tabs"));
        u.Fill(T("Settings.LabelPattern"), "{title} · {database}");
        console.Title.ShouldBe("Warehouse · stock");
        h.Screenshot("61-tab-label-pattern");
        u.Click(u.TabHeader(h, console));
        u.Menu("_Window", T("Cmd.RenameTab"));
        u.SelectAllAndType("Stock checks");
        u.Press(PhysicalKey.Enter);
        console.Title.ShouldBe("Stock checks", "a tab the user named keeps its name");
        u.OpenSettingsPage(T("Settings.Page.Tabs"));
        u.Fill(T("Settings.LabelPattern"), string.Empty);
        h.Services.Settings.Current.Tabs.LabelPattern.ShouldBe("{title}");
    }

    [AvaloniaFact]
    [Feature("UIUX-0080")]
    public void Middle_and_double_clicks_on_tabs_do_what_the_settings_say_and_open_files_come_back()
    {
        using var h = new Harness();
        var u = new User(h);
        var f = h.ViewModel.Factory;
        var path = NewFile(h, "kept.sql", "select 1;");
        OpenFile(u, path);
        var file = f.ActiveDocument.ShouldBeOfType<FileDocumentViewModel>();
        u.Click(u.TabHeader(h, file), MouseButton.Middle);
        f.OpenDocuments.ShouldNotContain(file);
        u.Press(PhysicalKey.T, Ctrl | Shift);
        u.OpenSettingsPage(T("Settings.Page.Tabs"));
        u.Check(T("Settings.MiddleClickCloses"), false);
        u.Click(u.TabHeader(h, file), MouseButton.Middle);
        f.OpenDocuments.ShouldContain(file);

        // A right click on a tab only opens its menu.
        u.Click(u.TabHeader(h, file), MouseButton.Right);
        u.Press(PhysicalKey.Escape);
        f.OpenDocuments.ShouldContain(file);

        // Between double clicks the user clicks another tab, so each double click starts afresh.
        u.Pick(T("Settings.DoubleClick"), "Pin");
        u.Click(u.TabHeader(h, f.Welcome));
        u.DoubleClickInPlace(u.TabHeader(h, file));
        file.IsPinned.ShouldBeTrue();
        u.Click(u.TabHeader(h, f.Welcome));
        u.DoubleClickInPlace(u.TabHeader(h, file));
        file.IsPinned.ShouldBeFalse();
        u.OpenSettingsPage(T("Settings.Page.Tabs"));
        u.Pick(T("Settings.DoubleClick"), "Duplicate");
        u.Click(u.TabHeader(h, file));
        u.DoubleClickInPlace(u.TabHeader(h, f.Welcome));
        f.OpenDocuments.OfType<WelcomeDocumentViewModel>().Count().ShouldBe(2);
        var second = f.OpenDocuments.OfType<WelcomeDocumentViewModel>().Single(w => w != f.Welcome);
        u.OpenSettingsPage(T("Settings.Page.Tabs"));
        u.Pick(T("Settings.DoubleClick"), "Nothing");
        u.Click(u.TabHeader(h, file));
        u.DoubleClickInPlace(u.TabHeader(h, second));
        f.OpenDocuments.OfType<WelcomeDocumentViewModel>().Count().ShouldBe(2);
        u.OpenSettingsPage(T("Settings.Page.Tabs"));
        u.Pick(T("Settings.DoubleClick"), "Detach");
        u.Click(u.TabHeader(h, second));
        u.DoubleClickInPlace(u.TabHeader(h, file));
        f.Root.Windows.ShouldNotBeNull().Count.ShouldBe(1);
        f.Documents.VisibleDockables!.ShouldNotContain(file, "the tab left for a window of its own");

        // Files open when DUDE closed open again at the next start.
        u.Menu("_File", T("Cmd.Exit"));
        using var again = new AppServices(AppPaths.Resolve(new HostPlatform(), h.Root), new HostPlatform(), "0.1.0-test");
        var windows = ((App)Application.Current!).CreateWindowManager(again);
        var first = windows.OpenStartupWindows();
        ((MainWindowViewModel)first.DataContext!).Factory.OpenDocuments.OfType<FileDocumentViewModel>().Select(d => d.Path).ShouldContain(path);
        foreach (var window in windows.Windows.ToList())
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    [Feature("UIUX-0092", "UIUX-0093")]
    public async Task Links_copy_with_or_without_the_host_and_open_on_the_matching_or_a_chosen_data_source()
    {
        using var h = new Harness();
        var u = new User(h);
        var f = h.ViewModel.Factory;
        var shop = h.Services.DataSources.Save(new DataSource { Name = "Shop", Host = "db1", Port = 5432, Database = "shop" });
        h.Services.DataSources.Save(new DataSource { Name = "Archive", Host = "db9", Database = "old" });
        f.Explorer.Rebuild();
        u.Click(u.TreeRow("Shop"));
        u.Menu("_File", T("Cmd.CopyLink"));
        (await h.Window.Clipboard!.TryGetTextAsync()).ShouldBe("dude://open?kind=datasource&source=Shop&host=db1&port=5432&database=shop");
        // the data source is still selected (a second click would land on its tooltip)
        u.Menu("_File", T("Cmd.CopyLinkNoHost"));
        (await h.Window.Clipboard!.TryGetTextAsync()).ShouldBe("dude://open?kind=datasource&source=Shop&database=shop");

        // A link on the same server opens on the local data source, whatever its name there.
        u.Menu("_File", T("Cmd.OpenLink"));
        u.SelectAllAndType("dude://open?kind=datasource&source=Production&host=db1&port=5432&database=shop");
        u.Press(PhysicalKey.Enter);
        f.Explorer.SelectedSource!.Source.Id.ShouldBe(shop.Id);

        // Without a host the user chooses: the most similar data source comes first, or a new one from the link.
        u.RunFromPalette(T("Cmd.OpenLink"));
        u.SelectAllAndType("dude://open?kind=datasource&source=Archive");
        u.Press(PhysicalKey.Enter);
        h.ViewModel.Palette.QuickListName.ShouldBe(T("Link.Choose"));
        h.ViewModel.Palette.Results.Select(r => r.Title).ShouldBe(["1. Archive", "2. Shop", $"3. {T("Link.NewSource")}"]);
        h.Screenshot("62-open-link-chooser");
        u.Press(PhysicalKey.Digit1);
        f.Explorer.SelectedSource!.Source.Name.ShouldBe("Archive");

        // A new data source from a link without a host is on this computer.
        u.RunFromPalette(T("Cmd.OpenLink"));
        u.SelectAllAndType("dude://open?kind=datasource&source=Archive");
        u.Press(PhysicalKey.Enter);
        u.Press(PhysicalKey.Digit3);
        f.ActiveDocument.ShouldBeOfType<DataSourceEditorViewModel>().Host.ShouldBe("localhost");
        u.RunFromPalette(T("Cmd.OpenLink"));
        u.SelectAllAndType("dude://open?kind=datasource&source=Reports&host=reports.internal&port=6432&database=bi");
        u.Press(PhysicalKey.Enter);
        u.Press(PhysicalKey.Digit3);
        var editor = f.ActiveDocument.ShouldBeOfType<DataSourceEditorViewModel>();
        (editor.Host, editor.Database).ShouldBe(("reports.internal", "bi"));

        u.RunFromPalette(T("Cmd.OpenLink"));
        u.SelectAllAndType("https://example.com");
        u.Press(PhysicalKey.Enter);
        h.Services.Notifications.History[0].Message.ShouldBe(Loc.Instance.Format("Link.Invalid", "https://example.com"));

        // A link to a table, a view, a materialized view or a foreign table opens its rows.
        foreach (var kind in new[] { "table", "view", "materializedview", "foreigntable" })
        {
            u.RunFromPalette(T("Cmd.OpenLink"));
            u.SelectAllAndType($"dude://open?kind={kind}&source=Shop&host=db1&port=5432&database=shop&schema=public&name={kind}_x");
            u.Press(PhysicalKey.Enter);
            f.ActiveDocument.ShouldBeOfType<TableEditorViewModel>().Table.Name.ShouldBe(kind + "_x");
        }

        // A table link without a name, or a link to another kind of object, shows its data source.
        f.Explorer.SelectedSource!.Source.Name.ShouldBe("Archive", "still the one chosen above");
        foreach (var target in new[] { "kind=table", "kind=function&schema=public&name=f" })
        {
            u.RunFromPalette(T("Cmd.OpenLink"));
            u.SelectAllAndType($"dude://open?{target}&source=Shop&host=db1&port=5432&database=shop");
            u.Press(PhysicalKey.Enter);
            f.Explorer.SelectedSource!.Source.Id.ShouldBe(shop.Id, target);
        }
    }

    [AvaloniaFact]
    [Feature("UIUX-0097")]
    public void Favorites_keep_objects_files_and_tool_windows_and_open_with_ctrl_and_a_digit()
    {
        using var h = new Harness();
        var u = new User(h);
        var f = h.ViewModel.Factory;
        h.Services.DataSources.Save(new DataSource { Name = "Shop", Host = "db1" });
        f.Explorer.Rebuild();
        u.Click(u.TreeRow("Shop"));
        u.Press(PhysicalKey.F, Ctrl | Alt);
        var path = NewFile(h, "fav.sql", "select 1;");
        OpenFile(u, path);
        u.Menu("F_avorites", T("Cmd.AddFavorite"));
        u.Press(PhysicalKey.L, Ctrl | Shift);
        u.Press(PhysicalKey.F, Ctrl | Alt);
        u.Press(PhysicalKey.F, Ctrl | Alt); // already a favourite: nothing changes
        h.Services.Settings.Current.Favorites.Select(x => x.Name).ShouldBe(["Shop", "fav.sql", T("Log.Title")]);

        u.Press(PhysicalKey.W, Ctrl);
        u.Press(PhysicalKey.Digit2, Ctrl);
        f.ActiveDocument.ShouldBeOfType<FileDocumentViewModel>().Path.ShouldBe(path);
        f.HideTool(f.LogTool);
        u.Press(PhysicalKey.Digit3, Ctrl);
        f.IsToolVisible(f.LogTool).ShouldBeTrue();
        f.Explorer.Selected = null;
        u.Press(PhysicalKey.Digit1, Ctrl);
        f.Explorer.SelectedSource!.Source.Name.ShouldBe("Shop");
        u.Press(PhysicalKey.Digit9, Ctrl); // no ninth favourite
        h.Services.Settings.Current.Favorites.AddRange(Enumerable.Range(4, 6).Select(i => new Dude.Core.Settings.Favorite { Name = $"Tasks {i}", Target = "tool:tasks" }));
        foreach (var key in new[] { PhysicalKey.Digit4, PhysicalKey.Digit5, PhysicalKey.Digit6, PhysicalKey.Digit7, PhysicalKey.Digit8, PhysicalKey.Digit9 })
        {
            f.HideTool(f.TasksTool);
            u.Press(key, Ctrl);
            f.IsToolVisible(f.TasksTool).ShouldBeTrue();
        }

        h.Services.Settings.Current.Favorites.RemoveRange(3, 6);
        h.Services.Settings.Save();
        u.Click(u.Find<MenuItem>("F_avorites"));
        u.Click(u.Find<MenuItem>(T("Settings.Favorites")));
        h.Screenshot("63-favorites-menu");
        u.Click(u.Find<MenuItem>("_2. fav.sql"));
        f.ActiveDocument.ShouldBeOfType<FileDocumentViewModel>().Path.ShouldBe(path);

        u.DismissToasts();
        u.OpenSettingsPage(T("Settings.Page.Tabs"));
        u.Click(Loc.Instance.Format("Settings.RemoveFavorite", "fav.sql"));
        h.Services.Settings.Current.Favorites.Select(x => x.Name).ShouldBe(["Shop", T("Log.Title")]);
        h.ViewModel.Favorites.Select(x => x.Title).ShouldBe(["_1. Shop", $"_2. {T("Log.Title")}"]);
    }

    [AvaloniaFact]
    [Feature("UIUX-0099", "UIUX-0127", "UIUX-0012")]
    public void New_tabs_open_in_the_chosen_window_and_a_saved_set_of_tabs_opens_at_every_start()
    {
        using var h = new Harness();
        var u = new User(h);
        var windows = h.ViewModel.Windows!;
        var a = h.Services.DataSources.Save(new DataSource { Name = "Alpha", Host = "a" });
        h.Services.DataSources.Save(new DataSource { Name = "Beta", Host = "b" });
        h.ViewModel.Factory.Explorer.Rebuild();

        // One window per data source.
        u.OpenSettingsPage(T("Settings.Page.Tabs"));
        u.Pick(T("Settings.OpenIn"), "DataSourceWindow");
        u.Click(u.TreeRow("Alpha"));
        u.Press(PhysicalKey.Q, Ctrl | Shift);
        windows.Windows.Count.ShouldBe(1, "the first data source opens in this window");
        u.Click(u.TreeRow("Beta"));
        u.Press(PhysicalKey.Q, Ctrl | Shift);
        windows.Windows.Count.ShouldBe(2);
        windows.Active.Factory.OpenDocuments.OfType<QueryConsoleViewModel>().Single().Source.Name.ShouldBe("Beta");
        h.ViewModel.OpenConsole(a);
        windows.Active.ShouldBe(h.ViewModel, "Alpha's window takes Alpha's tabs");
        h.ViewModel.Factory.OpenDocuments.OfType<QueryConsoleViewModel>().Count().ShouldBe(2);

        // Each new tab in a new window; always the main window.
        u.OpenSettingsPage(T("Settings.Page.Tabs"));
        u.Pick(T("Settings.OpenIn"), "NewWindow");
        OpenFile(u, NewFile(h, "own.sql", "select 1;"));
        windows.Windows.Count.ShouldBe(3);
        windows.Active.Factory.OpenDocuments.OfType<FileDocumentViewModel>().ShouldHaveSingleItem();
        h.Window.Activate();
        Harness.Pump();
        u.OpenSettingsPage(T("Settings.Page.Tabs"));
        u.Pick(T("Settings.OpenIn"), "MainWindow");
        windows.Windows[2].Activate();
        windows.Focus((MainWindowViewModel)windows.Windows[2].DataContext!);
        windows.Active.OpenFiles([NewFile(h, "main.sql", "select 2;")]);
        h.ViewModel.Factory.OpenDocuments.OfType<FileDocumentViewModel>().Single().Path.ShouldEndWith("main.sql");
        foreach (var extra in windows.Windows.Skip(1).ToList())
        {
            extra.Close();
        }

        // A saved set of tabs opens at every start instead of the last session.
        h.Window.Activate();
        u.OpenSettingsPage(T("Settings.Page.Startup"));
        u.Click(u.Find<Button>(T("Cmd.SaveStartupTabs")));
        h.Services.Settings.Current.Startup.Tabs.ShouldBe(Dude.Core.Settings.StartupTabs.SavedSet);
        OpenFile(u, NewFile(h, "second.sql", "select 3;"));
        u.Menu("_Window", T("Cmd.SaveStartupTabs"));
        OpenFile(u, NewFile(h, "third.sql", "select 4;"));
        windows.SaveSession();
        var fresh = windows.OpenStartupWindows();
        ((MainWindowViewModel)fresh.DataContext!).Factory.OpenDocuments.OfType<FileDocumentViewModel>().Count().ShouldBe(2, "the saved set had two of the three files");
        fresh.Close();
        u.OpenSettingsPage(T("Settings.Page.Startup"));
        u.Pick(T("Settings.StartupTabs"), "LastSession");
        var last = windows.OpenStartupWindows();
        ((MainWindowViewModel)last.DataContext!).Factory.OpenDocuments.OfType<FileDocumentViewModel>().Count().ShouldBe(3);
        last.Close();
    }

    [AvaloniaFact]
    [Feature("UIUX-0101")]
    public void The_query_log_lists_statements_filters_errors_pauses_and_toggles_columns()
    {
        using var h = new Harness();
        var u = new User(h);
        var history = h.Services.History;
        history.Add(new HistoryEntry { Sql = "select 1", DataSourceName = "Shop", Database = "shop", Duration = TimeSpan.FromMilliseconds(12), Rows = 1 });
        history.Add(new HistoryEntry { Sql = "select *\nfrom missing", DataSourceName = "Shop", Status = RunStatus.Failed, Error = "relation \"missing\" does not exist" });
        u.Press(PhysicalKey.H, Ctrl | Alt | Shift);
        var log = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<QueryLogDocumentViewModel>();
        log.Entries.Select(e => e.Sql).ShouldBe(["select * from missing", "select 1"]);
        h.Screenshot("64-query-log");
        u.Check(T("QueryLog.ErrorsOnly"));
        log.Entries.ShouldHaveSingleItem().Status.ShouldContain("missing");
        u.Check(T("QueryLog.ErrorsOnly"), false);
        u.Check(T("QueryLog.Pause"));
        history.Add(new HistoryEntry { Sql = "select 3" });
        Harness.Pump();
        log.Entries.Count.ShouldBe(2, "paused");
        u.Click(u.Find<Button>($"{T("QueryLog.Refresh")}: {T("QueryLog.Title")}"));
        log.Entries.Count.ShouldBe(3);
        u.Check(T("QueryLog.Pause"), false);
        history.Add(new HistoryEntry { Sql = "select 4" });
        Harness.Pump();
        log.Entries[0].Sql.ShouldBe("select 4");
        u.Check(T("QueryLog.ErrorsOnly"));
        history.Add(new HistoryEntry { Sql = "select 5" });
        Harness.Pump();
        log.Entries.ShouldAllBe(e => e.Failed);
        u.Check(T("QueryLog.ErrorsOnly"), false);

        foreach (var column in new[] { "QueryLog.Date", "QueryLog.Time", "QueryLog.Server", "QueryLog.Database", "QueryLog.Duration", "QueryLog.Rows" })
        {
            u.Check(T(column), false);
        }

        (log.ShowDate, log.ShowTime, log.ShowServer, log.ShowDatabase, log.ShowDuration, log.ShowRows).ShouldBe((false, false, false, false, false, false));
        u.Find<ListBox>(T("QueryLog.Title")).GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == "Shop" && t.IsEffectivelyVisible).ShouldBeFalse();
        u.Check(T("QueryLog.Server"));
        u.Find<ListBox>(T("QueryLog.Title")).GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == "Shop" && t.IsEffectivelyVisible).ShouldBeTrue();
        u.Click(u.Find<ListBox>(T("QueryLog.Title")).GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == "select 4"));
        u.Find<ListBox>(T("QueryLog.Title")).SelectedItem.ShouldBeOfType<QueryLogRow>().Sql.ShouldBe("select 4");
        u.Menu("_View", T("Cmd.QueryLog"));
        h.ViewModel.Factory.OpenDocuments.OfType<QueryLogDocumentViewModel>().ShouldHaveSingleItem();
    }

    [AvaloniaFact]
    [Feature("UIUX-0126")]
    public async Task Unsaved_files_are_kept_and_offered_after_a_crash()
    {
        using var h = new Harness();
        var u = new User(h);
        u.OpenSettingsPage(T("Settings.Page.Language"));
        u.SetNumber(T("Settings.Recovery"), 1);
        u.Press(PhysicalKey.N, Ctrl);
        var file = h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<FileDocumentViewModel>();
        u.Click(h.Window.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "FileText" && t.DataContext == file));
        u.Type("select 'not saved yet';");
        await ExplorerUserExtensions.Until(() => h.ViewModel.Recovery.Load().Count == 1, "the recovery copy", seconds: 10);

        // DUDE "crashes": the next start finds the copy and offers it.
        var restarted = h.ViewModel.Windows!.OpenStartupWindows();
        var notice = h.Services.Notifications.History[0];
        notice.Title.ShouldBe(T("Recovery.Title"));
        h.Screenshot("65-recovery-offered");
        u.Click(u.Find<Button>(T("Recovery.Restore")));
        var restored = ((MainWindowViewModel)restarted.DataContext!).Factory.OpenDocuments.OfType<FileDocumentViewModel>().Single();
        restored.Text.ShouldBe("select 'not saved yet';");
        restored.IsModified.ShouldBeTrue();
        h.ViewModel.Recovery.Load().ShouldBeEmpty();
        restarted.Close();

        // Closing a tab on purpose drops its copy; "Discard" drops them all.
        h.ViewModel.KeepUnsavedTexts();
        h.ViewModel.Recovery.Load().Count.ShouldBe(1);
        u.Click(u.TabHeader(h, file));
        u.Press(PhysicalKey.W, Ctrl);
        h.ViewModel.Recovery.Load().ShouldBeEmpty();
        h.ViewModel.Recovery.Save(new Dude.Core.Text.RecoveredText("x", null, "utf-8", "lost"));
        var again = h.ViewModel.Windows.OpenStartupWindows();
        u.Click(u.Find<Button>(T("Recovery.Discard")));
        h.ViewModel.Recovery.Load().ShouldBeEmpty();
        again.Close();
        u.OpenSettingsPage(T("Settings.Page.Language"));
        u.SetNumber(T("Settings.Recovery"), 0);
        h.Services.Settings.Current.Text.RecoverySeconds.ShouldBe(0);
    }

    [AvaloniaFact]
    [Feature("UIUX-0132")]
    public void Data_sources_are_numbered_and_switched_with_a_digit()
    {
        using var h = new Harness();
        var u = new User(h);
        var f = h.ViewModel.Factory;
        h.Services.DataSources.Save(new DataSource { Name = "Beta", Host = "b" });
        h.Services.DataSources.Save(new DataSource { Name = "Alpha", Host = "a" });
        h.Services.DataSources.Save(new DataSource { Name = "Zulu", Host = "z", Starred = true });
        f.Explorer.Rebuild();
        u.Press(PhysicalKey.D, Ctrl | Alt);
        h.ViewModel.Palette.Results.Select(r => r.Title).ShouldBe(["1. Zulu", "2. Alpha", "3. Beta"]);
        h.Screenshot("66-switch-data-source");
        u.Press(PhysicalKey.Digit2);
        f.Explorer.SelectedSource!.Source.Name.ShouldBe("Alpha");
        u.Press(PhysicalKey.Q, Ctrl | Shift);
        var console = f.ActiveDocument.ShouldBeOfType<QueryConsoleViewModel>();
        u.Press(PhysicalKey.H, Ctrl | Shift);
        u.Menu("_View", T("Cmd.SwitchDataSource"));
        u.Press(PhysicalKey.Digit2);
        f.ActiveDocument.ShouldBe(console, "a data source with a tab switches to its tab");
    }

    [AvaloniaFact]
    [Feature("UIUX-0134", "UIUX-0068")]
    public void Split_view_shows_two_panes_and_commands_act_on_the_active_one()
    {
        using var h = new Harness();
        var u = new User(h);
        var f = h.ViewModel.Factory;
        u.Press(PhysicalKey.Comma, Ctrl);
        u.Press(PhysicalKey.N, Ctrl);
        var file = f.ActiveDocument!;
        u.Press(PhysicalKey.Backslash, Ctrl);
        f.DocumentGroups.Count(g => g.VisibleDockables!.Count > 0).ShouldBe(2);
        h.Screenshot("67-split-view");
        u.Click(u.TabHeader(h, h.ViewModel.Settings));
        u.Press(PhysicalKey.W, Ctrl);
        f.OpenDocuments.ShouldNotContain(h.ViewModel.Settings);
        f.OpenDocuments.ShouldContain(file, "the other pane keeps its tab");
        u.Click(u.TabHeader(h, file));
        u.Press(PhysicalKey.W, Ctrl);
        f.OpenDocuments.ShouldNotContain(file);
        f.OpenDocuments.ShouldContain(f.Welcome);
    }

    [AvaloniaFact]
    [Feature("EXPL-0088", "EXPL-0134", "UIUX-0018")]
    public void Search_everywhere_previews_what_it_found_and_finds_the_workspace_scripts_by_name()
    {
        using var h = new Harness();
        var u = new User(h);
        var dialogs = new FakeFileDialogs();
        h.ViewModel.FileDialogs = dialogs;
        var workspace = Path.Combine(h.Root, "reports");
        Directory.CreateDirectory(Path.Combine(workspace, "monthly"));
        File.WriteAllText(Path.Combine(workspace, "monthly", "revenue.sql"), "select sum(total)\nfrom sales.orders;");
        File.WriteAllText(Path.Combine(workspace, "notes.txt"), "not a script");
        dialogs.Folders.Enqueue(workspace);
        u.Press(PhysicalKey.O, Ctrl);
        u.DismissToasts();

        u.Press(PhysicalKey.K, Ctrl);
        u.Type("revenue");
        var hit = h.ViewModel.Palette.Results[0];
        hit.Kind.ShouldBe(Dude.Core.Search.SearchResultKind.File);
        hit.Detail.ShouldBe(Path.Combine("monthly", "revenue.sql"));
        u.Find<Border>("PalettePreview").IsVisible.ShouldBeTrue();
        h.ViewModel.Palette.Preview.ShouldBe("select sum(total)" + Environment.NewLine + "from sales.orders;");
        h.Screenshot("68-search-preview");
        u.Press(PhysicalKey.Enter);
        h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<FileDocumentViewModel>().Path.ShouldBe(Path.Combine(workspace, "monthly", "revenue.sql"));

        u.Press(PhysicalKey.K, Ctrl);
        u.Type("zoom");
        h.ViewModel.Palette.Preview.ShouldNotBeNull();
        var first = h.ViewModel.Palette.Preview;
        u.Press(PhysicalKey.ArrowDown);
        h.ViewModel.Palette.Preview.ShouldNotBe(first);
        u.Type("qqqqqq");
        h.ViewModel.Palette.Preview.ShouldBeNull();
        u.TryFind<Border>("PalettePreview").ShouldBeNull();
        u.Press(PhysicalKey.Escape);
    }
}
