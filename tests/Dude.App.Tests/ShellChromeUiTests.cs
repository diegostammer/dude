using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using Dude.App.Localization;
using Dude.App.ViewModels;
using Dude.Core.Connections;
using Dude.Core.Notifications;
using Dude.Core.Search;

namespace Dude.App.Tests;

/// <summary>The window's chrome as a user works it: header, status bar, stripes, toasts, tool windows, menus, the welcome page, the palette and the file prompt.</summary>
public class ShellChromeUiTests
{
    private const RawInputModifiers Ctrl = RawInputModifiers.Control;
    private const RawInputModifiers Shift = RawInputModifiers.Shift;

    private static string T(string key) => Loc.Instance[key];

    [AvaloniaFact]
    [Feature("UIUX-0003", "UIUX-0034", "UIUX-0087", "UIUX-0117", "UIUX-0052", "UIUX-0039", "UIUX-0010")]
    public void Header_status_bar_and_stripe_buttons_work()
    {
        using var h = new Harness();
        var u = new User(h);
        var f = h.ViewModel.Factory;
        var dialogs = new FakeFileDialogs();
        h.ViewModel.FileDialogs = dialogs;

        // Header: workspace, search, notifications, settings.
        var folder = Path.Combine(h.Root, "inventory");
        dialogs.Folders.Enqueue(folder);
        u.Click(u.Find<Button>(T("Header.SwitchWorkspace")));
        u.Find<TextBlock>("WorkspaceLabel").Text.ShouldBe("inventory");
        u.Click(u.Find<Button>(T("Cmd.SearchEverywhere")));
        h.ViewModel.Palette.IsOpen.ShouldBeTrue();
        u.Press(PhysicalKey.Escape);
        h.Services.Notifications.Post("Hello", "unread");
        Harness.Pump();
        h.ViewModel.UnreadCount.ShouldBe(1);
        u.Click(u.Find<Button>(T("Cmd.ShowNotifications")));
        h.ViewModel.UnreadCount.ShouldBe(0);
        f.IsToolVisible(f.NotificationsTool).ShouldBeTrue();
        u.Click(u.Find<Button>(T("Cmd.OpenSettings")));
        f.ActiveDocument.ShouldBe(h.ViewModel.Settings);

        // Status bar: the breadcrumb shows workspace and tab; the zoom resets when clicked.
        u.Find<TextBlock>("inventory").ShouldNotBeNull();
        u.Find<TextBlock>(T("Settings.Tab")).ShouldNotBeNull();
        u.Find<TextBlock>("StatusEncoding").Text.ShouldBe("UTF-8");
        u.Press(PhysicalKey.Equal, Ctrl);
        u.Find<Button>("110%").ShouldNotBeNull();
        u.Click(u.Find<Button>(T("Cmd.ZoomReset")));
        h.Services.Settings.Current.Appearance.Zoom.ShouldBe(1.0);

        // Stripes: each tool window's button shows and hides it, and lights up while it is open.
        foreach (var tool in new Dock.Model.Core.IDockable[] { f.LogTool, f.TasksTool, f.Properties, f.NotificationsTool, f.Explorer })
        {
            var button = u.Find<ToggleButton>(tool.Title!);
            var before = f.IsToolVisible(tool) && tool.Owner is Dock.Model.Core.IDock { ActiveDockable: var a } && a == tool;
            u.Click(button);
            f.IsToolVisible(tool).ShouldBe(!before, tool.Title);
            button.IsChecked.ShouldBe(!before);
            u.Click(button);
        }

        // The frame of a tool window: auto-hide tucks it away.
        u.Click(u.Find<ToggleButton>(T("Log.Title")));
        f.IsToolVisible(f.LogTool).ShouldBeTrue();
        u.Find<Button>($"{T("Tool.Options")}: {T("Log.Title")}").ShouldNotBeNull();
        u.Click(u.Find<Button>($"{T("Tool.AutoHide")}: {T("Log.Title")}"));
        f.BottomDock.VisibleDockables!.ShouldNotContain(f.LogTool);
        h.Screenshot("51-tool-auto-hidden");
    }

    [AvaloniaFact]
    [Feature("UIUX-0042", "UIUX-0071", "UIUX-0004", "UIUX-0052", "UIUX-0056", "UIUX-0136")]
    public async Task Toasts_notifications_tasks_and_log_windows_are_operated_with_their_buttons()
    {
        using var h = new Harness();
        var u = new User(h);
        var f = h.ViewModel.Factory;

        // An untrusted workspace: the toast offers "Trust".
        var folder = Path.Combine(h.Root, "shared");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, Dude.Core.Workspaces.Workspace.FileName), """{ "name": "shared", "version": 1 }""");
        u.Press(PhysicalKey.O, Ctrl | Shift);
        u.SelectAllAndType(folder);
        u.Press(PhysicalKey.Enter);
        h.Services.Workspaces.Current!.Name.ShouldBe("shared");
        var toast = h.ViewModel.Toasts.Single();
        toast.Title.ShouldBe(T("Workspace.UntrustedTitle"));
        h.Screenshot("52-untrusted-toast");
        u.Click(u.Find<Button>(T("Workspace.Trust")));
        h.Services.Workspaces.TrustOf(folder).ShouldBe(Dude.Core.Workspaces.TrustDecision.Trusted);
        h.ViewModel.Toasts.ShouldBeEmpty("the action closes its toast");

        // The same button in the notifications window, and Dismiss on a toast.
        h.Services.Workspaces.Distrust(folder);
        h.ViewModel.OpenWorkspaceFolder(folder);
        h.Services.Notifications.Post("Second", "another toast");
        Harness.Pump();
        h.ViewModel.Toasts.Count.ShouldBe(2);
        u.Click(u.Find<Button>(T("Common.Dismiss")));
        h.ViewModel.Toasts.Count.ShouldBe(1);
        u.DismissToasts();
        u.Click(u.Find<Button>(T("Cmd.ShowNotifications")));
        u.Click(u.Find<ListBox>(T("Notifications.Title")).GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == "Second"));
        u.Click(u.Find<Button>($"{T("Workspace.Trust")} · {T("Workspace.UntrustedTitle")}"));
        h.Services.Workspaces.TrustOf(folder).ShouldBe(Dude.Core.Workspaces.TrustDecision.Trusted);
        h.Screenshot("53-notifications-window");
        u.Click(u.Find<Button>(T("Notifications.Clear")));
        f.NotificationsTool.Items.ShouldBeEmpty();
        h.Services.Notifications.History.ShouldBeEmpty();

        // Background tasks: each running task has its own cancel button; finished ones can be cleared.
        var gate = new TaskCompletionSource();
        var export = h.Services.Tasks.Run("Export orders", async (p, token) => await gate.Task.WaitAsync(token));
        var import = h.Services.Tasks.Run("Import customers", async (p, token) => await gate.Task.WaitAsync(token));
        u.Press(PhysicalKey.T, Ctrl | RawInputModifiers.Alt);
        u.Click(u.Find<Button>(Loc.Instance.Format("Tasks.CancelTask", "Export orders")));
        await export.Completion;
        Harness.Pump();
        f.TasksTool.Items.Single(t => t.Title == "Export orders").State.ShouldBe(T("Tasks.State.Cancelled"));
        f.TasksTool.Items.Single(t => t.Title == "Import customers").CanCancel.ShouldBeTrue();
        gate.SetResult();
        await import.Completion;
        Harness.Pump();
        u.Click(u.Find<Button>(T("Tasks.ClearFinished")));
        f.TasksTool.Items.ShouldBeEmpty();
        u.Find<TextBlock>(T("Tasks.Empty")).ShouldNotBeNull();

        // The log window lists entries as they are written.
        Microsoft.Extensions.Logging.LoggerExtensions.LogWarning(h.Services.LoggerFactory.CreateLogger("chrome"), "watch this line");
        u.Press(PhysicalKey.L, Ctrl | Shift);
        var log = u.Find<ListBox>(T("Log.Title"));
        u.ClickRow(log, log.Items.Cast<Dude.Core.Logging.LogEntry>().Last().ToString());
        log.SelectedItem.ShouldBeOfType<Dude.Core.Logging.LogEntry>().Message.ShouldBe("watch this line");
    }

    [AvaloniaFact]
    [Feature("UIUX-0053", "UIUX-0067", "UIUX-0033", "UIUX-0012", "PLAT-0017", "PLAT-0015", "UIUX-0074")]
    public async Task Every_item_of_the_file_view_and_help_menus_works()
    {
        using var h = new Harness();
        var u = new User(h);
        var f = h.ViewModel.Factory;
        var dialogs = new FakeFileDialogs();
        h.ViewModel.FileDialogs = dialogs;
        u.OpenSettingsPage(T("Settings.Page.Appearance"));
        u.Check(T("Settings.ClassicLayout"));
        h.Screenshot("54-classic-menu");

        // File
        u.Menu("_File", T("Cmd.NewFile"));
        var file = f.ActiveDocument.ShouldBeOfType<FileDocumentViewModel>();
        u.Click(h.Window.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "FileText" && t.DataContext == file));
        u.Type("select 42;");
        var target = Path.Combine(h.Root, "menu.sql");
        dialogs.SaveAs.Enqueue(target);
        u.Menu("_File", T("Cmd.SaveFile"));
        File.ReadAllText(target).ShouldBe("select 42;");
        var other = Path.Combine(h.Root, "other.sql");
        dialogs.SaveAs.Enqueue(other);
        u.Menu("_File", T("Cmd.SaveFileAs"));
        File.Exists(other).ShouldBeTrue();
        u.Menu("_File", T("Cmd.OpenFile"));
        h.ViewModel.Prompt.IsOpen.ShouldBeTrue();
        u.Click(u.Find<Button>(T("Common.Cancel")));
        h.ViewModel.Prompt.IsOpen.ShouldBeFalse();
        var workspace = Path.Combine(h.Root, "menu-ws");
        dialogs.Folders.Enqueue(workspace);
        u.Menu("_File", T("Cmd.OpenWorkspace"));
        h.ViewModel.WorkspaceName.ShouldBe("menu-ws");
        u.Menu("_File", T("Cmd.OpenSettings"));
        f.ActiveDocument.ShouldBe(h.ViewModel.Settings);
        u.Menu("_File", T("Cmd.NewWindow"));
        h.ViewModel.Windows!.Windows.Count.ShouldBe(2);
        h.ViewModel.Windows.Windows[1].Close();

        // View
        u.Menu("_View", T("Cmd.CommandPalette"));
        h.ViewModel.Palette.IsOpen.ShouldBeTrue();
        u.Press(PhysicalKey.Escape);
        u.Menu("_View", T("Cmd.FocusMode"));
        h.ViewModel.IsFocusMode.ShouldBeTrue();
        u.Find<TextBlock>(T("Status.FocusOn")).ShouldNotBeNull();
        u.Menu("_View", T("Cmd.FocusMode"));
        h.ViewModel.IsFocusMode.ShouldBeFalse();
        u.Menu("_View", T("Cmd.PresenterMode"));
        h.ViewModel.IsPresenterMode.ShouldBeTrue();
        u.Menu("_View", T("Cmd.PresenterMode"));
        u.Menu("_View", T("Cmd.FullScreen"));
        h.Window.WindowState.ShouldBe(WindowState.FullScreen);
        u.Menu("_View", T("Cmd.FullScreen"));
        u.Menu("_View", T("Cmd.ZoomIn"));
        h.ViewModel.ZoomText.ShouldBe("110%");
        u.Menu("_View", T("Cmd.ZoomOut"));
        u.Menu("_View", T("Cmd.ZoomOut"));
        h.ViewModel.ZoomText.ShouldBe("90%");
        u.Menu("_View", T("Cmd.ZoomReset"));
        h.ViewModel.ZoomText.ShouldBe("100%");
        foreach (var (item, tool) in new (string, Dock.Model.Core.IDockable)[]
        {
            (T("Cmd.ShowNotifications"), f.NotificationsTool), (T("Cmd.ShowLog"), f.LogTool), (T("Cmd.ShowTasks"), f.TasksTool), (T("Cmd.ShowProperties"), f.Properties),
        })
        {
            u.Menu("_View", item);
            f.IsToolVisible(tool).ShouldBeTrue(item);
        }

        foreach (var (item, side) in new[] { (T("Cmd.LeftSidebar"), "left"), (T("Cmd.RightSidebar"), "right"), (T("Cmd.BottomPanel"), "bottom") })
        {
            var before = f.IsSidebarVisible(side);
            u.Menu("_View", item);
            f.IsSidebarVisible(side).ShouldBe(!before, item);
        }

        // Help
        u.Menu("_Help", T("Cmd.ShowWelcome"));
        f.ActiveDocument.ShouldBe(f.Welcome);
        u.Menu("_Help", T("Cmd.FindAction"));
        h.ViewModel.Palette.Mode.ShouldBe(PaletteMode.Actions);
        u.Press(PhysicalKey.Escape);
        u.Menu("_Help", T("Cmd.SupportBundle"));
        await Task.WhenAll(h.Services.Tasks.Tasks.Select(t => t.Completion));
        Directory.GetFiles(h.Services.Paths.Logs, "dude-support-*.zip").ShouldHaveSingleItem();
        u.Menu("_Help", T("Cmd.CopySystemInfo"));
        (await h.Window.Clipboard!.TryGetTextAsync()).ShouldNotBeNull().ShouldContain("Portable:");
        Microsoft.Extensions.Logging.LoggerExtensions.LogWarning(h.Services.LoggerFactory.CreateLogger("menu"), "from the help menu");
        u.Menu("_Help", T("Cmd.OpenLogFile"));
        f.ActiveDocument.ShouldBeOfType<FileDocumentViewModel>().Path.ShouldBe(h.Services.Logs.CurrentFile);

        u.Menu("_File", T("Cmd.Exit"));
        h.ViewModel.Windows.Windows.ShouldBeEmpty();
    }

    [AvaloniaFact]
    [Feature("UIUX-0003", "UIUX-0008", "UIUX-0083", "UIUX-0088", "UIUX-0086")]
    public void Welcome_page_actions_recent_workspaces_and_show_on_startup_work()
    {
        var recent = Path.Combine(Path.GetTempPath(), "dude-ui-tests", "welcome-" + Guid.NewGuid().ToString("N"));
        using var h = new Harness(s => s.Settings.Current.RecentWorkspaces.Add(recent));
        var u = new User(h);
        var f = h.ViewModel.Factory;
        var dialogs = new FakeFileDialogs();
        h.ViewModel.FileDialogs = dialogs;
        try
        {
            u.Click(u.Find<Button>(T("Cmd.OpenWorkspace")));
            dialogs.Asked.ShouldBe([T("Cmd.OpenWorkspace")]);
            u.Click(u.Find<Button>(T("Cmd.OpenFile")));
            h.ViewModel.Prompt.IsOpen.ShouldBeTrue();
            u.Press(PhysicalKey.Escape);
            u.Click(u.Find<Button>(T("Cmd.CommandPalette")));
            h.ViewModel.Palette.IsOpen.ShouldBeTrue();
            u.Press(PhysicalKey.Escape);
            u.Click(u.Find<Button>(T("Cmd.NewWindow")));
            h.ViewModel.Windows!.Windows.Count.ShouldBe(2);
            h.ViewModel.Windows.Windows[1].Close();
            u.Click(u.Find<Button>(T("Welcome.Personalize")));
            h.ViewModel.Settings.SelectedPage.Id.ShouldBe("appearance");
            u.Click(u.TabHeader(h, f.Welcome));
            u.Click(u.Find<Button>(T("Cmd.Keymap")));
            h.ViewModel.Settings.SelectedPage.Id.ShouldBe("keymap");
            u.Click(u.TabHeader(h, f.Welcome));

            // A recent workspace opens with a click or from its menu.
            u.Click(u.Find<Button>(recent));
            h.ViewModel.WorkspaceName.ShouldBe(Path.GetFileName(recent));
            u.Click(u.TabHeader(h, f.Welcome));
            u.ChooseFromMenu(u.Find<Button>(recent), T("Welcome.OpenRecent"));
            h.Services.Workspaces.Current!.Directory.ShouldBe(recent);
            u.Click(u.TabHeader(h, f.Welcome));
            u.ChooseFromMenu(u.Find<Button>(recent), T("Welcome.RemoveRecent"));
            h.Services.Settings.Current.RecentWorkspaces.ShouldBeEmpty();
            u.Find<TextBlock>(T("Welcome.NoRecent")).ShouldNotBeNull();

            u.Check("ShowOnStartup", false);
            h.Services.Settings.Current.Startup.ShowWelcomeOnStartup.ShouldBeFalse();
            u.Check("ShowOnStartup");
            h.Services.Settings.Current.Startup.ShowWelcomeOnStartup.ShouldBeTrue();
        }
        finally
        {
            if (Directory.Exists(recent))
            {
                Directory.Delete(recent, recursive: true);
            }
        }
    }

    [AvaloniaFact]
    [Feature("UIUX-0060", "UIUX-0018", "UIUX-0010", "UIUX-0021", "UIUX-0118", "UIUX-0020", "UIUX-0029", "UIUX-0120", "UIUX-0128", "EXPL-0135")]
    public async Task The_palette_opens_every_way_switches_modes_moves_with_keys_and_mouse_and_finds_everything()
    {
        using var h = new Harness();
        var u = new User(h);
        var f = h.ViewModel.Factory;
        var p = h.ViewModel.Palette;

        // Modes: all, actions, settings.
        u.Press(PhysicalKey.K, Ctrl);
        u.Click(u.Find<ToggleButton>(T("Palette.ShowActions")));
        p.Mode.ShouldBe(PaletteMode.Actions);
        u.Click(u.Find<ToggleButton>(T("Palette.ShowSettings")));
        p.Mode.ShouldBe(PaletteMode.Settings);
        u.Click(u.Find<ToggleButton>(T("Palette.ShowAll")));
        p.Mode.ShouldBe(PaletteMode.All);

        // Keys: type, move down and up, Enter runs.
        u.Click(u.Find<TextBox>(T("Palette.Watermark")));
        u.Type("zoom");
        p.Results.Count.ShouldBeGreaterThan(2);
        h.Screenshot("55-palette");
        u.Press(PhysicalKey.ArrowDown);
        p.SelectedIndex.ShouldBe(1);
        u.Press(PhysicalKey.ArrowUp);
        p.SelectedIndex.ShouldBe(0);
        u.Type(" in");
        p.Results[0].Title.ShouldBe(T("Cmd.ZoomIn"));
        u.Press(PhysicalKey.Enter);
        p.IsOpen.ShouldBeFalse();
        h.Services.Settings.Current.Appearance.Zoom.ShouldBe(1.1);

        // Double click on a result runs it; a click outside the popup closes it.
        u.Press(PhysicalKey.P, Ctrl | Shift);
        u.Type("reset zoom");
        u.DoubleClick(u.Find<ListBox>(T("Palette.Results")).GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == T("Cmd.ZoomReset")));
        h.Services.Settings.Current.Appearance.Zoom.ShouldBe(1.0);
        u.Press(PhysicalKey.F1);
        var overlay = h.Window.FindControl<Panel>("PaletteOverlay")!;
        var (surface, corner) = (TopLevel.GetTopLevel(overlay)!, new Point(20, overlay.Bounds.Height - 20));
        surface.MouseDown(corner, MouseButton.Left);
        surface.MouseUp(corner, MouseButton.Left);
        Harness.Pump();
        p.IsOpen.ShouldBeFalse();

        // The calculator: Enter copies the result.
        u.Press(PhysicalKey.K, Ctrl);
        u.Type("6*7");
        p.Results[0].Title.ShouldBe("= 42");
        u.Press(PhysicalKey.Enter);
        (await h.Window.Clipboard!.TryGetTextAsync()).ShouldBe("42");

        // A setting opens its page.
        u.Press(PhysicalKey.K, Ctrl);
        u.Click(u.Find<ToggleButton>(T("Palette.ShowSettings")));
        u.Click(u.Find<TextBox>(T("Palette.Watermark")));
        u.Type("proxy");
        u.Press(PhysicalKey.Enter);
        f.ActiveDocument.ShouldBe(h.ViewModel.Settings);
        h.ViewModel.Settings.SelectedPage.Id.ShouldBe("network");

        // Data sources, recent workspaces and files are found too.
        var shop = h.Services.DataSources.Save(new DataSource { Name = "Warehouse", Host = "db.internal", Database = "stock" });
        h.Services.Settings.Current.RecentWorkspaces.Add(Path.Combine(h.Root, "reports"));
        u.Press(PhysicalKey.K, Ctrl);
        u.Type("warehouse");
        p.Results[0].Kind.ShouldBe(SearchResultKind.DataSource);
        p.Results[0].Detail.ShouldBe("stock@db.internal");
        u.Press(PhysicalKey.Enter);
        f.Explorer.Selected.ShouldBeOfType<DataSourceNode>().Source.Id.ShouldBe(shop.Id);
        u.Press(PhysicalKey.K, Ctrl);
        u.Type("reports");
        p.Results.First(r => r.Kind == SearchResultKind.Workspace).Detail.ShouldBe(Path.Combine(h.Root, "reports"));
        u.Press(PhysicalKey.Enter);
        h.ViewModel.WorkspaceName.ShouldBe("reports");
        u.DismissToasts();

        var script = Path.Combine(h.Root, "monthly.sql");
        File.WriteAllText(script, "select 1;");
        u.Press(PhysicalKey.O, Ctrl | Shift);
        u.SelectAllAndType(Path.Combine(h.Root, "no-such-prefix-"));
        h.ViewModel.Prompt.Suggestions.ShouldBeEmpty();
        u.Press(PhysicalKey.Tab); // nothing to complete: the text stays as typed and Tab moves on
        h.ViewModel.Prompt.Text.ShouldBe(Path.Combine(h.Root, "no-such-prefix-"));
        u.TypeInto(u.Find<TextBox>("PromptText"), script);
        u.Press(PhysicalKey.Enter);
        var tab = f.ActiveDocument.ShouldBeOfType<FileDocumentViewModel>();
        u.Press(PhysicalKey.H, Ctrl | Shift);
        u.Press(PhysicalKey.K, Ctrl);
        u.Type("monthly");
        u.Press(PhysicalKey.Enter);
        f.ActiveDocument.ShouldBe(tab, "an open file comes to the front");
        u.Press(PhysicalKey.W, Ctrl);
        u.Press(PhysicalKey.K, Ctrl);
        u.Type("monthly");
        p.Results[0].Kind.ShouldBe(SearchResultKind.File);
        u.Press(PhysicalKey.Enter);
        f.ActiveDocument.ShouldBeOfType<FileDocumentViewModel>().Path.ShouldBe(script, "a closed file opens again");
    }

    [AvaloniaFact]
    [Feature("UIUX-0074", "UIUX-0073", "UIUX-0081")]
    public void The_file_prompt_expands_completes_suggests_browses_and_opens_files_and_folders()
    {
        using var h = new Harness();
        var u = new User(h);
        var f = h.ViewModel.Factory;
        var dialogs = new FakeFileDialogs();
        h.ViewModel.FileDialogs = dialogs;
        Directory.CreateDirectory(Path.Combine(h.Root, "scripts"));
        var report = Path.Combine(h.Root, "scripts", "report.sql");
        Dude.Core.Text.TextEncodings.WriteAllText(report, "SELECT 'Привет';", "windows-1251", writeBom: false);
        Environment.SetEnvironmentVariable("DUDE_CHROME_ROOT", h.Root);
        try
        {
            // ~ is the home folder.
            u.Press(PhysicalKey.O, Ctrl | Shift);
            u.SelectAllAndType("~/");
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            h.ViewModel.Prompt.Suggestions.ShouldAllBe(s => s.StartsWith(home, StringComparison.Ordinal));

            // $VAR expands; Tab completes; a click picks a suggestion.
            u.SelectAllAndType("$DUDE_CHROME_ROOT/scr");
            h.ViewModel.Prompt.Suggestions.ShouldBe([Path.Combine(h.Root, "scripts") + Path.DirectorySeparatorChar]);
            u.Press(PhysicalKey.Tab);
            h.ViewModel.Prompt.Text.ShouldBe(Path.Combine(h.Root, "scripts") + Path.DirectorySeparatorChar);
            u.Type("rep");
            h.Screenshot("56-file-prompt");
            u.Click(u.Find<ListBox>(T("Prompt.Suggestions")).GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == report));
            h.ViewModel.Prompt.Text.ShouldBe(report);
            u.Click(u.Find<Button>(T("Common.Ok")));
            var file = f.ActiveDocument.ShouldBeOfType<FileDocumentViewModel>();
            file.EncodingName.ShouldBe("windows-1252", "not UTF-8: the fallback encoding");

            // The encoding box reopens the file with another encoding.
            u.PickScrolling(T("File.Encoding"), Dude.Core.Text.TextEncodings.Available.Single(e => e.Name == "windows-1251").DisplayName);
            file.Text.ShouldBe("SELECT 'Привет';");
            u.Find<TextBlock>("StatusEncoding").Text.ShouldBe("WINDOWS-1251");

            // Browse… uses the system's picker.
            var other = Path.Combine(h.Root, "other.sql");
            File.WriteAllText(other, "select 2;");
            dialogs.Files.Enqueue([other]);
            u.Press(PhysicalKey.O, Ctrl | Shift);
            u.Click(u.Find<Button>(T("Prompt.Browse")));
            f.ActiveDocument.ShouldBeOfType<FileDocumentViewModel>().Path.ShouldBe(other);

            // A missing file is reported; a folder becomes the workspace.
            u.Press(PhysicalKey.O, Ctrl | Shift);
            u.SelectAllAndType(Path.Combine(h.Root, "missing.sql"));
            u.Press(PhysicalKey.Enter);
            h.Services.Notifications.History[0].Message.ShouldContain("missing.sql");
            u.Press(PhysicalKey.O, Ctrl | Shift);
            u.SelectAllAndType(Path.Combine(h.Root, "scripts"));
            u.Press(PhysicalKey.Enter);
            h.ViewModel.WorkspaceName.ShouldBe("scripts");
        }
        finally
        {
            Environment.SetEnvironmentVariable("DUDE_CHROME_ROOT", null);
        }
    }

    [AvaloniaFact]
    [Feature("UIUX-0065", "UIUX-0074")]
    public void A_theme_file_dropped_on_the_window_is_imported_and_shown()
    {
        using var h = new Harness();
        var theme = Path.Combine(h.Root, "forest" + Dude.Core.Appearance.ThemeLibrary.Extension);
        File.WriteAllText(theme, """{ "name": "Forest", "base": "dark", "colors": { "accent": "#3FB950" } }""");
        var item = h.Window.StorageProvider.TryGetFileFromPathAsync(theme).GetAwaiter().GetResult().ShouldNotBeNull();
        var data = new DataTransfer();
        data.Add(DataTransferItem.CreateFile(item));
        foreach (var step in new[] { RawDragEventType.DragEnter, RawDragEventType.DragOver, RawDragEventType.Drop })
        {
            h.Window.DragDrop(new Point(600, 400), step, data, DragDropEffects.Copy, RawInputModifiers.None);
            Harness.Pump();
        }

        h.Services.Settings.Current.Appearance.CustomThemeFile.ShouldNotBeNull().ShouldEndWith("forest.dude-theme.json");
        h.ViewModel.Settings.SelectedPage.Id.ShouldBe("appearance");
        h.ViewModel.Factory.ActiveDocument.ShouldBe(h.ViewModel.Settings);

        // A broken theme file is reported, not applied.
        File.WriteAllText(theme, "{ not json");
        foreach (var step in new[] { RawDragEventType.DragEnter, RawDragEventType.DragOver, RawDragEventType.Drop })
        {
            h.Window.DragDrop(new Point(600, 400), step, data, DragDropEffects.Copy, RawInputModifiers.None);
            Harness.Pump();
        }

        h.Services.Notifications.History[0].Severity.ShouldBe(NotificationSeverity.Error);
    }

    [AvaloniaFact]
    [Feature("EXPL-0087", "UIUX-0131")]
    public void The_colour_and_icon_picker_takes_a_default_icon_and_can_be_cancelled()
    {
        using var h = new Harness();
        var u = new User(h);
        var store = h.Services.DataSources;
        store.CreateFolder("Team");
        h.ViewModel.Factory.Explorer.Rebuild();
        u.ChooseFromMenu(u.TreeRow("Team"), T("Explorer.Appearance"));
        u.Click(u.Find<Button>("Briefcase"));
        h.ViewModel.Appearance.Icon.ShouldBe("Briefcase");
        u.Click(u.Find<Button>(T("Appearance.DefaultIcon")));
        h.ViewModel.Appearance.Icon.ShouldBeNull();
        u.TypeInto(u.Find<TextBox>(T("Appearance.Color")), "#123456");
        u.Click(u.Find<Button>(T("Common.Cancel")));
        h.ViewModel.Appearance.IsOpen.ShouldBeFalse();
        store.FolderColorOf("Team").ShouldBeNull();
    }
}
