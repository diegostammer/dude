using Dock.Model.Core;
using Dude.App.Localization;
using Dude.App.ViewModels;
using Dude.Core.Commands;
using Dude.Core.Search;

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

        // Database actions run on the active tab or the explorer's selection, and only when there is one.
        void AddDb(string id, string titleKey, Func<MainWindowViewModel, bool> can, Action<MainWindowViewModel> run, params string[] keywords) =>
            services.Commands.Register(new CommandDefinition(id, loc[titleKey], loc["Cat.Database"], () => run(active())) { Keywords = keywords, CanExecute = () => can(active()) });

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
        Add(CommandIds.ShowFiles, "Cmd.ShowFiles", "Cat.View", m => m.ShowTool("files"), "scripts", "folders", "project");
        Add(CommandIds.ShowTasks, "Cmd.ShowTasks", "Cat.View", m => m.ShowTool("tasks"), "background", "jobs");
        Add(CommandIds.ShowProperties, "Cmd.ShowProperties", "Cat.View", m => m.ShowTool("properties"), "inspector", "details");
        Add(CommandIds.ShowWelcome, "Cmd.ShowWelcome", "Cat.Help", m => m.ShowWelcome(), "home", "start");
        Add(CommandIds.OpenWorkspace, "Cmd.OpenWorkspace", "Cat.File", m => _ = m.RequestOpenWorkspaceAsync(), "project", "folder");
        Add(CommandIds.NewFile, "Cmd.NewFile", "Cat.File", m => m.NewFile(), "script", "untitled");
        Add(CommandIds.NewModel, "Cmd.NewModel", "Cat.File", m => _ = m.NewModelAsync(), "diagram", "er", "schema design", "erd", "modeling");
        Add(CommandIds.OpenModel, "Cmd.OpenModel", "Cat.File", m => _ = m.OpenModelAsync(), "diagram", "erd", "modeling");
        Add(CommandIds.ModelFromDatabase, "Cmd.ModelFromDatabase", "Cat.File", m => _ = m.ModelFromDatabaseAsync(), "reverse engineer", "diagram", "erd", "modeling");
        Add(CommandIds.SaveFile, "Cmd.SaveFile", "Cat.File", m => _ = m.SaveFileAsync(), "write");
        Add(CommandIds.SaveFileAs, "Cmd.SaveFileAs", "Cat.File", m => _ = m.SaveFileAsAsync(), "write", "copy");
        Add(CommandIds.OpenFile, "Cmd.OpenFile", "Cat.File", m => m.PromptOpenFile(), "file chooser", "browse");
        Add(CommandIds.OpenRecentScript, "Cmd.OpenRecentScript", "Cat.File", m => m.OpenRecentScripts(), "recent", "script", "history", "reopen");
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
        Add(CommandIds.SortTabs, "Cmd.SortTabs", "Cat.Window", m => m.Factory.SortTabs(), "order", "alphabetical");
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
        Add(CommandIds.KeymapSettings, "Cmd.Keymap", "Cat.App", m => m.Settings.Open("keymap"), "shortcuts", "hotkeys");
        Add(CommandIds.AppearanceSettings, "Cmd.Appearance", "Cat.App", m => m.Settings.Open("appearance"), "theme", "dark", "light", "font");
        Add(CommandIds.ExportSettings, "Cmd.ExportSettings", "Cat.App", m => _ = m.Settings.ExportSettingsAsync(), "backup", "share");
        Add(CommandIds.ImportSettings, "Cmd.ImportSettings", "Cat.App", m => _ = m.Settings.ImportSettingsAsync(), "restore");
        Add(CommandIds.SupportBundle, "Cmd.SupportBundle", "Cat.Help", m => m.Settings.CreateSupportBundle(), "troubleshooting", "logs");
        Add(CommandIds.ClearCaches, "Cmd.ClearCaches", "Cat.Help", m => m.Settings.ClearCaches(), "invalidate", "repair");
        Add(CommandIds.CopySystemInfo, "Cmd.CopySystemInfo", "Cat.Help", m => m.CopySystemInfo(), "about", "version", "bug report");
        Add(CommandIds.OpenLogFile, "Cmd.OpenLogFile", "Cat.Help", m => m.OpenLogFile(), "logs", "diagnostics");

        static QueryConsoleViewModel? Console(MainWindowViewModel m) => m.Factory.ActiveDocument as QueryConsoleViewModel;
        static TableEditorViewModel? Table(MainWindowViewModel m) => m.Factory.ActiveDocument as TableEditorViewModel;
        static ExplorerToolViewModel Explorer(MainWindowViewModel m) => m.Factory.Explorer;
        static Dude.Core.Connections.DataSource? SourceOf(MainWindowViewModel m) =>
            Explorer(m).SelectedSource?.Source ?? (m.Factory.ActiveDocument as IDataSourceDocument)?.Source;
        // In a data editor, Ctrl+Enter submits the pending changes.
        AddDb(CommandIds.RunStatement, "Cmd.RunStatement", m => Console(m) is not null || Table(m) is not null,
            m => ((System.Windows.Input.ICommand?)Console(m)?.RunCommand ?? Table(m)!.SubmitCommand).Execute(null), "execute", "query");
        AddDb(CommandIds.RunScript, "Console.RunScript", m => Console(m) is not null, m => Console(m)!.RunScriptCommand.Execute(null), "execute", "script");
        AddDb(CommandIds.CancelQuery, "Console.Cancel", m => Console(m) is not null, m => Console(m)!.CancelCommand.Execute(null), "stop", "abort");
        AddDb(CommandIds.NewConsole, "Explorer.Console", m => SourceOf(m) is not null, m => m.OpenConsole(SourceOf(m)!), "query", "editor", "sql");
        AddDb(CommandIds.FormatSql, "Console.Format", m => Console(m) is not null, m => Console(m)!.Format(), "beautify", "reformat");
        AddDb(CommandIds.InspectScript, "Cmd.InspectScript", m => Console(m) is not null, m => _ = m.InspectConsoleAsync(), "problems", "warnings", "lint", "check");
        AddDb(CommandIds.DebugRoutine, "Cmd.DebugRoutine", m => Console(m) is not null, m => _ = m.DebugFromConsoleAsync(), "pl/pgsql", "breakpoint", "step");
        AddDb(CommandIds.RunRoutine, "Cmd.RunRoutine", m => Console(m) is not null, m => _ = m.RunRoutineFromConsoleAsync(), "function", "procedure", "call", "arguments");
        AddDb(CommandIds.Commit, "Console.Commit", m => Console(m) is not null || Table(m) is not null,
            m => (Console(m)?.CommitCommand ?? Table(m)!.CommitCommand).Execute(null), "transaction");
        AddDb(CommandIds.Rollback, "Console.Rollback", m => Console(m) is not null || Table(m) is not null,
            m => (Console(m)?.RollbackCommand ?? Table(m)!.RollbackCommand).Execute(null), "transaction", "undo");
        AddDb(CommandIds.SubmitChanges, "Cmd.SubmitChanges", m => Console(m) is not null || Table(m) is not null,
            m => ((System.Windows.Input.ICommand?)Console(m)?.SubmitResultCommand ?? Table(m)!.SubmitCommand).Execute(null), "save", "apply");
        AddDb(CommandIds.ReloadTable, "Cmd.ReloadTable", m => Table(m) is not null, m => Table(m)!.ReloadCommand.Execute(null), "refresh", "data");
        AddDb(CommandIds.RefreshExplorer, "Cmd.RefreshExplorer", m => Explorer(m).SelectedSource is not null, m => Explorer(m).RefreshCommand.Execute(null), "reload", "metadata");
        AddDb(CommandIds.OpenTable, "Cmd.OpenTable", m => Explorer(m).IsObjectSelected, m => Explorer(m).OpenCommand.Execute(null), "data editor", "view");
        AddDb(CommandIds.QueryTable, "Explorer.QueryInConsole", m => Explorer(m).IsObjectSelected, m => Explorer(m).QueryInConsoleCommand.Execute(null), "select");
        AddDb(CommandIds.NewDataSource, "Explorer.NewConnection", _ => true, m => Explorer(m).NewDataSource(), "connection", "add");
        AddDb(CommandIds.EditDataSource, "Explorer.Edit", m => Explorer(m).IsSourceSelected, m => Explorer(m).EditCommand.Execute(null), "connection", "properties");
        AddDb(CommandIds.Disconnect, "Explorer.Disconnect", m => Explorer(m).SelectedSource?.IsConnected == true, m => Explorer(m).DisconnectCommand.Execute(null), "close connection");

        Add(CommandIds.ToggleZenMode, "Cmd.ZenMode", "Cat.View", m => m.ToggleZenMode(), "distraction free", "editor only");
        services.Commands.Register(new CommandDefinition(CommandIds.GoToLine, loc["Cmd.GoToLine"], loc["Cat.File"], () => active().PromptGoToLine())
        {
            Keywords = ["line number", "column", "jump"],
            CanExecute = () => active().Factory.ActiveDocument is FileDocumentViewModel or QueryConsoleViewModel,
        });
        services.Commands.Register(new CommandDefinition(CommandIds.CopyLink, loc["Cmd.CopyLink"], loc["Cat.Database"], () => active().CopyLink(includeHost: true))
        {
            Keywords = ["share", "uri", "url"],
            CanExecute = () => active().CurrentLink() is not null,
        });
        services.Commands.Register(new CommandDefinition(CommandIds.CopyLinkWithoutHost, loc["Cmd.CopyLinkNoHost"], loc["Cat.Database"], () => active().CopyLink(includeHost: false))
        {
            Keywords = ["share", "uri", "url"],
            CanExecute = () => active().CurrentLink() is not null,
        });
        Add(CommandIds.OpenLink, "Cmd.OpenLink", "Cat.Database", m => m.PromptOpenLink(), "uri", "url", "shared");
        Add(CommandIds.AddFavorite, "Cmd.AddFavorite", "Cat.View", m => m.AddFavorite(), "bookmark", "star");
        for (var n = 1; n <= 9; n++)
        {
            var number = n;
            services.Commands.Register(new CommandDefinition(CommandIds.Favorite(number), loc.Format("Cmd.OpenFavorite", number), loc["Cat.View"], () => active().OpenFavorite(number))
            {
                Keywords = ["bookmark"],
                CanExecute = () => services.Settings.Current.Favorites.Count >= number,
            });
        }

        Add(CommandIds.QueryLog, "Cmd.QueryLog", "Cat.Database", m => m.OpenQueryLog(), "history", "statements", "sql log");
        AddDb(CommandIds.SwitchDataSource, "Cmd.SwitchDataSource", _ => services.DataSources.All.Count > 0, m => m.OpenDataSourceSwitcher(), "connection", "numbered");
        Add(CommandIds.SaveStartupTabs, "Cmd.SaveStartupTabs", "Cat.Window", m => m.Windows?.SaveStartupSet(), "session", "start");
        RegisterFileCommands(services, active);
        DataEditorCommands.Register(services, active);

        services.Search.Add(new SettingsSearchProvider(() => active().Settings.SearchEntries));
        services.Search.Add(new CalculatorSearchProvider(text => active().CopyToClipboard(text)));
        services.Search.Add(new DataSourceSearchProvider(services.DataSources, source => active().RevealDataSource(source)));
        services.Search.Add(new ItemSearchProvider(SearchResultKind.Workspace, () =>
            services.Settings.Current.RecentWorkspaces.Select(path => new SearchItem(Path.GetFileName(Path.TrimEndingDirectorySeparator(path)), path, () => active().OpenWorkspaceFolder(path)))));
        services.Search.Add(new ItemSearchProvider(SearchResultKind.File, () => active().FileItems()));
        services.Search.Add(new ItemSearchProvider(SearchResultKind.DatabaseObject, () => active().DatabaseObjectItems()));
        ConsoleCommands.Register(services, active);
        RegisterQuickLists(services, active);
        RunConfigurationRunner.RegisterCommands(services, active);
        SqlProjectCommands.Register(services, active);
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

    /// <summary>Terminal, query files, Quick Load, SQL bookmarks, Markdown highlight, LightEdit and the file tab's own actions.</summary>
    private static void RegisterFileCommands(AppServices services, Func<MainWindowViewModel> active)
    {
        var loc = Localization.Loc.Instance;
        FileDocumentViewModel? File() => active().Factory.ActiveDocument as FileDocumentViewModel;
        void Add(string id, string titleKey, string categoryKey, Action run, Func<bool> can, params string[] keywords) =>
            services.Commands.Register(new CommandDefinition(id, loc[titleKey], loc[categoryKey], run) { Keywords = keywords, CanExecute = can });

        Add(CommandIds.ShowTerminal, "Terminal.Title", "Cat.View", () => active().ShowTool("terminal"), () => true, "shell", "console", "powershell", "bash", "command line");
        Add(CommandIds.NewQueryFile, "Cmd.NewQueryFile", "Cat.File", () => _ = active().NewQueryFileAsync(), () => true, "script", "sql file", "scratch");
        Add(CommandIds.QuickLoad, "Cmd.QuickLoad", "Cat.File", () => active().QuickLoad(), () => true, "load", "history", "bookmark", "insert");
        Add(CommandIds.BookmarkSql, "Cmd.BookmarkSql", "Cat.File", () => _ = active().BookmarkSqlAsync(), () => active().Factory.ActiveDocument is QueryConsoleViewModel, "save query", "favourite sql");
        Add(CommandIds.Highlight, "Cmd.Highlight", "Cat.File", () => File()!.ToggleHighlight(), () => File() is { IsMarkdown: true, IsEditing: true }, "markdown", "mark", "highlighter");
        Add(CommandIds.LightEdit, "Cmd.LightEdit", "Cat.View", () => active().ToggleLightEdit(), () => File() is not null || active().IsLightEdit, "single file", "lightweight");
        Add(CommandIds.RevertFile, "File.Revert", "Cat.File", () => File()!.RevertCommand.Execute(null), () => File() is { IsModified: true, Path: not null }, "discard", "reload");
        Add(CommandIds.RenameFile, "File.Rename", "Cat.File", () => File()!.RenameCommand.Execute(null), () => File() is { Path: not null }, "move");
        Add(CommandIds.ReaderMode, "File.ReaderMode", "Cat.View", () => File()!.ToggleReaderMode(), () => File() is not null, "read", "rendered");
    }
}
