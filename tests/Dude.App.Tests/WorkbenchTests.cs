using System.Text;
using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using Dock.Model.Core;
using Dude.App.ViewModels;
using Dude.App.Views;
using Dude.Core.Commands;
using Dude.Core.Settings;
using TabPlacement = Dude.Core.Settings.TabPlacement;

namespace Dude.App.Tests;

public class TabTests
{
    /// <summary>Tab operations in a window whose tabs are all closed, then on a lone tab without a document creator; returns the window's factory.</summary>
    internal static DockFactory OperateWithoutTabsOrADocumentCreator(Harness h)
    {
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
        return f;
    }

    [AvaloniaFact]
    public void Tab_operations_without_tabs_or_a_document_creator_do_nothing()
    {
        using var h = new Harness();
        OperateWithoutTabsOrADocumentCreator(h);
    }

    [AvaloniaFact]
    [Feature("UIUX-0011", "UIUX-0068")]
    public void Session_restores_tabs_groups_titles_and_pages()
    {
        using var h = new Harness();
        var vm = h.ViewModel;
        vm.Settings.Open("keymap");
        vm.Factory.RenameTab("My prefs", vm.Settings);
        vm.Factory.TogglePin(vm.Factory.Welcome);
        vm.Factory.Split(DockOperation.Right, vm.Settings);
        vm.Factory.ToggleSidebar("right");
        vm.Factory.DocumentGroups.Count(g => g.VisibleDockables!.Count > 0).ShouldBe(2);
        vm.Windows!.SaveSession();
        h.Screenshot("10-split-groups");

        var saved = h.Services.Session.Load().Windows.Single();
        saved.Groups.ShouldBe(2);
        saved.Documents.Select(d => d.Kind).ShouldBe(["welcome", "settings"]);
        saved.Documents[1].State["page"].ShouldBe("keymap");

        var restored = vm.Windows.Open(saved, show: true);
        var rvm = (MainWindowViewModel)restored.DataContext!;
        rvm.Factory.OpenDocuments.Select(d => d.Kind).ShouldBe(["welcome", "settings"]);
        rvm.Factory.Welcome.IsPinned.ShouldBeTrue();
        rvm.Settings.CustomTitle.ShouldBe("My prefs");
        rvm.Settings.SelectedPage.Id.ShouldBe("keymap");
        rvm.Factory.DocumentGroups.Count(g => g.VisibleDockables!.Count > 0).ShouldBe(2);
        rvm.Factory.IsSidebarVisible("right").ShouldBeTrue(); // it was shown before saving
        rvm.Factory.IsSidebarVisible("bottom").ShouldBeFalse();
        restored.Close();
    }

    [AvaloniaFact]
    [Feature("UIUX-0011")]
    public void Startup_reopens_the_last_session_unless_turned_off()
    {
        using var h = new Harness();
        h.ViewModel.OpenSettings();
        h.ViewModel.Windows!.SaveSession();
        var again = h.ViewModel.Windows.OpenStartupWindows();
        ((MainWindowViewModel)again.DataContext!).Factory.OpenDocuments.Select(d => d.Kind).ShouldContain("settings");
        again.Close();

        h.Services.Settings.Current.Startup.RestoreLayout = false;
        var fresh = h.ViewModel.Windows.OpenStartupWindows();
        ((MainWindowViewModel)fresh.DataContext!).Factory.OpenDocuments.Select(d => d.Kind).ShouldNotContain("settings");
        fresh.Close();
    }

    [AvaloniaFact]
    [Feature("UIUX-0133")]
    public void Tabs_can_be_pinned_duplicated_renamed_reordered_reopened_and_show_activity()
    {
        using var h = new Harness();
        var f = h.ViewModel.Factory;
        h.ViewModel.OpenSettings();
        f.ActiveDocument.ShouldBe(h.ViewModel.Settings);

        // Pin: moves to the front and cannot be closed.
        f.TogglePin();
        h.ViewModel.Settings.IsPinned.ShouldBeTrue();
        f.Documents.VisibleDockables![0].ShouldBe(h.ViewModel.Settings);
        h.ViewModel.Settings.Title.ShouldStartWith("• ");
        f.CloseTab();
        f.OpenDocuments.ShouldContain(h.ViewModel.Settings);
        f.TogglePin();

        // Rename through the prompt.
        h.Services.Commands.TryExecute(CommandIds.RenameTab).ShouldBeTrue();
        h.ViewModel.Prompt.IsOpen.ShouldBeTrue();
        h.ViewModel.Prompt.Text = "Preferences";
        h.Screenshot("11-rename-tab");
        h.ViewModel.Prompt.Accept();
        h.ViewModel.Settings.Title.ShouldBe("Preferences");

        // Duplicate: a second settings tab on the same page.
        var copy = f.DuplicateTab().ShouldNotBeNull();
        copy.ShouldBeOfType<SettingsDocumentViewModel>();
        f.OpenDocuments.Count.ShouldBe(3);

        // Reorder and cycle.
        f.Show(copy);
        var before = f.Documents.VisibleDockables!.IndexOf(copy);
        h.Services.Commands.TryExecute(CommandIds.MoveTabLeft);
        f.Documents.VisibleDockables!.IndexOf(copy).ShouldBe(before - 1);
        h.Services.Commands.TryExecute(CommandIds.MoveTabRight);
        f.Documents.VisibleDockables!.IndexOf(copy).ShouldBe(before);
        h.Services.Commands.TryExecute(CommandIds.NextTab);
        f.ActiveDocument.ShouldNotBe(copy);
        h.Services.Commands.TryExecute(CommandIds.PreviousTab);
        f.ActiveDocument.ShouldBe(copy);

        // Close and reopen.
        h.Services.Commands.TryExecute(CommandIds.CloseTab);
        f.OpenDocuments.ShouldNotContain(copy);
        f.ClosedTabs.First().ShouldBe(copy);
        h.Services.Commands.TryExecute(CommandIds.ReopenClosedTab);
        f.OpenDocuments.ShouldContain(copy);

        // Running indicator.
        copy.IsBusy = true;
        copy.Title.ShouldEndWith(" …");
        copy.IsBusy = false;

        // Close others / to the right / all.
        var firstTab = (DudeDocument)f.Documents.VisibleDockables![0];
        f.CloseTabsToRight(firstTab);
        f.OpenDocuments.ShouldBe([firstTab]);
        h.ViewModel.OpenSettings();
        h.ViewModel.ShowWelcome();
        f.CloseOtherTabs(h.ViewModel.Settings);
        f.OpenDocuments.ShouldBe([h.ViewModel.Settings]);
        f.CloseAllTabs();
        f.OpenDocuments.ShouldBeEmpty();
    }

    [AvaloniaFact]
    [Feature("UIUX-0133", "UIUX-0068")]
    public void Tabs_can_be_laid_out_vertically()
    {
        using var h = new Harness();
        h.Services.Commands.TryExecute(CommandIds.TabsLeft).ShouldBeTrue();
        h.ViewModel.Factory.Documents.TabsLayout.ShouldBe(DocumentTabLayout.Left);
        h.Services.Settings.Current.Tabs.Placement.ShouldBe(TabPlacement.Left);
        h.Screenshot("12-vertical-tabs");
        h.Services.Commands.TryExecute(CommandIds.TabsTop);
        h.ViewModel.Factory.Documents.TabsLayout.ShouldBe(DocumentTabLayout.Top);
    }

    [AvaloniaFact]
    [Feature("UIUX-0068", "UIUX-0102")]
    public void Tabs_split_side_by_side_float_into_windows_and_maximise()
    {
        using var h = new Harness();
        var f = h.ViewModel.Factory;
        h.ViewModel.OpenSettings();
        h.Services.Commands.TryExecute(CommandIds.SplitDown);
        f.DocumentGroups.Count(g => g.VisibleDockables!.Count > 0).ShouldBe(2);

        h.Services.Commands.TryExecute(CommandIds.FloatTab);
        f.Root.Windows!.Count.ShouldBe(1);
        f.OpenDocuments.ShouldContain(h.ViewModel.Settings); // still reachable in its own window

        h.Services.Commands.TryExecute(CommandIds.ToggleFocusMode); // maximise the editor area
        f.LeftDock.VisibleDockables.ShouldBeEmpty();
        f.RightDock.VisibleDockables.ShouldBeEmpty();
        h.ViewModel.ToggleFocusMode();
    }

    [AvaloniaFact]
    [Feature("UIUX-0102")]
    public void One_object_opens_once_unless_several_forms_are_allowed()
    {
        using var h = new Harness();
        var file = Path.Combine(h.Root, "a.sql");
        File.WriteAllText(file, "select 1;");
        h.ViewModel.OpenFiles([file, file]);
        h.ViewModel.Factory.OpenDocuments.OfType<FileDocumentViewModel>().Count().ShouldBe(1);

        h.ViewModel.Settings.AllowMultipleTabsPerObject = true;
        h.ViewModel.OpenFiles([file]);
        h.ViewModel.Factory.OpenDocuments.OfType<FileDocumentViewModel>().Count().ShouldBe(2);
    }
}

public class WindowTests
{
    [AvaloniaFact]
    [Feature("UIUX-0012")]
    public void Several_windows_share_settings_and_commands_follow_the_active_one()
    {
        using var h = new Harness();
        var manager = h.ViewModel.Windows!;
        h.Services.Commands.TryExecute(CommandIds.NewWindow).ShouldBeTrue();
        manager.Windows.Count.ShouldBe(2);
        var second = manager.Windows[1];
        manager.Active.ShouldBe((MainWindowViewModel)second.DataContext!);

        h.Services.Commands.TryExecute(CommandIds.OpenSettings);
        manager.Active.Factory.OpenDocuments.ShouldContain(manager.Active.Settings);
        h.ViewModel.Factory.OpenDocuments.ShouldNotContain(h.ViewModel.Settings);

        second.Close();
        manager.Windows.Count.ShouldBe(1);
        manager.Active.ShouldBe(h.ViewModel);
    }

    [AvaloniaFact]
    [Feature("UIUX-0012", "UIUX-0011")]
    public void Exit_saves_every_window()
    {
        using var h = new Harness();
        var manager = h.ViewModel.Windows!;
        manager.Open();
        h.Services.Commands.TryExecute(CommandIds.Exit);
        manager.Windows.ShouldBeEmpty();
        h.Services.Session.Load().Windows.Count.ShouldBe(2);
    }
}

public class SwitcherAndQuickListTests
{
    [AvaloniaFact]
    [Feature("UIUX-0030")]
    public void Ctrl_tab_switches_to_the_previous_tab_on_release()
    {
        using var h = new Harness();
        h.ViewModel.OpenSettings();
        h.ViewModel.Factory.Show(h.ViewModel.Factory.Welcome);
        h.ViewModel.OpenSettings();
        h.Window.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.Control);
        Harness.Pump();
        var switcher = h.ViewModel.Switcher;
        switcher.IsOpen.ShouldBeTrue();
        switcher.Selected!.Dockable.ShouldBe(h.ViewModel.Factory.Welcome);
        switcher.Tools.Select(t => t.Dockable.Id).ShouldContain("log");
        h.Screenshot("13-switcher");
        h.Window.KeyReleaseQwerty(PhysicalKey.ControlLeft, RawInputModifiers.None);
        Harness.Pump();
        switcher.IsOpen.ShouldBeFalse();
        h.ViewModel.Factory.ActiveDocument.ShouldBe(h.ViewModel.Factory.Welcome);
    }

    [AvaloniaFact]
    [Feature("UIUX-0030")]
    public void Switcher_moves_with_tab_arrows_and_cancels_with_escape()
    {
        using var h = new Harness();
        var s = h.ViewModel.Switcher;
        s.OpenOrNext(-1);
        s.IsOpen.ShouldBeTrue();
        var last = s.Selected;
        MainWindow.HandleSwitcherKey(s, Key.Tab, KeyModifiers.Control).ShouldBeTrue();
        s.Selected.ShouldNotBe(last);
        MainWindow.HandleSwitcherKey(s, Key.Tab, KeyModifiers.Control | KeyModifiers.Shift).ShouldBeTrue();
        s.Selected.ShouldBe(last);
        MainWindow.HandleSwitcherKey(s, Key.Down, KeyModifiers.None).ShouldBeTrue();
        MainWindow.HandleSwitcherKey(s, Key.Up, KeyModifiers.None).ShouldBeTrue();
        MainWindow.HandleSwitcherKey(s, Key.A, KeyModifiers.None).ShouldBeFalse();
        MainWindow.HandleSwitcherKey(s, Key.Escape, KeyModifiers.None).ShouldBeTrue();
        s.IsOpen.ShouldBeFalse();
        s.OpenOrNext();
        s.OpenOrNext(); // already open: moves on
        MainWindow.HandleSwitcherKey(s, Key.Enter, KeyModifiers.None).ShouldBeTrue();
        s.IsOpen.ShouldBeFalse();
    }

    [AvaloniaFact]
    [Feature("UIUX-0032")]
    public void Quick_lists_are_defined_in_settings_and_opened_with_their_own_shortcut()
    {
        using var h = new Harness();
        var settings = h.ViewModel.Settings;
        settings.AddQuickList();
        settings.QuickLists[0].Name = "Panels";
        settings.QuickLists[0].Commands = $"{CommandIds.ShowLog}, {CommandIds.ShowTasks}, unknown.command";
        settings.QuickLists[0].Shortcut = "ctrl+alt+7";
        settings.SaveQuickLists();
        h.Services.Settings.Current.QuickLists.Single().Shortcut.ShouldBe("Ctrl+Alt+D7");
        h.Services.Commands.Find(CommandIds.QuickListNamed("Panels")).ShouldNotBeNull();

        h.Window.KeyPressQwerty(PhysicalKey.Digit7, RawInputModifiers.Control | RawInputModifiers.Alt);
        Harness.Pump();
        var palette = h.ViewModel.Palette;
        palette.IsOpen.ShouldBeTrue();
        palette.IsQuickList.ShouldBeTrue();
        palette.QuickListName.ShouldBe("Panels");
        palette.Results.Select(r => r.Title).ShouldBe(["1. Show log", "2. Show background tasks"]);
        h.Screenshot("14-quick-list");
        h.Window.KeyPressQwerty(PhysicalKey.Digit2, RawInputModifiers.None);
        Harness.Pump();
        palette.IsOpen.ShouldBeFalse();
        h.ViewModel.Factory.BottomDock.ActiveDockable!.Id.ShouldBe("tasks");
        palette.RunNumber(1).ShouldBeFalse(); // closed

        settings.SelectedQuickList = settings.QuickLists[0];
        settings.RemoveQuickList();
        h.Services.Commands.Find(CommandIds.QuickListNamed("Panels")).ShouldBeNull();
    }

    [AvaloniaFact]
    [Feature("UIUX-0032")]
    public void The_quick_list_command_picks_a_list_or_explains_how_to_make_one()
    {
        using var h = new Harness();
        h.Services.Commands.TryExecute(CommandIds.QuickList);
        h.ViewModel.Settings.SelectedPage.Id.ShouldBe("keymap");

        h.Services.Settings.Current.QuickLists = [new QuickList { Name = "A", CommandIds = [CommandIds.ZoomIn] }, new QuickList { Name = "B" }];
        h.Services.Commands.TryExecute(CommandIds.QuickList);
        h.ViewModel.Palette.Results.Select(r => r.Title).ShouldBe(["1. A", "2. B"]);
        h.ViewModel.Palette.Query = "B";
        h.ViewModel.Palette.Results.Count.ShouldBe(1);
        h.ViewModel.Palette.Query = string.Empty;
        h.ViewModel.Palette.RunNumber(1).ShouldBeTrue();
        h.ViewModel.Palette.QuickListName.ShouldBe("A");
        h.ViewModel.Palette.RunNumber(1).ShouldBeTrue();
        h.Services.Settings.Current.Appearance.Zoom.ShouldBe(1.1);
        h.ViewModel.RunQuickList("missing");
    }
}

public class SidebarAndKeyboardTests
{
    [AvaloniaFact]
    [Feature("UIUX-0087")]
    public void Left_right_and_bottom_sidebars_toggle()
    {
        using var h = new Harness();
        var f = h.ViewModel.Factory;
        f.IsSidebarVisible("left").ShouldBeTrue();
        f.IsSidebarVisible("right").ShouldBeFalse();
        f.IsSidebarVisible("bottom").ShouldBeFalse();
        foreach (var (id, side) in new[] { (CommandIds.ToggleLeftSidebar, "left"), (CommandIds.ToggleRightSidebar, "right"), (CommandIds.ToggleBottomPanel, "bottom") })
        {
            var before = f.IsSidebarVisible(side);
            h.Services.Commands.TryExecute(id).ShouldBeTrue();
            f.IsSidebarVisible(side).ShouldBe(!before);
        }

        f.RightDock.VisibleDockables!.ShouldContain(f.Properties);
        f.BottomDock.VisibleDockables!.ShouldContain(f.LogTool);
        h.ViewModel.RightStripe.ShouldAllBe(s => s.IsVisible == f.IsToolVisible(s.Tool));
        h.Screenshot("15-all-sidebars");

        // Stripe buttons toggle single tool windows.
        var log = h.ViewModel.LeftBottomStripe[0];
        f.Show(f.LogTool);
        log.Toggle();
        log.IsVisible.ShouldBeFalse();
        log.Toggle();
        log.IsVisible.ShouldBeTrue();
        var bell = h.ViewModel.RightStripe[1];
        h.Services.Notifications.Post("x", "y", Dude.Core.Notifications.NotificationSeverity.Info, "t");
        Harness.Pump();
        bell.Toggle();
        h.ViewModel.UnreadCount.ShouldBe(0);
        bell.ToolTip.ShouldContain("Notifications");
        f.HideTool(f.TasksTool);
        f.HideTool(f.TasksTool);
    }

    [AvaloniaFact]
    [Feature("UIUX-0087")]
    public void Properties_sidebar_describes_the_active_tab()
    {
        using var h = new Harness();
        h.ViewModel.Settings.Open("tabs");
        var rows = h.ViewModel.Factory.Properties.Rows;
        rows.ShouldContain(r => r.Name == "Kind" && r.Value == "settings");
        rows.ShouldContain(r => r.Name == "page" && r.Value == "tabs");
        h.ViewModel.Factory.Properties.Show(null);
        rows.ShouldBeEmpty();
        h.ViewModel.Factory.Properties.Show(h.ViewModel.Factory.Explorer);
        rows.Count.ShouldBe(2);
    }

    [AvaloniaFact]
    [Feature("UIUX-0059")]
    public void F6_moves_between_panes()
    {
        using var h = new Harness();
        var f = h.ViewModel.Factory;
        h.Services.Commands.TryExecute(CommandIds.ShowProperties);
        h.Services.Commands.TryExecute(CommandIds.ShowLog);
        var seen = new HashSet<string?>();
        for (var i = 0; i < 4; i++)
        {
            h.Window.KeyPressQwerty(PhysicalKey.F6, RawInputModifiers.None);
            Harness.Pump();
            seen.Add(f.RecentlyUsed[0].Id);
        }

        seen.ShouldBe(["explorer", "welcome", "properties", "log"], ignoreOrder: true);
        f.CyclePane(-1).ShouldNotBeNull();
    }

    [AvaloniaFact]
    [Feature("UIUX-0059")]
    public void Every_interactive_control_has_an_accessible_name()
    {
        using var h = new Harness(s => s.Settings.Current.RecentWorkspaces.Add("/srv/project"));
        h.ViewModel.OpenSettings();
        var missing = new List<string>();
        foreach (var page in h.ViewModel.Settings.Pages)
        {
            h.ViewModel.Settings.SelectedPage = page;
            Harness.Pump();
            missing.AddRange(Unnamed(h.Window).Select(n => $"{page.Id}: {n}"));
        }

        h.ViewModel.ShowWelcome();
        h.ViewModel.Switcher.OpenOrNext();
        h.ViewModel.PromptOpenFile();
        h.ViewModel.OpenPalette(PaletteMode.All);
        Harness.Pump();
        missing.AddRange(Unnamed(h.Window));
        missing.Distinct().ShouldBeEmpty();
    }

    private static IEnumerable<string> Unnamed(Visual root) =>
        root.GetVisualDescendants().OfType<Control>()
            .Where(c => c.TemplatedParent is null && c.IsEffectivelyVisible
                        && c is Button or TextBox or ComboBox or CheckBox or ToggleButton or ListBox or NumericUpDown or Slider or MenuItem)
            .Where(c => string.IsNullOrWhiteSpace(ControlAutomationPeer.CreatePeerForElement(c).GetName()))
            .Select(c => $"{c.GetType().Name} '{c.Name}' ({(c as ContentControl)?.Content?.GetType().Name}; {string.Join("/", c.GetVisualAncestors().OfType<Control>().Take(4).Select(a => a.GetType().Name + ":" + a.Name))}) in {c.FindAncestorOfType<UserControl>()?.GetType().Name ?? "window"}");

    [AvaloniaFact]
    [Feature("UIUX-0086", "UIUX-0059")]
    public void Home_screen_works_with_tab_enter_and_the_context_menu_key()
    {
        using var h = new Harness(s => s.Settings.Current.RecentWorkspaces.Add(Path.Combine(Path.GetTempPath(), "dude-missing-ws")));
        var welcome = h.Window.GetVisualDescendants().OfType<WelcomeView>().Single();
        var actions = welcome.FindControl<ItemsControl>("StartActions")!.GetVisualDescendants().OfType<Button>().ToList();
        actions.Count.ShouldBe(6);
        actions[1].Focus(NavigationMethod.Tab).ShouldBeTrue();
        h.Window.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.None);
        Harness.Pump();
        var next = h.Window.FocusManager!.GetFocusedElement().ShouldBeOfType<Button>();
        next.DataContext.ShouldBeOfType<WelcomeAction>().CommandId.ShouldBe(CommandIds.CommandPalette);
        h.Window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        Harness.Pump();
        h.ViewModel.Palette.IsOpen.ShouldBeTrue();
        h.ViewModel.Palette.Close();

        var recent = welcome.FindControl<ItemsControl>("RecentList")!.GetVisualDescendants().OfType<Button>().Single();
        recent.Focus(NavigationMethod.Tab);
        h.Services.Commands.TryExecute(CommandIds.ShowContextMenu).ShouldBeTrue();
        Harness.Pump();
        recent.ContextMenu!.IsOpen.ShouldBeTrue();
        recent.ContextMenu.Close();
        h.ViewModel.Factory.Welcome.RemoveRecentWorkspaceCommand.Execute(recent.DataContext);
        h.Services.Settings.Current.RecentWorkspaces.ShouldBeEmpty();
    }

    [AvaloniaFact]
    [Feature("UIUX-0059")]
    public void Keyboard_only_keymap_and_focus_rectangle_can_be_turned_on()
    {
        using var h = new Harness();
        h.ViewModel.Settings.UseKeyboardOnlyKeymap();
        h.Services.Keymap.Name.ShouldBe("Keyboard-only");
        h.ViewModel.Settings.AlwaysShowFocus = true;
        h.ViewModel.AlwaysShowFocus.ShouldBeTrue();
        h.Window.Classes.ShouldContain("alwaysFocus");
        h.Services.Commands.TryExecute(CommandIds.ShowMenu).ShouldBeTrue();
        h.Window.FindControl<Menu>("ClassicMenu")!.IsVisible.ShouldBeTrue();
        h.Screenshot("16-keyboard-only");
    }
}

public class AppearanceTests
{
    [AvaloniaFact]
    [Feature("UIUX-0065")]
    public void A_new_theme_starts_from_the_dark_or_light_colours_of_its_base()
    {
        foreach (var mode in Enum.GetValues<ThemeMode>())
        {
            var dark = mode is ThemeMode.Dark or ThemeMode.HighContrastDark;
            var theme = Dude.App.Services.ThemeService.StarterTheme("t", mode);
            (theme.Base, theme.Colors["surface"]).ShouldBe(dark ? ("dark", "#1D1F21") : ("light", "#FFFFFF"), mode.ToString());
        }
    }

    [AvaloniaFact]
    [Feature("UIUX-0065")]
    public void Json_themes_are_created_edited_applied_renamed_and_deleted()
    {
        using var h = new Harness();
        var settings = h.ViewModel.Settings;
        settings.CustomThemes.Count.ShouldBe(1); // "none"
        settings.Theme = ThemeMode.Dark; // the new theme starts from the dark colours
        settings.NewThemeName = "Ocean";
        settings.CreateTheme();
        var file = h.Services.Settings.Current.Appearance.CustomThemeFile.ShouldNotBeNull();
        settings.SelectedCustomTheme.Name.ShouldBe("Ocean");

        // Edit the JSON by hand, as a user would, then re-apply.
        var theme = Dude.Core.Appearance.ThemeLibrary.Load(file);
        theme.Colors["chrome"] = "#123456";
        theme.Colors["surface"] = "#1B3A5C";
        theme.Colors["accent"] = "#00AA88";
        settings.ThemeLibrary.Save(theme);
        settings.CustomThemeFile = file;
        Harness.Pump();
        ((ISolidColorBrush)Application.Current!.Resources["DudeChromeBrush"]!).Color.ShouldBe(Color.Parse("#123456"));
        Application.Current.Resources["DudeAccentColor"].ShouldBe(Color.Parse("#00AA88"));
        h.Screenshot("17-custom-theme");

        settings.NewThemeName = "Ocean Copy";
        settings.DuplicateTheme();
        settings.NewThemeName = "Deep Ocean";
        settings.RenameTheme();
        settings.CustomThemes.Select(t => t.Name).ShouldBe([settings.CustomThemes[0].Name, "Deep Ocean", "Ocean"]);
        settings.DeleteTheme();
        h.Services.Settings.Current.Appearance.CustomThemeFile.ShouldBeNull();
        Application.Current.Resources.ContainsKey("DudeChromeBrush").ShouldBeFalse();

        var shared = Path.Combine(h.Root, "shared" + Dude.Core.Appearance.ThemeLibrary.Extension);
        File.Copy(file, shared);
        h.ViewModel.OpenFiles([shared]); // dropping a theme file imports it
        settings.SelectedCustomTheme.Name.ShouldBe("Ocean");
        File.WriteAllText(shared, "{ broken");
        settings.ImportTheme(shared);
        h.Services.Notifications.History.ShouldContain(n => n.Severity == Dude.Core.Notifications.NotificationSeverity.Error);
        settings.SelectedCustomTheme = settings.CustomThemes[0];
        h.Services.Settings.Current.Appearance.CustomThemeFile.ShouldBeNull();
    }

    [AvaloniaFact]
    [Feature("UIUX-0070")]
    public void Ui_grid_editor_and_fallback_fonts_are_configurable()
    {
        using var h = new Harness();
        var settings = h.ViewModel.Settings;
        settings.UiFontSize = 16;
        settings.UiFontFamily = "DejaVu Sans";
        settings.FallbackFontFamilies = "Noto Sans CJK JP";
        settings.GridFontFamily = "DejaVu Sans Mono";
        settings.GridFontSize = 11;
        settings.EditorFontSize = 15;
        Harness.Pump();
        h.Window.FontSize.ShouldBe(16);
        h.Window.FontFamily.ToString().ShouldEndWith("#DejaVu Sans, Noto Sans CJK JP");
        Application.Current!.Resources["DudeGridFontFamily"]!.ToString().ShouldEndWith("#DejaVu Sans Mono, Noto Sans CJK JP");
        Application.Current.Resources["DudeGridFontSize"].ShouldBe(11d);
        Application.Current.Resources["DudeEditorFontSize"].ShouldBe(15d);
        settings.FallbackFontFamilies = string.Empty;
        h.ViewModel.UiFontFamily.ShouldBe("DejaVu Sans");
        h.Screenshot("18-fonts");
    }

    [AvaloniaFact]
    [Feature("UIUX-0038")]
    public void Background_image_supports_every_fill_mode()
    {
        using var h = new Harness();
        var image = Path.Combine(h.Root, "bg.png");
        Dude.App.Services.Screenshots.Save(new Border { Width = 64, Height = 64, Background = Brushes.SteelBlue }, image);
        var settings = h.ViewModel.Settings;
        settings.BackgroundImageFile = image;
        settings.BackgroundImageOpacity = 40;
        foreach (var fill in Enum.GetValues<BackgroundFill>())
        {
            settings.BackgroundImageFill = fill;
            var brush = h.ViewModel.BackgroundBrush.ShouldBeOfType<ImageBrush>();
            brush.Opacity.ShouldBe(0.4);
            brush.Stretch.ShouldBe(fill switch
            {
                BackgroundFill.Fit => Stretch.Uniform,
                BackgroundFill.Stretch => Stretch.Fill,
                BackgroundFill.Center or BackgroundFill.Tile => Stretch.None,
                _ => Stretch.UniformToFill,
            });
            brush.TileMode.ShouldBe(fill == BackgroundFill.Tile ? TileMode.Tile : TileMode.None);
        }

        h.Window.FindControl<Border>("BackgroundLayer")!.Background.ShouldNotBeNull();
        h.Screenshot("19-background-tiled");
        settings.BackgroundImageFile = null;
        h.ViewModel.BackgroundBrush.ShouldBeNull();
    }
}

public class FileTests
{
    [AvaloniaFact]
    [Feature("UIUX-0073", "UIUX-0081")]
    public void Files_open_with_detected_encoding_and_can_be_reopened_with_another()
    {
        using var h = new Harness();
        var file = Path.Combine(h.Root, "cyrillic.sql");
        Dude.Core.Text.TextEncodings.WriteAllText(file, "SELECT 'Привет';", "windows-1251", writeBom: false);
        h.ViewModel.OpenFiles([file]);
        var doc = h.ViewModel.Factory.OpenDocuments.OfType<FileDocumentViewModel>().Single();
        doc.EncodingName.ShouldBe("windows-1252"); // not UTF-8: the fallback guess
        doc.SelectedEncoding = doc.Encodings.Single(e => e.Name == "windows-1251");
        doc.Text.ShouldBe("SELECT 'Привет';");
        doc.CaptureState()["encoding"].ShouldBe("windows-1251");

        var unicode = Path.Combine(h.Root, "unicode.txt");
        File.WriteAllText(unicode, "日本語 · 中文 · 한국어 · العربية · Ελληνικά · ação", new UTF8Encoding(false));
        h.ViewModel.OpenFiles([unicode]);
        var u = h.ViewModel.Factory.OpenDocuments.OfType<FileDocumentViewModel>().Single(d => d.Path == unicode);
        u.Text.ShouldContain("日本語");
        u.EncodingName.ShouldBe("utf-8");
        h.Screenshot("20-unicode-file");

        File.Delete(unicode);
        u.Load("utf-8");
        u.Error.ShouldNotBeNull();
        u.Text.ShouldBeEmpty();
    }

    [AvaloniaFact]
    [Feature("UIUX-0081")]
    public void Unicode_shows_in_tabs_notifications_and_log()
    {
        using var h = new Harness();
        h.ViewModel.Factory.RenameTab("Relatório · 報告 · Отчёт", h.ViewModel.Factory.Welcome);
        h.Services.Notifications.Post("Ünïcödé", "日本語のメッセージ", Dude.Core.Notifications.NotificationSeverity.Info, "test");
        Microsoft.Extensions.Logging.LoggerExtensions.LogInformation(h.Services.LoggerFactory.CreateLogger("test"), "Ελληνικά {Value}", "العربية");
        Harness.Pump();
        h.ViewModel.Factory.NotificationsTool.Items[0].Message.ShouldBe("日本語のメッセージ");
        h.Services.Logs.Recent[^1].Message.ShouldBe("Ελληνικά العربية");
        File.ReadAllText(h.Services.Logs.CurrentFile).ShouldContain("Ελληνικά العربية");
        h.ViewModel.Factory.Welcome.Title.ShouldBe("Relatório · 報告 · Отчёт");
        h.Screenshot("21-unicode-ui");
    }

    [AvaloniaFact]
    [Feature("UIUX-0074")]
    public void File_chooser_expands_paths_completes_and_offers_browsing()
    {
        using var h = new Harness();
        Directory.CreateDirectory(Path.Combine(h.Root, "scripts"));
        File.WriteAllText(Path.Combine(h.Root, "scripts", "report.sql"), "select 2;");
        Environment.SetEnvironmentVariable("DUDE_TEST_ROOT", h.Root);
        try
        {
            h.Services.Commands.TryExecute(CommandIds.OpenFile).ShouldBeTrue();
            var prompt = h.ViewModel.Prompt;
            prompt.IsOpen.ShouldBeTrue();
            prompt.CanBrowse.ShouldBeTrue();
            prompt.Text = "$DUDE_TEST_ROOT/scr";
            prompt.Suggestions.Single().ShouldBe(Path.Combine(h.Root, "scripts") + Path.DirectorySeparatorChar);
            prompt.Complete();
            prompt.Text = prompt.Text + "rep";
            prompt.SelectedSuggestion = prompt.Suggestions.Single();
            h.Screenshot("22-file-chooser");
            prompt.Accept();
            h.ViewModel.Factory.ActiveDocument.ShouldBeOfType<FileDocumentViewModel>().Text.ShouldBe("select 2;");

            var dialogs = new FakeFileDialogs();
            h.ViewModel.FileDialogs = dialogs;
            h.ViewModel.PromptOpenFile();
            prompt.Browse();
            dialogs.Asked.ShouldBe(["Open file…"]);
            prompt.IsOpen.ShouldBeFalse();

            h.ViewModel.CompletePath("/definitely/not/here/x").ShouldBeEmpty();
            h.ViewModel.OpenFiles([Path.Combine(h.Root, "missing.sql")]);
            h.Services.Notifications.History[0].Message.ShouldContain("missing.sql");
            h.ViewModel.OpenFiles([h.Root]);
            h.Services.Workspaces.Current!.Directory.ShouldBe(h.Root);
        }
        finally
        {
            Environment.SetEnvironmentVariable("DUDE_TEST_ROOT", null);
        }
    }

    [AvaloniaFact]
    [Feature("UIUX-0074")]
    public void Files_dragged_from_the_desktop_open_in_tabs()
    {
        using var h = new Harness();
        var file = Path.Combine(h.Root, "dropped.sql");
        File.WriteAllText(file, "select 3;");
        var item = h.Window.StorageProvider.TryGetFileFromPathAsync(file).GetAwaiter().GetResult().ShouldNotBeNull();
        var data = new DataTransfer();
        data.Add(DataTransferItem.CreateFile(item));
        h.Window.DragDrop(new Point(400, 400), RawDragEventType.DragEnter, data, DragDropEffects.Copy, RawInputModifiers.None);
        h.Window.DragDrop(new Point(400, 400), RawDragEventType.DragOver, data, DragDropEffects.Copy, RawInputModifiers.None);
        h.Window.DragDrop(new Point(400, 400), RawDragEventType.Drop, data, DragDropEffects.Copy, RawInputModifiers.None);
        Harness.Pump();
        h.ViewModel.Factory.OpenDocuments.OfType<FileDocumentViewModel>().Single().Path.ShouldBe(file);
    }
}

public class SettingsPagesTests
{
    [AvaloniaFact]
    public async Task Theme_fields_without_a_value_questions_without_settings_and_a_report_before_any_window_change_nothing()
    {
        using var h = new Harness();
        var s = h.ViewModel.Settings;
        s.NewThemeName = "Edges";
        s.CreateTheme();
        var themeBase = s.ThemeBase;
        s.ThemeBase = null!; // no base chosen: the theme keeps its own
        s.ThemeBase.ShouldBe(themeBase);
        s.ThemeAuthor = "Ada";
        s.ThemeAuthor = "  "; // a blank author is none
        s.ThemeAuthor.ShouldBeEmpty();
        s.CustomThemeFile = null;
        s.ThemeBase = "dark"; // no theme being edited: nothing to change
        s.ThemeBase.ShouldBe("light");

        // Duplicating or renaming needs a theme and a name; a theme created without a name gets the default one.
        s.NewThemeName = "Edges Copy";
        s.DuplicateTheme(); // no theme: nothing
        s.RenameTheme();
        s.NewThemeName = "  ";
        s.CreateTheme();
        s.SelectedCustomTheme.Name.ShouldBe(Dude.App.Localization.Loc.Instance["Settings.MyTheme"]);
        s.DuplicateTheme(); // no name: nothing
        s.RenameTheme();
        s.NewThemeName = "Edges Copy";
        s.DuplicateTheme();
        s.NewThemeName = "Edges Renamed";
        s.RenameTheme();
        s.CustomThemes.Select(t => t.Name).ShouldContain("Edges Renamed");
        s.CustomThemes.Select(t => t.Name).ShouldNotContain("Edges Copy", "the copy was renamed");

        // A question that may be turned off, asked without settings to remember it in, is asked.
        var confirm = new ConfirmViewModel();
        var answer = confirm.AskAsync("t", "m", "some.question");
        confirm.IsOpen.ShouldBeTrue();
        confirm.CanSuppress.ShouldBeFalse();
        confirm.Yes();
        (await answer).ShouldBeTrue();

        new Dude.App.Services.PerformanceMonitor().Report("1").ShouldContain("Startup to first window (s): not shown yet");
    }

    [AvaloniaFact]
    [Feature("UIUX-0075")]
    public void One_settings_tab_covers_every_area_and_is_searchable()
    {
        using var h = new Harness();
        h.ViewModel.Settings.Pages.Select(p => p.Id).ShouldBe(["appearance", "language", "keymap", "tabs", "accessibility", "notifications",
            "passwords", "network", "connections", "startup", "presentation", "advanced", "privacy", "diagnostics", "editor", "execution", "codestyle", "templates", "runconfigs", "terminal", "permissions", "modeling"]);
        h.ViewModel.Settings.Filter = "encoding";
        h.ViewModel.Settings.VisiblePages.Select(p => p.Id).ShouldBe(["language"]);
        h.ViewModel.Settings.RestoreState(new Dictionary<string, string> { ["page"] = "keymap" });
        h.ViewModel.Settings.SelectedPage.Id.ShouldBe("keymap");
        h.ViewModel.Settings.RestoreState(new Dictionary<string, string> { ["page"] = "nope" });
        h.ViewModel.Settings.RestoreState(new Dictionary<string, string>());
        h.ViewModel.Settings.SelectedPage.Id.ShouldBe("keymap", "an unknown page or none keeps the page shown");
        h.ViewModel.Settings.IsLocked("appearance.theme").ShouldBeFalse();
    }

    [AvaloniaFact]
    [Feature("PLAT-0005", "PLAT-0019", "PLAT-0036")]
    public void Privacy_page_states_that_nothing_is_collected()
    {
        using var h = new Harness();
        h.ViewModel.Settings.Open("privacy");
        Harness.Pump();
        var view = h.Window.GetVisualDescendants().OfType<SettingsView>().Single();
        view.FindControl<TextBlock>("PrivacyStatement")!.Text!.ShouldContain("collects no usage statistics");
        h.Screenshot("23-privacy");

        // No telemetry or crash-reporting library is part of DUDE.
        string[] banned = ["ApplicationInsights", "Sentry", "OpenTelemetry", "Segment", "Mixpanel", "Bugsnag", "Raygun", "AppCenter"];
        // Walk everything DUDE's assemblies reference, transitively (the test host's own libraries are not part of DUDE).
        // What is loaded counts: DacFx (downloaded on first use, next to the tests here) refers to its telemetry library,
        // which DUDE never downloads or deploys and DacFx never loads, since its telemetry is off (DacFxLibrary.Activate).
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var loaded = new List<string>();
        var queue = new Queue<System.Reflection.Assembly>([typeof(App).Assembly, typeof(Dude.Core.Settings.AppSettings).Assembly]);
        while (queue.TryDequeue(out var assembly))
        {
            foreach (var reference in assembly.GetReferencedAssemblies().Where(r => seen.Add(r.Name!)))
            {
                try
                {
                    var dependency = System.Reflection.Assembly.Load(reference);
                    loaded.Add(dependency.GetName().Name!);
                    queue.Enqueue(dependency);
                }
                catch (FileNotFoundException)
                {
                    // Facade or optional dependency that is not deployed: nothing to inspect.
                }
            }
        }

        loaded.Count.ShouldBeGreaterThan(20);
        loaded.ShouldAllBe(n => !banned.Any(b => n.Contains(b, StringComparison.OrdinalIgnoreCase)));
        AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetName().Name!).ShouldNotContain(n => n.Contains("ApplicationInsights", StringComparison.OrdinalIgnoreCase));
    }

    [AvaloniaFact]
    [Feature("PLAT-0014", "PLAT-0032")]
    public void Runtime_options_are_edited_on_the_advanced_page()
    {
        using var h = new Harness();
        var s = h.ViewModel.Settings;
        s.RuntimeSummary.ShouldBe("Runtime defaults (nothing set)");
        s.HeapHardLimitMb = 1024;
        s.ServerGc = true;
        s.ConcurrentGc = false;
        s.TieredPgo = false;
        s.RuntimeSummary.ShouldContain("DOTNET_GCHeapHardLimit=40000000");
        s.RuntimeSummary.ShouldContain("DOTNET_gcServer=1");
        s.RuntimeCurrent.ShouldStartWith("Running now:");
        s.HeapHardLimitMb = 0;
        h.Services.Settings.Current.Runtime.HeapHardLimitMb.ShouldBeNull();
        s.Open("advanced");
        h.Screenshot("24-runtime-options");
    }

    [AvaloniaFact]
    [Feature("UIUX-0073")]
    public void Default_and_fallback_encodings_are_settings()
    {
        using var h = new Harness();
        var s = h.ViewModel.Settings;
        s.DefaultEncoding = s.Encodings.Single(e => e.Name == "utf-16");
        s.FallbackEncoding = s.Encodings.Single(e => e.Name == "shift_jis");
        s.WriteBom = true;
        s.DefaultEncoding = null;
        h.Services.Settings.Current.Text.DefaultEncoding.ShouldBe("utf-16");
        h.Services.Settings.Current.Text.FallbackEncoding.ShouldBe("shift_jis");
        h.Services.Settings.Current.Text.WriteBom.ShouldBeTrue();
        s.TabPlacement = TabPlacement.Right;
        s.ClosedTabHistory = 500;
        h.Services.Settings.Current.Tabs.ClosedTabHistory.ShouldBe(200);
        s.Open("language");
        h.Screenshot("25-encodings");
    }
}
