using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using Dock.Model.Core;
using Dude.App.Controls;
using Dude.App.Localization;
using Dude.App.Services;
using Dude.App.ViewModels;
using Dude.App.Views;
using Dude.Core.Commands;
using Dude.Core.Connections;
using Dude.Core.Settings;

namespace Dude.App.Tests;

/// <summary>The remaining paths of the shell's code: empty windows, missing listeners, unknown ids and odd input.</summary>
public class ShellCoverageTests
{
    private static string T(string key) => Loc.Instance[key];

    [AvaloniaFact]
    public void Tab_operations_on_a_window_without_tabs_or_listeners_do_nothing()
    {
        using var h = new Harness();
        var f = new DockFactory(h.Services);
        f.InitLayout(f.CreateLayout());
        h.Services.Settings.Current.Tabs.ClosedTabHistory = 0; // closed tabs are not remembered
        f.CloseAllTabs();
        f.ActiveDocument.ShouldBeNull();
        f.CloseTab();
        f.CloseOtherTabs();
        f.CloseTabsToRight();
        f.ReopenClosedTab().ShouldBeNull();
        h.Services.Settings.Current.Tabs.ClosedTabHistory = 20;
        f.TogglePin();
        f.DuplicateTab().ShouldBeNull();
        f.RenameTab("x");
        f.CycleTab(1);
        f.MoveTab(1);
        f.Split(DockOperation.Right);
        f.Float();

        // Without a document creator nothing can be duplicated or restored; a lone tab cannot be split.
        f.Show(f.Welcome);
        f.DuplicateTab(f.Welcome).ShouldBeNull();
        f.Split(DockOperation.Right, f.Welcome);
        f.DocumentGroups.Count(g => g.VisibleDockables!.Count > 0).ShouldBe(1);
        f.RenameTab("   ", f.Welcome);
        f.Welcome.CustomTitle.ShouldBeNull();
        f.RestoreSession(new WindowSession { Documents = [new DocumentSession { Kind = "console", Id = "console:x" }, new DocumentSession { Kind = WelcomeDocumentViewModel.KindName, Id = "welcome" }] });
        f.OpenDocuments.ShouldBe([f.Welcome]);

        // Tools: toggled, hidden twice, cycled without listeners.
        f.ToggleTool(f.LogTool);
        f.HideTool(f.LogTool);
        f.HideTool(f.LogTool);
        f.ToggleSidebar("bottom");
        f.ToggleSidebar("bottom");
        f.CyclePane(1).ShouldNotBeNull();
        f.CloseTab(f.Welcome);
        f.ClosedTabs.ShouldContain(f.Welcome);
    }

    [AvaloniaFact]
    public void Welcome_and_log_view_models_work_on_their_own()
    {
        using var h = new Harness();
        var welcome = new WelcomeDocumentViewModel(h.Services);
        welcome.OpenRecentWorkspaceCommand.Execute("/nowhere"); // nobody listens: nothing happens
        var logger = h.Services.LoggerFactory.CreateLogger("x");
        for (var i = 0; i < 2005; i++)
        {
            Microsoft.Extensions.Logging.LoggerExtensions.LogWarning(logger, "line {Number}", i);
        }

        Microsoft.Extensions.Logging.LoggerExtensions.LogWarning(logger, "kept");
        var log = new LogToolViewModel(h.Services.Logs, h.Services.ClientEvents);
        log.Entries.ShouldContain(e => e.Message == "kept");
        log.Entries.Count.ShouldBe(2000, "the window keeps the latest 2000");
        log.Shown.ShouldBe(log.Entries);
    }

    [AvaloniaFact]
    public void Every_kind_of_tab_is_created_again_from_its_id_or_skipped_when_its_data_source_is_gone()
    {
        using var h = new Harness();
        var vm = h.ViewModel;
        var source = h.Services.DataSources.Save(new DataSource { Name = "Kinds", Host = "k" });
        var id = source.Id.ToString("N");
        vm.CreateDocument(SettingsDocumentViewModel.KindName, SettingsDocumentViewModel.KindName).ShouldBe(vm.Settings);
        vm.CreateDocument(SettingsDocumentViewModel.KindName, "settings-2").ShouldBeOfType<SettingsDocumentViewModel>().ShouldNotBe(vm.Settings);
        vm.CreateDocument(DataSourceEditorViewModel.KindName, $"datasource:{id}").ShouldBeOfType<DataSourceEditorViewModel>();
        vm.CreateDocument(QueryConsoleViewModel.KindName, $"console:{id}:x").ShouldBeOfType<QueryConsoleViewModel>();
        vm.CreateDocument(QueryLogDocumentViewModel.KindName, "queryLog").ShouldBeOfType<QueryLogDocumentViewModel>();
        vm.CreateDocument(TableEditorViewModel.KindName, TableEditorViewModel.NewId(source, new Sdk.Editing.TableRef("s", "t"))).ShouldBeOfType<TableEditorViewModel>();
        vm.CreateDocument(TableEditorViewModel.KindName, $"table:{id}").ShouldBeNull();
        vm.CreateDocument(ConnectionProfilesViewModel.KindName, "profiles").ShouldBeOfType<ConnectionProfilesViewModel>();
        vm.CreateDocument(DefinitionDocumentViewModel.KindName, $"ddl:{id}:x").ShouldBeOfType<DefinitionDocumentViewModel>();
        vm.CreateDocument(SessionsDocumentViewModel.KindName, $"sessions:{id}:x").ShouldBeOfType<SessionsDocumentViewModel>();
        vm.CreateDocument(ServerDashboardViewModel.KindName, $"dashboard:{id}:x").ShouldBeOfType<ServerDashboardViewModel>();
        foreach (var kind in new[] { DataSourceEditorViewModel.KindName, QueryConsoleViewModel.KindName, TableEditorViewModel.KindName, DefinitionDocumentViewModel.KindName, SessionsDocumentViewModel.KindName, ServerDashboardViewModel.KindName })
        {
            vm.CreateDocument(kind, $"{kind}:{Guid.NewGuid():N}:x").ShouldBeNull(kind);
            vm.CreateDocument(kind, $"{kind}:not-a-guid").ShouldBeNull(kind);
            vm.CreateDocument(kind, kind).ShouldBeNull(kind);
        }
    }

    [AvaloniaFact]
    public void A_window_model_without_a_window_raises_nothing_and_shows_tools_out_of_focus_mode()
    {
        using var h = new Harness();
        var lone = new MainWindowViewModel(h.Services);
        lone.RequestFullScreen();
        lone.RequestMenu();
        lone.RequestContextMenu();
        lone.CopyToClipboard("x");
        lone.NewWindow();
        lone.RequestExit();
        lone.RequestClose();
        lone.ToggleFocusMode();
        lone.ShowTool("log");
        lone.IsFocusMode.ShouldBeFalse("showing a tool ends focus mode");
        lone.ShowTool("notifications");
        lone.UnreadCount.ShouldBe(0);
        lone.Settings.SaveStartupTabs();
        lone.OpenFiles([Path.Combine(h.Root, "folder-for-a-lone-window")]);
        h.Services.Settings.Current.Shortcuts[CommandIds.SearchEverywhere] = [];
        lone.SearchShortcut.ShouldBeEmpty();

        // Presentation overlay without a shortcut.
        h.Services.Settings.Current.Presentation.ShowActionOverlay = true;
        h.Services.Commands.Register(new CommandDefinition("test.noShortcut", "No shortcut", "Test", () => { }));
        h.Services.Commands.TryExecute("test.noShortcut");
        h.ViewModel.ActionOverlay.ShouldBe("No shortcut");
    }

    [AvaloniaFact]
    public async Task Productivity_edges_unknown_links_kinds_targets_and_favourites()
    {
        using var h = new Harness();
        var vm = h.ViewModel;
        var source = h.Services.DataSources.Save(new DataSource { Name = "Edge", Host = "edge", Database = "db" });
        vm.Factory.Explorer.Rebuild();

        // Nothing selected and no data source tab: no link, nothing to copy or keep.
        vm.Factory.Explorer.Selected = null;
        vm.Factory.Show(vm.Factory.Explorer);
        vm.CurrentLink().ShouldBeNull();
        vm.CopyLink(includeHost: true);
        vm.Factory.Show(vm.Factory.Welcome);
        vm.CurrentLink().ShouldBeNull();
        vm.AddFavorite();
        h.Services.Settings.Current.Favorites.ShouldBeEmpty();
        vm.OpenFavorite(0).ShouldBeFalse();

        // A console's link is its data source's; a link to a table opens the table, others reveal the data source.
        var console = vm.OpenConsole(source);
        vm.CurrentLink().ShouldBe(ObjectLink.For(source));
        vm.OpenLink(new ObjectLink("view", "Edge") { Host = "edge", Schema = "s", Name = "v" }.ToUri());
        vm.Factory.ActiveDocument.ShouldBeOfType<TableEditorViewModel>().Table.Name.ShouldBe("v");
        vm.OpenLink(new ObjectLink("table", "Edge") { Host = "edge" }.ToUri());
        vm.Factory.Explorer.SelectedSource!.Source.Id.ShouldBe(source.Id);

        // Favourites: a file of a folder that is gone, more than nine of them.
        h.Services.Settings.Current.Favorites = [.. Enumerable.Range(1, 10).Select(i => new Favorite { Name = $"F{i}", Target = "tool:log" })];
        h.Services.Settings.Save();
        vm.Favorites.Count.ShouldBe(10);
        vm.Favorites[9].Title.ShouldBe("F10");
        vm.Favorites[9].Gesture.ShouldBeEmpty();
        vm.OpenFavorite(10).ShouldBeTrue();
        vm.OpenFavorite(11).ShouldBeFalse();

        // Tab targets: a data source window with nothing of it open elsewhere opens a new one.
        h.Services.Settings.Current.Tabs.OpenIn = TabTarget.DataSourceWindow;
        var other = h.Services.DataSources.Save(new DataSource { Name = "Other", Host = "o" });
        vm.OpenConsole(other);
        vm.Windows!.Windows.Count.ShouldBe(2);
        vm.OpenFiles([Path.Combine(h.Root, "nothing.sql")]);
        h.Services.Settings.Current.Tabs.OpenIn = TabTarget.CurrentWindow;
        vm.Windows.Windows[1].Close();
        console.Source.ShouldBe(source);

        // Recovery: texts of files whose path is gone come back as new files; unchanged tabs keep no copy.
        vm.RestoreUnsavedTexts([new Dude.Core.Text.RecoveredText("gone", Path.Combine(h.Root, "gone.sql"), "utf-8", "lost")]);
        vm.Factory.ActiveDocument.ShouldBeOfType<FileDocumentViewModel>().Path.ShouldBeNull();
        var saved = Path.Combine(h.Root, "saved.sql");
        File.WriteAllText(saved, "x");
        vm.OpenFiles([saved]);
        vm.KeepUnsavedTexts();
        vm.Recovery.Load().Select(r => r.Id).ShouldBe(["gone"]);
        await Task.CompletedTask;
    }

    [AvaloniaFact]
    public void Settings_view_model_edges()
    {
        using var h = new Harness();
        var s = h.ViewModel.Settings;
        s.RestoreState(new Dictionary<string, string>());
        s.NewThemeName = "  ";
        s.CreateTheme();
        h.Services.Settings.Current.Appearance.CustomThemeFile.ShouldNotBeNull().ShouldEndWith(".dude-theme.json");
        s.DuplicateTheme(); // no name: nothing
        s.RenameTheme();
        s.ThemeBase = null!;
        s.ThemeAuthor = " ";
        s.ThemeAuthor.ShouldBeEmpty();
        s.CustomThemeFile = null;
        s.ThemeBase = "dark"; // no theme selected: nothing
        s.ThemeAuthor = "x";
        s.ThemeBase.ShouldBe("light");
        s.DuplicateTheme();
        s.RenameTheme();
        s.ConfirmDeleteThemeCommand.Execute(null); // no theme: nothing to ask
        h.ViewModel.Confirm.IsOpen.ShouldBeFalse();
        h.Services.Settings.Current.QuickLists = [new QuickList { Name = "Q", CommandIds = ["view.log"], Shortcut = "Ctrl+Alt+Q" }, new QuickList { Name = "R" }];
        s.RefreshQuickLists();
        s.QuickLists.Select(q => q.Shortcut).ShouldBe(["Ctrl+Alt+Q", string.Empty]);
        s.RuntimeCurrent.ShouldNotBeEmpty();
        var lone = new SettingsDocumentViewModel(h.Services, new MainWindowViewModel(h.Services), "settings-lone");
        lone.SaveQuickLists();
        lone.AccentColor = "#123456";
    }

    [AvaloniaFact]
    public void Popups_switcher_and_palette_edges()
    {
        using var h = new Harness();
        var vm = h.ViewModel;
        var switcher = vm.Switcher;
        switcher.OpenOrNext();
        switcher.Move(1);
        switcher.Cancel();

        // A prompt replaced by another one, and accepted with nobody listening.
        var asked = vm.Prompt.AskAsync("first", "a");
        vm.Prompt.Open("second", "b", _ => { });
        asked.IsCompleted.ShouldBeTrue();
        vm.Prompt.Cancel();
        var bare = new PromptViewModel();
        bare.Open("t", "x", null!);
        bare.Accept();
        bare.Browse();

        // A confirmation asked twice, answered with nobody waiting; without settings no "Don't ask again".
        var first = vm.Confirm.AskAsync("a", "b");
        _ = vm.Confirm.AskAsync("c", "d");
        first.Result.ShouldBeFalse();
        vm.Confirm.Yes();
        var plain = new ConfirmViewModel();
        plain.AskAsync("a", "b", "id");
        plain.CanSuppress.ShouldBeFalse();
        plain.Suppress = true;
        plain.Yes();
        plain.No();

        // The colour picker opened twice, closed with nobody waiting.
        var picker = new AppearanceViewModel();
        var firstPick = picker.AskAsync("a", null, null);
        _ = picker.AskAsync("b", "#112233", "Folder");
        firstPick.Result.ShouldBeNull();
        picker.Cancel();
        picker.Cancel();
        AppearanceViewModel.IsHex(null).ShouldBeTrue();

        // Stripe tooltips with and without a shortcut.
        h.Services.Settings.Current.Shortcuts[CommandIds.ShowLog] = [];
        vm.LeftBottomStripe[0].ToolTip.ShouldBe(T("Log.Title"));

        // A palette without a limit, with no results for its query.
        var palette = new CommandPaletteViewModel(h.Services.Search);
        palette.Open(PaletteMode.Actions);
        palette.Query = "zzzzzz-nothing";
        palette.SelectedIndex.ShouldBe(-1);
        palette.Results.ShouldBeEmpty();
    }

    [AvaloniaFact]
    public void Theme_files_may_set_any_resource_and_the_window_handles_odd_keys_and_drops()
    {
        using var h = new Harness();
        var u = new User(h);
        var theme = Path.Combine(h.Services.Paths.Themes, "raw.dude-theme.json");
        File.WriteAllText(theme, """{ "name": "Raw", "base": "light", "colors": { "DudeHoverBrush": "#202020", "DudeAccentColor": "#336699" } }""");
        h.Services.Settings.Current.Appearance.CustomThemeFile = theme;
        ThemeService.Apply(Application.Current!, h.Services.Settings.Current.Appearance).ShouldBeNull();
        Application.Current!.Resources["DudeAccentColor"].ShouldBe(Avalonia.Media.Color.Parse("#E8743B"));
        h.Services.Settings.Current.Appearance.CustomThemeFile = null;
        ThemeService.Apply(Application.Current!, h.Services.Settings.Current.Appearance);
        new Icon { StrokeWidth = 3 }.StrokeWidth.ShouldBe(3);

        // Keys the palette, prompt and switcher ignore; Ctrl released with the switcher closed; the right Ctrl key.
        u.Press(PhysicalKey.K, RawInputModifiers.Control);
        u.Press(PhysicalKey.Digit1);
        u.Press(PhysicalKey.PageDown);
        u.Press(PhysicalKey.Escape);
        h.ViewModel.Palette.IsOpen.ShouldBeFalse();
        u.Press(PhysicalKey.O, RawInputModifiers.Control | RawInputModifiers.Shift);
        u.SelectAllAndType("/definitely/not/here/");
        u.Press(PhysicalKey.PageDown);
        u.Press(PhysicalKey.Tab);
        u.Click(u.Find<Button>(T("Common.Cancel")));
        h.ViewModel.Prompt.IsOpen.ShouldBeFalse();
        u.Press(PhysicalKey.Comma, RawInputModifiers.Control);
        h.Window.KeyReleaseQwerty(PhysicalKey.ControlLeft, RawInputModifiers.None);
        u.Press(PhysicalKey.Tab, RawInputModifiers.Control);
        h.Window.KeyReleaseQwerty(PhysicalKey.A, RawInputModifiers.Control);
        h.ViewModel.Switcher.IsOpen.ShouldBeTrue();
        h.Window.KeyReleaseQwerty(PhysicalKey.ControlRight, RawInputModifiers.None);
        Harness.Pump();
        h.ViewModel.Switcher.IsOpen.ShouldBeFalse();

        // A right click on a tab opens its menu, not a double-click action; text dropped on the window is ignored.
        u.Click(u.TabHeader(h, h.ViewModel.Factory.Welcome), MouseButton.Right);
        var text = new DataTransfer();
        text.Add(DataTransferItem.CreateText("just text"));
        foreach (var step in new[] { RawDragEventType.DragEnter, RawDragEventType.DragOver, RawDragEventType.Drop })
        {
            h.Window.DragDrop(new Point(600, 400), step, text, DragDropEffects.Copy, RawInputModifiers.None);
        }

        Harness.Pump();
        h.ViewModel.Factory.OpenDocuments.OfType<FileDocumentViewModel>().ShouldBeEmpty();
        new ViewLocator().Match(null).ShouldBeFalse();
        new ViewLocator().Build("not a view model").ShouldBeNull();
        Converters.EnumEquals.ConvertBack(false, typeof(object), PaletteMode.All, System.Globalization.CultureInfo.InvariantCulture)
            .ShouldBe(Avalonia.Data.BindingOperations.DoNothing);

        // A file that is not an image shows no picture.
        var notImage = Path.Combine(h.Root, "not-an-image.png");
        File.WriteAllText(notImage, "plain text");
        Converters.PathToBitmap.Convert(notImage, typeof(object), null, System.Globalization.CultureInfo.InvariantCulture).ShouldBeNull();
    }

    [AvaloniaFact]
    public void A_corrupt_settings_file_is_reported_after_start()
    {
        using var h = new Harness(paths: p =>
        {
            Directory.CreateDirectory(p.Config);
            File.WriteAllText(p.SettingsFile, "{ not json");
            return p;
        });
        h.Services.StartupMessage.ShouldNotBeNull();
        h.Services.Notifications.History.ShouldContain(n => n.Message == h.Services.StartupMessage);
    }

    [AvaloniaFact]
    public void The_query_log_restores_its_filter_and_window_manager_edges()
    {
        using var h = new Harness();
        var log = new QueryLogDocumentViewModel(h.Services);
        log.RestoreState(new Dictionary<string, string> { ["errorsOnly"] = "1" });
        log.CaptureState()["errorsOnly"].ShouldBe("1");
        log.RestoreState(new Dictionary<string, string>());
        log.CaptureState()["errorsOnly"].ShouldBe("0");
        new QueryLogRow(new Dude.Core.History.HistoryEntry { Sql = "x" }).Status.ShouldBe("Succeeded");

        var windows = h.ViewModel.Windows!;
        var lonely = new MainWindowViewModel(h.Services);
        windows.Focus(lonely); // not one of its windows: nothing to bring forward
        windows.Active.ShouldBe(lonely);
        windows.Focus(h.ViewModel);
        windows.Open(new WindowSession { Width = 0, Height = 600, X = 10 }, show: false).Close();
        windows.Open(new WindowSession { Width = 800, Height = 0, Y = 10 }, show: false).Close();
        using var fresh = new AppServices(Dude.Core.Platform.AppPaths.Resolve(new Dude.Core.Platform.HostPlatform(), Path.Combine(h.Root, "fresh")), new Dude.Core.Platform.HostPlatform(), "0.1.0-test");
        var manager = new WindowManager((App)Application.Current!, fresh);
        Should.Throw<InvalidOperationException>(() => manager.Active);
    }
}

public class AppStartTests
{
    [AvaloniaFact]
    public void The_application_starts_without_command_line_options_or_without_light_edit()
    {
        var root = Path.Combine(Path.GetTempPath(), "dude-ui-tests", Guid.NewGuid().ToString("N"));
        var platform = new Dude.Core.Platform.HostPlatform();
        try
        {
            foreach (var options in new[] { null, new Dude.Core.Cli.CommandLineOptions() })
            {
                using var services = new AppServices(Dude.Core.Platform.AppPaths.Resolve(platform, Path.Combine(root, Guid.NewGuid().ToString("N"))), platform, "0.1.0-test");
                App.StartupOptions = options;
                var window = ((App)Application.Current!).Start(services, _ => { }, () => { });
                ((MainWindowViewModel)window.DataContext!).IsLightEdit.ShouldBeFalse();
                window.Close();
            }
        }
        finally
        {
            App.StartupOptions = null;
            Localization.Loc.Instance.SetLanguage("en");
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [AvaloniaFact]
    public async Task The_application_starts_its_windows_opens_the_command_line_and_takes_a_screenshot()
    {
        var root = Path.Combine(Path.GetTempPath(), "dude-ui-tests", Guid.NewGuid().ToString("N"));
        var platform = new Dude.Core.Platform.HostPlatform();
        using var services = new AppServices(Dude.Core.Platform.AppPaths.Resolve(platform, root), platform, "0.1.0-test");
        var shot = Path.Combine(root, "shot.png");
        Directory.CreateDirectory(root);
        var light = Path.Combine(root, "light.sql");
        File.WriteAllText(light, "select 1;");
        App.StartupOptions = new Dude.Core.Cli.CommandLineOptions { Workspace = Path.Combine(root, "ws"), LightEdit = light };
        App.ScreenshotFile = shot;
        try
        {
            Window? main = null;
            var stopped = false;
            var window = ((App)Application.Current!).Start(services, w => main = w, () => stopped = true);
            main.ShouldBe(window);
            App.Windows.ShouldNotBeNull().Windows.ShouldContain(window);
            services.Workspaces.Current.ShouldNotBeNull().Name.ShouldBe("ws");
            ((MainWindowViewModel)window.DataContext!).IsLightEdit.ShouldBeTrue(); // "dude --light-edit light.sql"
            window.Show();
            await ExplorerUserExtensions.Until(() => stopped, "the screenshot", seconds: 10);
            File.Exists(shot).ShouldBeTrue();
            window.Close();
            Should.Throw<ArgumentNullException>(() => ((App)Application.Current!).Start(services, null!, () => { }));
            Should.Throw<ArgumentNullException>(() => ((App)Application.Current!).Start(services, _ => { }, null!));
        }
        finally
        {
            App.StartupOptions = null;
            App.ScreenshotFile = null;
            Localization.Loc.Instance.SetLanguage("en");
        }
    }
}

public class ShellCoverageMoreTests
{
    [AvaloniaFact]
    public void Languages_files_panes_recovery_and_targets_at_their_edges()
    {
        using var h = new Harness();
        var vm = h.ViewModel;
        Loc.Instance.Resolve(null).ShouldNotBeEmpty();
        Loc.Instance.Resolve(" ").ShouldNotBeEmpty();
        Loc.Instance.Resolve("SYSTEM").ShouldNotBeEmpty();
        Loc.Instance.MissingKeys("xx").ShouldNotBeEmpty();
        Loc.Instance.ExtraKeys("xx").ShouldBeEmpty();
        Loc.Instance.Raw("xx", "Common.Ok").ShouldBeNull();
        SettingsDocumentViewModel.GcName(server: true).ShouldBe("Server");
        SettingsDocumentViewModel.GcName(server: false).ShouldBe("Workstation");

        // A restored file tab reopens with its saved encoding.
        var file = Path.Combine(h.Root, "cp.sql");
        Dude.Core.Text.TextEncodings.WriteAllText(file, "Привет", "windows-1251", writeBom: false);
        var doc = new FileDocumentViewModel("f", file);
        doc.RestoreState(new Dictionary<string, string> { ["encoding"] = "windows-1251" });
        doc.Text.ShouldBe("Привет");
        doc.RestoreState(new Dictionary<string, string> { ["encoding"] = "windows-1251" });

        // Without a window manager a file opens here; with "one window per data source" a file opens in the current one.
        var lone = new MainWindowViewModel(h.Services);
        lone.OpenFiles([file]);
        lone.Factory.OpenDocuments.OfType<FileDocumentViewModel>().ShouldHaveSingleItem();
        h.Services.Settings.Current.Tabs.OpenIn = Dude.Core.Settings.TabTarget.DataSourceWindow;
        vm.OpenFiles([file]);
        vm.Windows!.Windows.Count.ShouldBe(1);
        h.Services.Settings.Current.Tabs.OpenIn = Dude.Core.Settings.TabTarget.CurrentWindow;

        // Recovered texts of a saved file reopen that file.
        var kept = Path.Combine(h.Root, "kept.sql");
        File.WriteAllText(kept, "old");
        vm.RestoreUnsavedTexts([new Dude.Core.Text.RecoveredText("r1", kept, "utf-8", "changed"), new Dude.Core.Text.RecoveredText("r2", null, "utf-8", "new")]);
        vm.Factory.OpenDocuments.OfType<FileDocumentViewModel>().Single(d => d.Id == "r1").Text.ShouldBe("changed");
        vm.Factory.OpenDocuments.OfType<FileDocumentViewModel>().Single(d => d.Id == "r2").Path.ShouldBeNull();
        Should.Throw<ArgumentNullException>(() => vm.RestoreUnsavedTexts(null!));

        // A pane without an active tab or tool: the next pane starts at its first one.
        vm.Factory.Show(vm.Factory.LogTool);
        vm.Factory.Show(vm.Factory.Explorer);
        vm.Factory.BottomDock.ActiveDockable = null;
        for (var i = 0; i < 5; i++)
        {
            vm.Factory.CyclePane(1);
        }

        // A folder that cannot be read has no completions (POSIX permissions; Windows has no such mode).
        if (!OperatingSystem.IsWindows())
        {
            var locked = Path.Combine(h.Root, "locked");
            Directory.CreateDirectory(locked);
            File.SetUnixFileMode(locked, UnixFileMode.None);
            try
            {
                vm.CompletePath(locked + Path.DirectorySeparatorChar).ShouldBeEmpty();
            }
            finally
            {
                File.SetUnixFileMode(locked, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
        }

        vm.Windows.Open(new WindowSession { Height = 500 }, show: false).Close();
    }

    [AvaloniaFact]
    public void Quick_list_digits_with_a_query_or_out_of_range_and_other_keys_in_popups()
    {
        using var h = new Harness();
        var u = new User(h);
        h.Services.Settings.Current.QuickLists = [new QuickList { Name = "One", CommandIds = [CommandIds.ZoomIn, CommandIds.ZoomOut] }];
        u.Press(PhysicalKey.Q, RawInputModifiers.Control);
        h.ViewModel.Palette.IsQuickList.ShouldBeTrue();
        u.Press(PhysicalKey.Digit0);
        u.Press(PhysicalKey.Digit9);
        h.ViewModel.Palette.IsOpen.ShouldBeTrue("there is no ninth entry");
        u.Type("z");
        u.Press(PhysicalKey.Digit1);
        h.ViewModel.Palette.IsOpen.ShouldBeTrue("with a query, digits are typed");
        u.Press(PhysicalKey.Escape);
        h.Services.Settings.Current.Appearance.Zoom.ShouldBe(1.0);
        u.Press(PhysicalKey.Tab, RawInputModifiers.Control);
        u.Press(PhysicalKey.Tab, RawInputModifiers.Control | RawInputModifiers.Shift);
        u.Press(PhysicalKey.Tab, RawInputModifiers.Control);
        h.Window.KeyReleaseQwerty(PhysicalKey.ShiftLeft, RawInputModifiers.Control);
        h.ViewModel.Switcher.IsOpen.ShouldBeTrue();
        u.Press(PhysicalKey.Escape);
    }
}

public class ShellCoverageLastTests
{
    [AvaloniaFact]
    public void Every_remaining_tab_kind_object_preview_and_found_object_edge()
    {
        using var h = new Harness();
        var vm = h.ViewModel;
        var source = h.Services.DataSources.Save(new DataSource { Name = "Last", Host = "l" });
        var id = source.Id.ToString("N");
        foreach (var kind in new[] { FindInDataViewModel.KindName, SchemaScopeViewModel.KindName, RolesViewModel.KindName, HealthViewModel.KindName, PrivilegesViewModel.KindName })
        {
            vm.CreateDocument(kind, $"{kind}:{id}:x").ShouldNotBeNull(kind);
            vm.CreateDocument(kind, $"{kind}:{Guid.NewGuid():N}:x").ShouldBeNull(kind);
        }

        vm.CreateDocument(FindObjectsViewModel.KindName, "find").ShouldNotBeNull();
        vm.CreateDocument(ColumnUsagesViewModel.KindName, "usages").ShouldBeNull();
        var health = vm.CreateDocument(HealthViewModel.KindName, $"{HealthViewModel.KindName}:{id}:y")!;
        vm.Factory.OpenDocument(health);
        vm.Factory.CloseTab(health);

        // Previews of objects with and without a comment and a row estimate.
        var table = new Sdk.Metadata.DbObject(Sdk.Metadata.ObjectKind.Table, "orders") { Comment = "all orders", RowEstimate = 12 };
        table.Add(new Sdk.Metadata.DbObject(Sdk.Metadata.ObjectKind.Column, "id") { Column = new Sdk.Metadata.ColumnDetails("int", false, 1) });
        table.Add(new Sdk.Metadata.DbObject(Sdk.Metadata.ObjectKind.Index, "orders_pkey"));
        MainWindowViewModel.ObjectPreview(table, "Table").ShouldBe(string.Join(Environment.NewLine, "orders (Table)", "all orders", Loc.Instance.Format("Explorer.Rows", 12L), "  id  int"));
        MainWindowViewModel.ObjectPreview(new Sdk.Metadata.DbObject(Sdk.Metadata.ObjectKind.Function, "f"), "Function").ShouldBe("f (Function)");

        // Found objects: a table outside any schema opens; anything not in the tree selects its data source.
        vm.Factory.Explorer.Rebuild();
        var node = vm.Factory.Explorer.Roots.OfType<DataSourceNode>().Single();
        vm.OpenFound(node, new Sdk.Metadata.DbObject(Sdk.Metadata.ObjectKind.Table, "loose"));
        vm.Factory.ActiveDocument.ShouldBeOfType<TableEditorViewModel>().Table.Schema.ShouldBeNull();
        vm.OpenFound(node, new Sdk.Metadata.DbObject(Sdk.Metadata.ObjectKind.Sequence, "seq"));
        vm.Factory.Explorer.Selected.ShouldBe(node);

        // Explorer objects outside a schema, and objects that are not tables.
        var loose = new ObjectNode(node, null, new Sdk.Metadata.DbObject(Sdk.Metadata.ObjectKind.View, "v"));
        vm.OpenObject(loose);
        vm.QueryObject(loose);
        var function = new ObjectNode(node, null, new Sdk.Metadata.DbObject(Sdk.Metadata.ObjectKind.Function, "fn"));
        var before = vm.Factory.OpenDocuments.Count;
        vm.OpenObject(function);
        vm.QueryObject(function);
        vm.Factory.OpenDocuments.Count.ShouldBe(before);

        // A console of a data source that is not in the explorer has no metadata to complete from.
        var hidden = h.Services.DataSources.Save(new DataSource { Name = "Hidden", Host = "h" });
        vm.OpenConsole(hidden).Complete().ShouldNotBeNull();

        // Settings: an SSH secret without a hop number; languages fall back to English, then to the key.
        h.Services.Secrets.Set($"datasource:{id}:ssh", "x");
        vm.Settings.RefreshSavedSecrets();
        vm.Settings.SavedSecrets.Select(s => s.Label).ShouldContain(Loc.Instance.Format("Settings.SecretSsh", "Last", 1));
        var tables = new Dictionary<string, Dictionary<string, string>> { ["en"] = new() { ["a"] = "A" }, ["xx"] = new() { ["b"] = "B" } };
        Loc.Lookup(tables, "xx", "b").ShouldBe("B");
        Loc.Lookup(tables, "xx", "a").ShouldBe("A");
        Loc.Lookup(tables, "xx", "c").ShouldBe("c");

        // Performance before any window was shown; a window saved with a width only.
        var fresh = new PerformanceMonitor();
        fresh.Summary().ShouldContain("?");
        fresh.Report("v").ShouldContain("not shown yet");
        vm.Windows!.Open(new WindowSession { Width = 800 }, show: false).Close();
        foreach (var key in new[] { Key.Tab, Key.Down, Key.Up, Key.A })
        {
            vm.Switcher.OpenOrNext();
            MainWindow.HandleSwitcherKey(vm.Switcher, key, KeyModifiers.None);
            MainWindow.HandleSwitcherKey(vm.Switcher, key, KeyModifiers.Shift);
            vm.Switcher.Cancel();
        }
    }

    [AvaloniaFact]
    public void Palette_keys_outside_the_digits()
    {
        using var h = new Harness();
        var u = new User(h);
        h.Services.Settings.Current.QuickLists = [new QuickList { Name = "One", CommandIds = [CommandIds.ZoomIn] }];
        u.Press(PhysicalKey.Q, RawInputModifiers.Control);
        u.Press(PhysicalKey.Space);
        u.Press(PhysicalKey.A);
        h.ViewModel.Palette.IsOpen.ShouldBeTrue();
        u.Press(PhysicalKey.Escape);
    }
}
