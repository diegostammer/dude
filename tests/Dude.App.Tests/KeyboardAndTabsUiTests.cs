using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Dock.Model.Core;
using Dude.App.Localization;
using Dude.App.Services;
using Dude.App.ViewModels;
using Dude.Core.Commands;
using Dude.Core.Platform;

namespace Dude.App.Tests;

/// <summary>Shortcuts, keymaps, tabs, the switcher, quick lists, several windows and the session, as a user drives them.</summary>
public class KeyboardAndTabsUiTests
{
    private const RawInputModifiers Ctrl = RawInputModifiers.Control;
    private const RawInputModifiers Shift = RawInputModifiers.Shift;
    private const RawInputModifiers Alt = RawInputModifiers.Alt;

    private static string T(string key) => Loc.Instance[key];

    /// <summary>A text box of the n-th quick list row in Settings → Keymap.</summary>
    private static TextBox QuickListField(Harness h, int row, string labelKey)
    {
        Harness.Pump();
        var list = h.Window.GetVisualDescendants().OfType<ListBox>().Single(l => l.Name == "QuickListBox");
        return list.ContainerFromIndex(row)!.GetVisualDescendants().OfType<TextBox>().Single(t => Avalonia.Automation.AutomationProperties.GetName(t) == T(labelKey));
    }

    [AvaloniaFact]
    [Feature("UIUX-0001", "UIUX-0060", "UIUX-0018", "UIUX-0021", "UIUX-0066", "UIUX-0039", "UIUX-0098", "UIUX-0115", "UIUX-0087", "UIUX-0059", "UIUX-0133", "UIUX-0030", "UIUX-0035")]
    public void Every_default_shortcut_runs_its_command_in_the_window()
    {
        using var h = new Harness();
        var u = new User(h);
        var f = h.ViewModel.Factory;
        var p = h.ViewModel.Palette;
        var dialogs = new FakeFileDialogs();
        h.ViewModel.FileDialogs = dialogs;
        var zoom = () => h.Services.Settings.Current.Appearance.Zoom;

        foreach (var (key, modifiers, mode) in new[]
        {
            (PhysicalKey.P, Ctrl | Shift, PaletteMode.All), (PhysicalKey.F1, RawInputModifiers.None, PaletteMode.All),
            (PhysicalKey.K, Ctrl, PaletteMode.All), (PhysicalKey.A, Ctrl | Shift, PaletteMode.Actions),
        })
        {
            u.Press(key, modifiers);
            p.IsOpen.ShouldBeTrue();
            p.Mode.ShouldBe(mode);
            u.Press(PhysicalKey.Escape);
            p.IsOpen.ShouldBeFalse();
        }

        u.Press(PhysicalKey.Comma, Ctrl);
        f.ActiveDocument.ShouldBe(h.ViewModel.Settings);
        u.Press(PhysicalKey.F11);
        h.Window.WindowState.ShouldBe(WindowState.FullScreen);
        u.Press(PhysicalKey.F11);
        h.Window.WindowState.ShouldBe(WindowState.Normal);
        u.Press(PhysicalKey.F12, Ctrl | Shift);
        h.ViewModel.IsFocusMode.ShouldBeTrue();
        f.IsSidebarVisible("left").ShouldBeFalse();
        u.Press(PhysicalKey.F12, Ctrl | Shift);
        f.IsSidebarVisible("left").ShouldBeTrue();
        u.Press(PhysicalKey.P, Ctrl | Alt);
        h.ViewModel.IsPresenterMode.ShouldBeTrue();
        u.Press(PhysicalKey.P, Ctrl | Alt);
        h.ViewModel.IsPresenterMode.ShouldBeFalse();

        u.Press(PhysicalKey.Equal, Ctrl);
        zoom().ShouldBe(1.1);
        u.Press(PhysicalKey.NumPadAdd, Ctrl);
        zoom().ShouldBe(1.2);
        u.Press(PhysicalKey.Minus, Ctrl);
        zoom().ShouldBe(1.1);
        u.Press(PhysicalKey.NumPadSubtract, Ctrl);
        zoom().ShouldBe(1.0);
        u.Press(PhysicalKey.Equal, Ctrl);
        u.Press(PhysicalKey.Digit0, Ctrl);
        zoom().ShouldBe(1.0);

        u.Press(PhysicalKey.N, Ctrl | Shift);
        f.IsToolVisible(f.NotificationsTool).ShouldBeTrue();
        u.Press(PhysicalKey.L, Ctrl | Shift);
        f.IsToolVisible(f.LogTool).ShouldBeTrue();
        u.Press(PhysicalKey.T, Ctrl | Alt);
        f.BottomDock.ActiveDockable.ShouldBe(f.TasksTool);
        u.Press(PhysicalKey.Enter, Alt);
        f.IsToolVisible(f.Properties).ShouldBeTrue();
        u.Press(PhysicalKey.H, Ctrl | Shift);
        f.ActiveDocument.ShouldBe(f.Welcome);

        u.Press(PhysicalKey.O, Ctrl);
        dialogs.Asked.ShouldBe([T("Cmd.OpenWorkspace")]);
        h.Services.Workspaces.Current.ShouldBeNull("the folder picker was cancelled");
        u.Press(PhysicalKey.Q, Ctrl);
        h.ViewModel.Settings.SelectedPage.Id.ShouldBe("keymap", "without quick lists, Ctrl+Q explains where to make one");
        u.Press(PhysicalKey.O, Ctrl | Shift);
        h.ViewModel.Prompt.IsOpen.ShouldBeTrue();
        u.Press(PhysicalKey.Escape);
        h.ViewModel.Prompt.IsOpen.ShouldBeFalse();

        foreach (var (key, modifiers, side) in new[] { (PhysicalKey.B, Ctrl, "left"), (PhysicalKey.B, Ctrl | Alt, "right"), (PhysicalKey.J, Ctrl, "bottom") })
        {
            var before = f.IsSidebarVisible(side);
            u.Press(key, modifiers);
            f.IsSidebarVisible(side).ShouldBe(!before);
            u.Press(key, modifiers);
            f.IsSidebarVisible(side).ShouldBe(before);
        }

        var first = f.RecentlyUsed[0];
        u.Press(PhysicalKey.F6);
        f.RecentlyUsed[0].ShouldNotBe(first);
        u.Press(PhysicalKey.F6, Shift);
        f.RecentlyUsed[0].ShouldBe(first);

        // Tabs: new files, next and previous, move, split, close and reopen, the switcher.
        u.Press(PhysicalKey.N, Ctrl);
        var one = f.ActiveDocument.ShouldBeOfType<FileDocumentViewModel>();
        u.Press(PhysicalKey.N, Ctrl);
        var two = f.ActiveDocument.ShouldBeOfType<FileDocumentViewModel>();
        u.Press(PhysicalKey.PageUp, Ctrl);
        f.ActiveDocument.ShouldBe(one);
        u.Press(PhysicalKey.PageDown, Ctrl);
        f.ActiveDocument.ShouldBe(two);
        var index = f.Documents.VisibleDockables!.IndexOf(two);
        u.Press(PhysicalKey.PageUp, Ctrl | Shift);
        f.Documents.VisibleDockables!.IndexOf(two).ShouldBe(index - 1);
        u.Press(PhysicalKey.PageDown, Ctrl | Shift);
        f.Documents.VisibleDockables!.IndexOf(two).ShouldBe(index);
        u.Press(PhysicalKey.W, Ctrl);
        f.OpenDocuments.ShouldNotContain(two);
        u.Press(PhysicalKey.T, Ctrl | Shift);
        f.OpenDocuments.ShouldContain(two);
        u.Press(PhysicalKey.F4, Ctrl);
        f.OpenDocuments.ShouldNotContain(two);
        u.Press(PhysicalKey.T, Ctrl | Shift);
        u.Press(PhysicalKey.Backslash, Ctrl);
        f.DocumentGroups.Count(g => g.VisibleDockables!.Count > 0).ShouldBe(2);
        u.Press(PhysicalKey.Tab, Ctrl);
        h.ViewModel.Switcher.IsOpen.ShouldBeTrue();
        u.Press(PhysicalKey.Escape);
        h.ViewModel.Switcher.IsOpen.ShouldBeFalse();

        // Saving a new file asks where; Save as… always asks.
        f.Show(two);
        u.Click(h.Window.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "FileText" && t.DataContext == two));
        u.Type("select 1;");
        two.Title.ShouldEndWith(" *");
        Harness.Pump();
        var tab = h.Window.GetVisualDescendants().OfType<Dock.Avalonia.Controls.DocumentTabStripItem>().Single(t => t.DataContext == two);
        tab.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Sum(t => (t.Text ?? string.Empty).Count(c => c == '*'))
            .ShouldBe(1); // the title's star only, not Dock's own modified marker as well
        var saved = Path.Combine(h.Root, "two.sql");
        dialogs.SaveAs.Enqueue(saved);
        u.Press(PhysicalKey.S, Ctrl);
        File.ReadAllText(saved).ShouldBe("select 1;");
        two.Title.ShouldBe("two.sql");
        h.ViewModel.StatusText.ShouldBe(Loc.Instance.Format("File.Saved", saved));
        u.Type(" select 2;");
        u.Press(PhysicalKey.S, Ctrl);
        File.ReadAllText(saved).ShouldBe("select 1; select 2;");
        var copy = Path.Combine(h.Root, "copy.sql");
        dialogs.SaveAs.Enqueue(copy);
        u.Press(PhysicalKey.S, Ctrl | Shift);
        File.ReadAllText(copy).ShouldBe("select 1; select 2;");
        two.Path.ShouldBe(copy);
        u.Press(PhysicalKey.S, Ctrl | Shift); // cancelled
        two.Path.ShouldBe(copy);

        // A new window; commands then run in it.
        u.Press(PhysicalKey.W, Ctrl | Shift);
        h.ViewModel.Windows!.Windows.Count.ShouldBe(2);
        h.ViewModel.Windows.Active.ShouldNotBe(h.ViewModel);
        h.ViewModel.Windows.Windows[1].Close();
        h.ViewModel.Windows.Active.ShouldBe(h.ViewModel);
    }

    [AvaloniaFact]
    [Feature("UIUX-0031", "UIUX-0018", "UIUX-0059", "UIUX-0021")]
    public void The_five_keymap_presets_bring_their_signature_shortcuts()
    {
        using var h = new Harness();
        var u = new User(h);
        var p = h.ViewModel.Palette;
        var dialogs = new FakeFileDialogs();
        h.ViewModel.FileDialogs = dialogs;
        void Preset(string name)
        {
            u.OpenSettingsPage(T("Settings.Page.Keymap"));
            u.Pick(T("Settings.KeymapPreset"), name);
            h.Services.Keymap.Name.ShouldBe(name);
        }

        Preset("IDE-style");
        u.Press(PhysicalKey.ShiftLeft);
        u.Press(PhysicalKey.ShiftLeft);
        p.IsOpen.ShouldBeTrue("double Shift searches everywhere");
        u.Press(PhysicalKey.Escape);
        u.Press(PhysicalKey.S, Ctrl | Alt);
        h.ViewModel.Factory.ActiveDocument.ShouldBe(h.ViewModel.Settings);

        Preset("Studio-style");
        u.Press(PhysicalKey.Q, Ctrl);
        p.IsOpen.ShouldBeTrue();
        p.Mode.ShouldBe(PaletteMode.All);
        u.Press(PhysicalKey.Escape);

        Preset("Emacs-style");
        u.Press(PhysicalKey.X, Alt);
        p.Mode.ShouldBe(PaletteMode.Actions);
        u.Press(PhysicalKey.Escape);
        u.Press(PhysicalKey.X, Ctrl);
        u.Press(PhysicalKey.F, Ctrl);
        dialogs.Asked.ShouldBe([T("Cmd.OpenWorkspace")], "Ctrl+X Ctrl+F opens a workspace");

        Preset("macOS");
        u.Press(PhysicalKey.P, RawInputModifiers.Meta | Shift);
        p.IsOpen.ShouldBeTrue();
        u.Press(PhysicalKey.Escape);

        Preset("Keyboard-only");
        u.Press(PhysicalKey.Digit1, Alt);
        h.ViewModel.Factory.IsSidebarVisible("left").ShouldBeFalse();
        u.Press(PhysicalKey.Digit1, Alt);
        h.ViewModel.Factory.IsSidebarVisible("left").ShouldBeTrue();
        u.Press(PhysicalKey.F10);
        h.Window.FindControl<Menu>("ClassicMenu")!.IsVisible.ShouldBeTrue("F10 opens the menu bar");
        u.Press(PhysicalKey.Escape);
        u.Press(PhysicalKey.Escape);

        // Shift+F10 opens the focused control's context menu (here a recent workspace on the welcome page).
        h.Services.Settings.Current.RecentWorkspaces.Add(Path.Combine(h.Root, "nowhere"));
        u.Press(PhysicalKey.H, Ctrl | Shift);
        h.ViewModel.Factory.Welcome.RemoveRecentWorkspaceCommand.NotifyCanExecuteChanged();
        var recent = h.Window.GetVisualDescendants().OfType<Views.WelcomeView>().Single()
            .FindControl<ItemsControl>("RecentList")!.GetVisualDescendants().OfType<Button>().Single();
        recent.Focus(NavigationMethod.Tab);
        u.Press(PhysicalKey.F10, Shift);
        recent.ContextMenu!.IsOpen.ShouldBeTrue();
        u.Click(u.Find<MenuItem>(T("Welcome.RemoveRecent")));
        h.Services.Settings.Current.RecentWorkspaces.ShouldBeEmpty();

        // On a control without a context menu, or with nothing focused, Shift+F10 opens nothing.
        var plain = new Button { Content = "plain" };
        var host = h.Window.Content;
        h.Window.Content = plain;
        Harness.Pump();
        plain.Focus(NavigationMethod.Tab);
        u.Press(PhysicalKey.F10, Shift);
        h.Window.FocusManager!.Focus(null); // nothing focused
        u.Press(PhysicalKey.F10, Shift);
        h.Window.Content = host;
        Harness.Pump();
    }

    [AvaloniaFact]
    [Feature("UIUX-0009", "UIUX-0130", "UIUX-0031")]
    public void A_rebound_shortcut_works_conflicts_are_marked_and_reset_restores_the_defaults()
    {
        using var h = new Harness();
        var u = new User(h);
        u.OpenSettingsPage(T("Settings.Page.Keymap"));
        var list = u.Find<ListBox>(T("Settings.Shortcuts"));
        u.ClickRow(list, T("Cmd.ShowLog"));
        u.TypeInto(T("Settings.ShortcutGestures"), "ctrl+alt+g");
        u.Click(T("Settings.ApplyShortcut"));
        h.Services.Settings.Current.Shortcuts[CommandIds.ShowLog].ShouldBe(["Ctrl+Alt+G"]);
        u.Press(PhysicalKey.G, Ctrl | Alt);
        h.ViewModel.Factory.IsToolVisible(h.ViewModel.Factory.LogTool).ShouldBeTrue();
        u.Press(PhysicalKey.L, Ctrl | Shift);
        h.ViewModel.Factory.IsToolVisible(h.ViewModel.Factory.LogTool).ShouldBeTrue("the old shortcut no longer hides it");

        // A shortcut another action already has is marked as a conflict.
        u.OpenSettingsPage(T("Settings.Page.Keymap"));
        list = u.Find<ListBox>(T("Settings.Shortcuts"));
        u.ClickRow(list, T("Cmd.ShowLog"));
        u.TypeInto(T("Settings.ShortcutGestures"), "Ctrl+Alt+G, Ctrl+Shift+P");
        u.Click(T("Settings.ApplyShortcut"));
        h.ViewModel.Settings.Shortcuts.Single(r => r.CommandId == CommandIds.ShowLog).HasConflict.ShouldBeTrue();
        h.ViewModel.Settings.Shortcuts.Single(r => r.CommandId == CommandIds.CommandPalette).HasConflict.ShouldBeTrue();
        u.ClickRow(list, T("Cmd.ShowLog"));
        u.Find<TextBlock>(T("Settings.Conflict")).IsVisible.ShouldBeTrue();
        h.Screenshot("47-keymap-conflict");

        u.Click(T("Settings.ResetShortcuts"));
        h.Services.Settings.Current.Shortcuts.ShouldBeEmpty();
        h.ViewModel.Settings.Shortcuts.ShouldAllBe(r => !r.HasConflict);
        h.ViewModel.Factory.HideTool(h.ViewModel.Factory.LogTool);
        u.Press(PhysicalKey.G, Ctrl | Alt);
        h.ViewModel.Factory.IsToolVisible(h.ViewModel.Factory.LogTool).ShouldBeFalse();
    }

    [AvaloniaFact]
    public void Quick_lists_and_context_menus_asked_for_without_a_window_do_nothing_more()
    {
        using var h = new Harness();
        var lone = new MainWindowViewModel(h.Services);
        lone.RequestContextMenu(); // no window shows a menu
        var settings = new SettingsDocumentViewModel(h.Services, lone, "settings-alone");
        settings.AddQuickList(); // saved, with nobody to tell
        h.Services.Settings.Current.QuickLists.ShouldHaveSingleItem();
        new QuickListRowViewModel("q", string.Empty, "Ctrl+Q").Conflict.ShouldBeNull("nothing to compare with");
    }

    [AvaloniaFact]
    [Feature("UIUX-0032")]
    public void Quick_lists_are_made_in_settings_opened_by_shortcut_or_chooser_and_run_by_digit()
    {
        using var h = new Harness();
        var u = new User(h);
        var f = h.ViewModel.Factory;
        u.OpenSettingsPage(T("Settings.Page.Keymap"));
        u.Click(T("Settings.QuickListAdd"));
        u.Fill(T("Settings.QuickListNameLabel"), "Panels");
        u.Fill(T("Settings.QuickListCommands"), $"{CommandIds.ShowLog}, {CommandIds.ShowTasks}");
        u.Fill(T("Settings.QuickListShortcut"), "ctrl+alt+7");
        var quickLists = h.Window.GetVisualDescendants().OfType<ListBox>().Single(l => l.Name == "QuickListBox");
        quickLists.Focus(NavigationMethod.Tab); // the list itself, not a row in it: the row picked stays
        quickLists.SelectedItem.ShouldNotBeNull();
        u.Click(T("Settings.SaveQuickLists"));
        h.Services.Settings.Current.QuickLists.Single().Shortcut.ShouldBe("Ctrl+Alt+D7");

        u.Press(PhysicalKey.Digit7, Ctrl | Alt);
        h.ViewModel.Palette.QuickListName.ShouldBe("Panels");
        h.Screenshot("48-quick-list");
        u.Press(PhysicalKey.Digit2);
        f.BottomDock.ActiveDockable.ShouldBe(f.TasksTool);

        // With one list, Ctrl+Q opens it; with two, it asks which.
        u.Press(PhysicalKey.Q, Ctrl);
        h.ViewModel.Palette.QuickListName.ShouldBe("Panels");
        u.Press(PhysicalKey.Escape);
        u.OpenSettingsPage(T("Settings.Page.Keymap"));
        u.Click(T("Settings.QuickListAdd"));
        u.TypeInto(QuickListField(h, 1, "Settings.QuickListNameLabel"), "Zoom");
        u.TypeInto(QuickListField(h, 1, "Settings.QuickListCommands"), CommandIds.ZoomIn);
        u.Click(T("Settings.SaveQuickLists"));
        u.Press(PhysicalKey.Q, Ctrl);
        h.ViewModel.Palette.Results.Select(r => r.Title).ShouldBe(["1. Panels", "2. Zoom"]);
        u.Press(PhysicalKey.Digit2);
        h.ViewModel.Palette.QuickListName.ShouldBe("Zoom");
        u.Press(PhysicalKey.Enter);
        h.Services.Settings.Current.Appearance.Zoom.ShouldBe(1.1);

        // Typing into a list's fields selects it for "Remove".
        u.OpenSettingsPage(T("Settings.Page.Keymap"));
        u.Click(h.Window.GetVisualDescendants().OfType<ListBox>().Single(l => l.Name == "QuickListBox").ContainerFromIndex(1)!);
        u.Click(QuickListField(h, 0, "Settings.QuickListNameLabel"));
        u.Click(T("Settings.QuickListRemove"));
        h.Services.Settings.Current.QuickLists.Select(q => q.Name).ShouldBe(["Zoom"]);
        h.Services.Commands.Find(CommandIds.QuickListNamed("Panels")).ShouldBeNull();
    }

    [AvaloniaFact]
    [Feature("UIUX-0133", "UIUX-0068", "UIUX-0102", "UIUX-0030", "UIUX-0033")]
    public void The_window_menu_pins_duplicates_renames_moves_splits_detaches_lays_out_and_closes_tabs()
    {
        using var h = new Harness();
        var u = new User(h);
        var f = h.ViewModel.Factory;
        var s = h.ViewModel.Settings;
        u.Click(u.Find<Button>(T("Cmd.ShowMenu")));
        h.Window.FindControl<Menu>("ClassicMenu")!.IsVisible.ShouldBeTrue();
        u.Press(PhysicalKey.Escape);
        u.Press(PhysicalKey.Comma, Ctrl);

        u.Menu("_Window", T("Cmd.PinTab"));
        s.IsPinned.ShouldBeTrue();
        f.Documents.VisibleDockables![0].ShouldBe(s);
        u.Menu("_Window", T("Cmd.PinTab"));
        s.IsPinned.ShouldBeFalse();
        u.Menu("_Window", T("Cmd.RenameTab"));
        u.SelectAllAndType("Preferences");
        u.Press(PhysicalKey.Enter);
        s.Title.ShouldBe("Preferences");
        u.Menu("_Window", T("Cmd.DuplicateTab"));
        var copy = f.ActiveDocument.ShouldBeOfType<SettingsDocumentViewModel>();
        copy.ShouldNotBe(s);
        var at = f.Documents.VisibleDockables!.IndexOf(copy);
        u.Menu("_Window", T("Cmd.MoveTabLeft"));
        f.Documents.VisibleDockables!.IndexOf(copy).ShouldBe(at - 1);
        u.Menu("_Window", T("Cmd.MoveTabRight"));
        f.Documents.VisibleDockables!.IndexOf(copy).ShouldBe(at);
        u.Menu("_Window", T("Cmd.TabsLeft"));
        f.Documents.TabsLayout.ShouldBe(DocumentTabLayout.Left);
        u.Menu("_Window", T("Cmd.TabsTop"));
        f.Documents.TabsLayout.ShouldBe(DocumentTabLayout.Top);
        u.Menu("_Window", T("Cmd.SplitDown"));
        f.DocumentGroups.Count(g => g.VisibleDockables!.Count > 0).ShouldBe(2);
        f.Show(s);
        u.Menu("_Window", T("Cmd.SplitRight"));
        f.DocumentGroups.Count(g => g.VisibleDockables!.Count > 0).ShouldBe(3);
        h.Screenshot("49-split-groups");
        u.Menu("_Window", T("Cmd.FloatTab"));
        f.Root.Windows!.Count.ShouldBe(1);

        u.Menu("_Window", T("Cmd.Switcher"));
        h.ViewModel.Switcher.IsOpen.ShouldBeTrue();
        u.Press(PhysicalKey.Escape);

        // Closing: this tab, the others, those to the right, all; and reopening.
        f.Show(f.Welcome);
        u.Press(PhysicalKey.N, Ctrl);
        u.Press(PhysicalKey.N, Ctrl);
        var last = f.ActiveDocument!;
        u.Menu("_Window", T("Cmd.CloseTab"));
        f.OpenDocuments.ShouldNotContain(last);
        u.Menu("_Window", T("Cmd.ReopenClosedTab"));
        f.OpenDocuments.ShouldContain(last);
        f.Show(f.Welcome);
        var group = (Dock.Model.Core.IDock)f.Welcome.Owner!;
        u.Menu("_Window", T("Cmd.CloseTabsToRight"));
        group.VisibleDockables!.OfType<DudeDocument>().Last().ShouldBe(f.Welcome);
        u.Press(PhysicalKey.N, Ctrl);
        u.Menu("_Window", T("Cmd.CloseOtherTabs"));
        group.VisibleDockables!.OfType<DudeDocument>().Count().ShouldBe(1);
        u.Menu("_Window", T("Cmd.CloseAllTabs"));
        group.VisibleDockables!.OfType<DudeDocument>().ShouldBeEmpty();
    }

    [AvaloniaFact]
    [Feature("UIUX-0030")]
    public void The_switcher_moves_with_keys_and_switches_by_release_enter_or_double_click()
    {
        using var h = new Harness();
        var u = new User(h);
        var f = h.ViewModel.Factory;
        var sw = h.ViewModel.Switcher;
        u.Press(PhysicalKey.Comma, Ctrl);
        u.Press(PhysicalKey.H, Ctrl | Shift);
        u.Press(PhysicalKey.Comma, Ctrl);

        // Ctrl+Tab picks the previous tab; releasing Ctrl switches to it.
        h.Window.KeyPressQwerty(PhysicalKey.ControlLeft, RawInputModifiers.None);
        u.Press(PhysicalKey.Tab, Ctrl);
        sw.Selected!.Dockable.ShouldBe(f.Welcome);
        h.Screenshot("50-switcher");
        h.Window.KeyReleaseQwerty(PhysicalKey.ControlLeft, RawInputModifiers.None);
        Harness.Pump();
        sw.IsOpen.ShouldBeFalse();
        f.ActiveDocument.ShouldBe(f.Welcome);

        // Tab and Shift+Tab, Down and Up move; Enter switches; Escape cancels.
        u.Press(PhysicalKey.Tab, Ctrl);
        var first = sw.Selected;
        u.Press(PhysicalKey.Tab, Ctrl);
        sw.Selected.ShouldNotBe(first);
        u.Press(PhysicalKey.Tab, Ctrl | Shift);
        sw.Selected.ShouldBe(first);
        u.Press(PhysicalKey.ArrowDown);
        u.Press(PhysicalKey.ArrowUp);
        sw.Selected.ShouldBe(first);
        u.Press(PhysicalKey.Enter);
        sw.IsOpen.ShouldBeFalse();
        f.ActiveDocument.ShouldBe(h.ViewModel.Settings);
        u.Press(PhysicalKey.Tab, Ctrl | Shift);
        sw.Selected.ShouldBe(sw.Tools[^1], "Ctrl+Shift+Tab starts from the end");
        u.Press(PhysicalKey.A);
        sw.IsOpen.ShouldBeTrue("other keys do nothing");
        u.Press(PhysicalKey.Escape);
        sw.IsOpen.ShouldBeFalse();
        f.ActiveDocument.ShouldBe(h.ViewModel.Settings);

        // A double click on a tab or a tool window switches to it.
        u.Press(PhysicalKey.Tab, Ctrl);
        u.DoubleClick(u.Find<ListBox>(T("Switcher.Tools")).GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == T("Log.Title")));
        sw.IsOpen.ShouldBeFalse();
        f.IsToolVisible(f.LogTool).ShouldBeTrue();
        u.Press(PhysicalKey.Tab, Ctrl);
        u.DoubleClick(u.Find<ListBox>(T("Switcher.Tabs")).GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == T("Welcome.Tab")));
        f.ActiveDocument.ShouldBe(f.Welcome);
    }

    [AvaloniaFact]
    [Feature("UIUX-0133", "UIUX-0068")]
    public void Clicking_a_tab_activates_it_and_its_close_button_closes_it()
    {
        using var h = new Harness();
        var u = new User(h);
        var f = h.ViewModel.Factory;
        u.Press(PhysicalKey.Comma, Ctrl);
        u.Click(u.TabHeader(h, f.Welcome));
        f.ActiveDocument.ShouldBe(f.Welcome);
        u.Click(u.TabHeader(h, h.ViewModel.Settings));
        f.ActiveDocument.ShouldBe(h.ViewModel.Settings);
        u.Find<TextBlock>("Settings").ShouldNotBeNull("the breadcrumb shows the tab");
        u.Click(u.Find<Button>($"{T("Cmd.CloseTab")}: {T("Settings.Tab")}"));
        f.OpenDocuments.ShouldNotContain(h.ViewModel.Settings);
    }

    [AvaloniaFact]
    [Feature("UIUX-0011", "UIUX-0012", "UIUX-0137", "UIUX-0077")]
    public void Exit_saves_every_window_and_the_next_start_restores_them_and_the_workspace()
    {
        using var h = new Harness();
        var u = new User(h);
        var dialogs = new FakeFileDialogs();
        h.ViewModel.FileDialogs = dialogs;
        var folder = Path.Combine(h.Root, "shop");
        dialogs.Folders.Enqueue(folder);
        u.Press(PhysicalKey.O, Ctrl);
        u.Press(PhysicalKey.Comma, Ctrl);
        u.Press(PhysicalKey.W, Ctrl | Shift);
        h.Window.KeyPressQwerty(PhysicalKey.F4, Alt); // Alt+F4 exits; the window is gone before the key comes up
        Harness.Pump();
        h.ViewModel.Windows!.Windows.ShouldBeEmpty();
        h.Services.Session.Load().Windows.Count.ShouldBe(2);

        using var again = new AppServices(AppPaths.Resolve(new HostPlatform(), h.Root), new HostPlatform(), "0.1.0-test");
        var windows = ((App)Application.Current!).CreateWindowManager(again);
        var first = windows.OpenStartupWindows();
        windows.Windows.Count.ShouldBe(2);
        ((MainWindowViewModel)first.DataContext!).Factory.OpenDocuments.OfType<SettingsDocumentViewModel>().ShouldHaveSingleItem();
        again.Workspaces.Current.ShouldNotBeNull().Directory.ShouldBe(folder);
        foreach (var window in windows.Windows.ToList())
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    [Feature("UIUX-0119", "UIUX-0137")]
    public void The_last_workspace_is_not_reopened_when_turned_off_or_unreadable()
    {
        using var h = new Harness();
        var u = new User(h);
        var dialogs = new FakeFileDialogs();
        h.ViewModel.FileDialogs = dialogs;
        var folder = Path.Combine(h.Root, "crm");
        dialogs.Folders.Enqueue(folder);
        u.Press(PhysicalKey.O, Ctrl);
        u.OpenSettingsPage(T("Settings.Page.Startup"));
        u.Check(T("Settings.ReopenWorkspace"), false);
        u.Menu("_File", T("Cmd.Exit"));

        AppServices Start()
        {
            var services = new AppServices(AppPaths.Resolve(new HostPlatform(), h.Root), new HostPlatform(), "0.1.0-test");
            var manager = ((App)Application.Current!).CreateWindowManager(services);
            manager.OpenStartupWindows();
            foreach (var window in manager.Windows.ToList())
            {
                window.Close();
            }

            return services;
        }

        using (var off = Start())
        {
            off.Workspaces.Current.ShouldBeNull();
            off.Settings.Current.Startup.ReopenLastWorkspace = true;
            off.Settings.Save();
        }

        File.WriteAllText(Path.Combine(folder, Dude.Core.Workspaces.Workspace.FileName), "{ broken");
        using var broken = Start();
        broken.Workspaces.Current.ShouldBeNull();
        broken.Notifications.History.ShouldContain(n => n.Title == T("Workspace.OpenFailed"));
    }
}
