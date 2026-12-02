using Dude.App.Localization;
using Dude.App.ViewModels;
using Dude.Core.Commands;
using Dude.Core.Search;
using Dock.Model.Core;

namespace Dude.App.Services;

/// <summary>Registers the global commands once per application; each runs against the active window.</summary>
public static class AppCommands
{
    public static void Register(AppServices services, Func<MainWindowViewModel> active)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(active);
        var loc = Loc.Instance;
        void Add(string id, string titleKey, string categoryKey, Action<MainWindowViewModel> run, params string[] keywords) =>
            services.Commands.Register(new CommandDefinition(id, loc[titleKey], loc[categoryKey], () => run(active())) { Keywords = keywords });

        Add(CommandIds.CommandPalette, "Cmd.CommandPalette", "Cat.View", m => m.OpenPalette(PaletteMode.All), "commands", "actions");
        Add(CommandIds.SearchEverywhere, "Cmd.SearchEverywhere", "Cat.View", m => m.OpenPalette(PaletteMode.All), "find", "open quickly", "go to");
        Add(CommandIds.FindAction, "Cmd.FindAction", "Cat.View", m => m.OpenPalette(PaletteMode.Actions), "feature search");
        Add(CommandIds.OpenSettings, "Cmd.OpenSettings", "Cat.App", m => m.OpenSettings(), "preferences", "options", "configuration", "tool properties");
        Add(CommandIds.Switcher, "Cmd.Switcher", "Cat.View", m => m.Switcher.OpenOrNext(), "tabs", "windows", "recent");
        Add(CommandIds.ToggleFullScreen, "Cmd.FullScreen", "Cat.View", m => m.RequestFullScreen());
        Add(CommandIds.ToggleFocusMode, "Cmd.FocusMode", "Cat.View", m => m.ToggleFocusMode(), "zen", "distraction free", "maximize");
        Add(CommandIds.TogglePresenterMode, "Cmd.PresenterMode", "Cat.View", m => m.TogglePresenterMode(), "presentation", "demo");
        Add(CommandIds.ZoomIn, "Cmd.ZoomIn", "Cat.View", m => m.ZoomIn(), "bigger");
        Add(CommandIds.ZoomOut, "Cmd.ZoomOut", "Cat.View", m => m.ZoomOut(), "smaller");
        Add(CommandIds.ZoomReset, "Cmd.ZoomReset", "Cat.View", m => m.ZoomReset());
        Add(CommandIds.ShowNotifications, "Cmd.ShowNotifications", "Cat.View", m => m.ShowTool("notifications"));
        Add(CommandIds.ShowLog, "Cmd.ShowLog", "Cat.View", m => m.ShowTool("log"), "logs", "diagnostics");
        Add(CommandIds.ShowTasks, "Cmd.ShowTasks", "Cat.View", m => m.ShowTool("tasks"), "background", "jobs");
        Add(CommandIds.ShowProperties, "Cmd.ShowProperties", "Cat.View", m => m.ShowTool("properties"), "inspector", "details");
        Add(CommandIds.ShowWelcome, "Cmd.ShowWelcome", "Cat.Help", m => m.ShowWelcome(), "home", "start");
        Add(CommandIds.OpenWorkspace, "Cmd.OpenWorkspace", "Cat.File", m => m.RequestOpenWorkspace(), "project", "folder");
        Add(CommandIds.OpenFile, "Cmd.OpenFile", "Cat.File", m => m.PromptOpenFile(), "file chooser", "browse");
        Add(CommandIds.QuickList, "Cmd.QuickList", "Cat.View", m => m.OpenQuickLists());
        Add(CommandIds.Exit, "Cmd.Exit", "Cat.App", m => m.RequestExit(), "quit", "close");
        Add(CommandIds.NewWindow, "Cmd.NewWindow", "Cat.Window", m => m.NewWindow(), "multiple windows");
        Add(CommandIds.CloseTab, "Cmd.CloseTab", "Cat.Window", m => m.Factory.CloseTab());
        Add(CommandIds.CloseOtherTabs, "Cmd.CloseOtherTabs", "Cat.Window", m => m.Factory.CloseOtherTabs());
        Add(CommandIds.CloseAllTabs, "Cmd.CloseAllTabs", "Cat.Window", m => m.Factory.CloseAllTabs());
        Add(CommandIds.CloseTabsToRight, "Cmd.CloseTabsToRight", "Cat.Window", m => m.Factory.CloseTabsToRight());
        Add(CommandIds.ReopenClosedTab, "Cmd.ReopenClosedTab", "Cat.Window", m => m.Factory.ReopenClosedTab(), "undo close");
        Add(CommandIds.PinTab, "Cmd.PinTab", "Cat.Window", m => m.Factory.TogglePin(), "unpin");
        Add(CommandIds.DuplicateTab, "Cmd.DuplicateTab", "Cat.Window", m => m.Factory.DuplicateTab(), "clone", "copy");
        Add(CommandIds.RenameTab, "Cmd.RenameTab", "Cat.Window", m => m.PromptRenameTab());
        Add(CommandIds.NextTab, "Cmd.NextTab", "Cat.Window", m => m.Factory.CycleTab(1));
        Add(CommandIds.PreviousTab, "Cmd.PreviousTab", "Cat.Window", m => m.Factory.CycleTab(-1));
        Add(CommandIds.MoveTabLeft, "Cmd.MoveTabLeft", "Cat.Window", m => m.Factory.MoveTab(-1), "reorder");
        Add(CommandIds.MoveTabRight, "Cmd.MoveTabRight", "Cat.Window", m => m.Factory.MoveTab(1), "reorder");
        Add(CommandIds.SplitRight, "Cmd.SplitRight", "Cat.Window", m => m.Factory.Split(DockOperation.Right), "side by side", "group");
        Add(CommandIds.SplitDown, "Cmd.SplitDown", "Cat.Window", m => m.Factory.Split(DockOperation.Bottom), "group");
        Add(CommandIds.FloatTab, "Cmd.FloatTab", "Cat.Window", m => m.Factory.Float(), "detach", "undock", "window");
        Add(CommandIds.TabsTop, "Cmd.TabsTop", "Cat.Window", m => m.Settings.TabPlacement = Dude.Core.Settings.TabPlacement.Top);
        Add(CommandIds.TabsLeft, "Cmd.TabsLeft", "Cat.Window", m => m.Settings.TabPlacement = Dude.Core.Settings.TabPlacement.Left, "vertical tabs");
        Add(CommandIds.ToggleLeftSidebar, "Cmd.LeftSidebar", "Cat.View", m => m.Factory.ToggleSidebar("left"), "navigator", "explorer");
        Add(CommandIds.ToggleRightSidebar, "Cmd.RightSidebar", "Cat.View", m => m.Factory.ToggleSidebar("right"), "secondary sidebar", "properties");
        Add(CommandIds.ToggleBottomPanel, "Cmd.BottomPanel", "Cat.View", m => m.Factory.ToggleSidebar("bottom"), "output", "panel");
        Add(CommandIds.NextPane, "Cmd.NextPane", "Cat.View", m => m.Factory.CyclePane(1), "focus");
        Add(CommandIds.PreviousPane, "Cmd.PreviousPane", "Cat.View", m => m.Factory.CyclePane(-1), "focus");
        Add(CommandIds.ShowMenu, "Cmd.ShowMenu", "Cat.View", m => m.RequestMenu(), "menu bar");
        Add(CommandIds.ShowContextMenu, "Cmd.ShowContextMenu", "Cat.View", m => m.RequestContextMenu());
        Add("app.settings.keymap", "Cmd.Keymap", "Cat.App", m => m.Settings.Open("keymap"), "shortcuts", "hotkeys");
        Add("app.settings.appearance", "Cmd.Appearance", "Cat.App", m => m.Settings.Open("appearance"), "theme", "dark", "light", "font");
        Add("app.diagnostics.bundle", "Cmd.SupportBundle", "Cat.Help", m => m.Settings.CreateSupportBundle(), "troubleshooting", "logs");
        Add("app.diagnostics.clearCaches", "Cmd.ClearCaches", "Cat.Help", m => m.Settings.ClearCaches(), "invalidate", "repair");

        services.Search.Add(new SettingsSearchProvider(() => active().Settings.SearchEntries));
        services.Search.Add(new CalculatorSearchProvider(text => active().CopyToClipboard(text)));
        RegisterQuickLists(services, active);
    }

    /// <summary>(Re)registers one command per quick list so each can be found and bound to a shortcut.</summary>
    public static void RegisterQuickLists(AppServices services, Func<MainWindowViewModel> active)
    {
        ArgumentNullException.ThrowIfNull(services);
        foreach (var stale in services.Commands.All.Where(c => c.Id.StartsWith("quickList.", StringComparison.Ordinal)).Select(c => c.Id).ToList())
        {
            services.Commands.Unregister(stale);
        }

        foreach (var list in services.Settings.Current.QuickLists)
        {
            var name = list.Name;
            services.Commands.Register(new CommandDefinition(
                CommandIds.QuickListNamed(name),
                Loc.Instance.Format("Cmd.QuickListNamed", name),
                Loc.Instance["Cat.View"],
                () => active().RunQuickList(name)));
        }
    }
}
