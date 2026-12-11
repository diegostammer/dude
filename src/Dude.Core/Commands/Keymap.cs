namespace Dude.Core.Commands;

/// <summary>A named set of default shortcuts. Gestures use the form "Ctrl+Shift+P"; chords are separated by a space.</summary>
public sealed record KeymapPreset(string Name, string Description, IReadOnlyDictionary<string, IReadOnlyList<string>> Bindings);

/// <summary>Resolves the effective shortcuts: a preset plus the user's overrides.</summary>
public sealed class Keymap
{
    private readonly KeymapPreset _preset;
    private readonly IReadOnlyDictionary<string, List<string>> _overrides;

    public Keymap(KeymapPreset preset, IReadOnlyDictionary<string, List<string>>? overrides = null)
    {
        ArgumentNullException.ThrowIfNull(preset);
        _preset = preset;
        _overrides = overrides ?? new Dictionary<string, List<string>>();
    }

    public string Name => _preset.Name;

    /// <summary>Effective gestures for a command: the override if present (even empty), else the preset's.</summary>
    public IReadOnlyList<string> GesturesFor(string commandId) =>
        _overrides.TryGetValue(commandId, out var custom) ? custom
        : _preset.Bindings.TryGetValue(commandId, out var defaults) ? defaults
        : [];

    /// <summary>Every effective (gesture, command) pair.</summary>
    public IEnumerable<(string Gesture, string CommandId)> Bindings()
    {
        var ids = _preset.Bindings.Keys.Union(_overrides.Keys, StringComparer.Ordinal);
        foreach (var id in ids.Order(StringComparer.Ordinal))
        {
            foreach (var gesture in GesturesFor(id))
            {
                yield return (Normalize(gesture), id);
            }
        }
    }

    /// <summary>Commands bound to the gesture (more than one means a conflict).</summary>
    public IReadOnlyList<string> CommandsFor(string gesture)
    {
        var normalized = Normalize(gesture);
        return [.. Bindings().Where(b => b.Gesture == normalized).Select(b => b.CommandId)];
    }

    /// <summary>Gestures bound to more than one command.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> Conflicts() =>
        Bindings()
            .GroupBy(b => b.Gesture, StringComparer.Ordinal)
            .Where(g => g.Select(b => b.CommandId).Distinct(StringComparer.Ordinal).Count() > 1)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<string>)[.. g.Select(b => b.CommandId).Distinct(StringComparer.Ordinal)], StringComparer.Ordinal);

    /// <summary>
    /// Canonical form: modifiers in the order Ctrl, Alt, Shift, Meta, then the key, each chord part
    /// normalized separately. "shift+ctrl+p" becomes "Ctrl+Shift+P".
    /// </summary>
    public static string Normalize(string gesture)
    {
        ArgumentNullException.ThrowIfNull(gesture);
        var chords = gesture.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return string.Join(' ', chords.Select(NormalizeChord));
    }

    private static readonly string[] ModifierOrder = ["Ctrl", "Alt", "Shift", "Meta"];

    private static readonly Dictionary<string, string> ModifierAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ctrl"] = "Ctrl",
        ["control"] = "Ctrl",
        ["alt"] = "Alt",
        ["option"] = "Alt",
        ["shift"] = "Shift",
        ["meta"] = "Meta",
        ["cmd"] = "Meta",
        ["command"] = "Meta",
        ["win"] = "Meta",
        ["super"] = "Meta",
    };

    private static string NormalizeChord(string chord)
    {
        var parts = chord.Split('+', StringSplitOptions.TrimEntries);
        var modifiers = new HashSet<string>(StringComparer.Ordinal);
        var key = string.Empty;
        foreach (var part in parts)
        {
            if (!ModifierAliases.TryGetValue(part, out var canonical))
            {
                // A bare digit means the top-row key ("1" is the same key as "D1").
                key = part.Length == 1 && char.IsAsciiDigit(part[0]) ? "D" + part
                    : part.Length == 1 ? part.ToUpperInvariant()
                    : char.ToUpperInvariant(part[0]) + part[1..];
            }
            else
            {
                modifiers.Add(canonical);
            }
        }

        var ordered = ModifierOrder.Where(modifiers.Contains);
        // A chord made only of a modifier ("Shift Shift" = double Shift) has no key part.
        return string.Join('+', key.Length == 0 ? ordered : ordered.Append(key));
    }
}

/// <summary>The keymap presets shipped with DUDE.</summary>
public static class KeymapPresets
{
    private static IReadOnlyDictionary<string, IReadOnlyList<string>> Map(params (string Id, string[] Gestures)[] items) =>
        items.ToDictionary(i => i.Id, i => (IReadOnlyList<string>)i.Gestures, StringComparer.Ordinal);

    /// <summary>DUDE's own defaults.</summary>
    public static readonly KeymapPreset Default = new("Default", "DUDE defaults", Map(
        (CommandIds.CommandPalette, ["Ctrl+Shift+P", "F1"]),
        (CommandIds.SearchEverywhere, ["Ctrl+K"]),
        (CommandIds.FindAction, ["Ctrl+Shift+A"]),
        (CommandIds.OpenSettings, ["Ctrl+Comma"]),
        (CommandIds.Switcher, ["Ctrl+Tab"]),
        (CommandIds.ToggleFullScreen, ["F11"]),
        (CommandIds.ToggleFocusMode, ["Ctrl+Shift+F12"]),
        (CommandIds.TogglePresenterMode, ["Ctrl+Alt+P"]),
        (CommandIds.ZoomIn, ["Ctrl+Plus", "Ctrl+Add"]),
        (CommandIds.ZoomOut, ["Ctrl+Minus", "Ctrl+Subtract"]),
        (CommandIds.ZoomReset, ["Ctrl+D0"]),
        (CommandIds.ShowNotifications, ["Ctrl+Shift+N"]),
        (CommandIds.ShowLog, ["Ctrl+Shift+L"]),
        (CommandIds.ShowTasks, ["Ctrl+Alt+T"]),
        (CommandIds.ShowWelcome, ["Ctrl+Shift+H"]),
        (CommandIds.OpenWorkspace, ["Ctrl+O"]),
        (CommandIds.QuickList, ["Ctrl+Q"]),
        (CommandIds.Exit, ["Alt+F4"]),
        (CommandIds.NewWindow, ["Ctrl+Shift+W"]),
        (CommandIds.OpenFile, ["Ctrl+Shift+O"]),
        (CommandIds.CloseTab, ["Ctrl+W", "Ctrl+F4"]),
        (CommandIds.ReopenClosedTab, ["Ctrl+Shift+T"]),
        (CommandIds.NextTab, ["Ctrl+PageDown"]),
        (CommandIds.PreviousTab, ["Ctrl+PageUp"]),
        (CommandIds.MoveTabLeft, ["Ctrl+Shift+PageUp"]),
        (CommandIds.MoveTabRight, ["Ctrl+Shift+PageDown"]),
        (CommandIds.SplitRight, ["Ctrl+Backslash"]),
        (CommandIds.ToggleLeftSidebar, ["Ctrl+B"]),
        (CommandIds.ToggleRightSidebar, ["Ctrl+Alt+B"]),
        (CommandIds.ToggleBottomPanel, ["Ctrl+J"]),
        (CommandIds.ShowProperties, ["Alt+Enter"]),
        (CommandIds.NextPane, ["F6"]),
        (CommandIds.PreviousPane, ["Shift+F6"]),
        (CommandIds.NewFile, ["Ctrl+N"]),
        (CommandIds.SaveFile, ["Ctrl+S"]),
        (CommandIds.SaveFileAs, ["Ctrl+Shift+S"]),
        (CommandIds.RunStatement, ["Ctrl+Enter"]),
        (CommandIds.RunScript, ["Ctrl+Shift+Enter"]),
        (CommandIds.NewConsole, ["Ctrl+Shift+Q"]),
        (CommandIds.FormatSql, ["Ctrl+Alt+L"]),
        (CommandIds.Commit, ["Ctrl+Alt+Shift+Enter"]),
        (CommandIds.Rollback, ["Ctrl+Alt+Shift+Backspace"]),
        (CommandIds.RefreshExplorer, ["Ctrl+F5"]),
        (CommandIds.ReloadTable, ["F5"]),
        (CommandIds.OpenTable, ["F4"]),
        (CommandIds.AddRow, ["Alt+Insert"]),
        (CommandIds.DuplicateRows, ["Ctrl+D"]),
        (CommandIds.DeleteRows, ["Delete"]),
        (CommandIds.SetNull, ["Ctrl+Alt+N"]),
        (CommandIds.UndoEdit, ["Ctrl+Z"]),
        (CommandIds.RedoEdit, ["Ctrl+Y", "Ctrl+Shift+Z"]),
        (CommandIds.CopyRows, ["Ctrl+C"]),
        (CommandIds.PasteRows, ["Ctrl+V"]),
        (CommandIds.FindInGrid, ["Ctrl+Shift+F"]),
        (CommandIds.GoToRow, ["Ctrl+Shift+G"]),
        (CommandIds.EditorBack, ["Alt+Shift+Left"]),
        (CommandIds.EditorForward, ["Alt+Shift+Right"]),
        (CommandIds.ValuePanel, ["Shift+Enter"]),
        (CommandIds.TextView, ["Ctrl+Alt+X"]),
        (ConsoleCommandIds.RunInNewTab, ["Ctrl+Alt+Enter"]),
        (ConsoleCommandIds.RunAndAdvance, ["Ctrl+Shift+Down"]),
        (ConsoleCommandIds.Explain, ["Ctrl+E"]),
        (ConsoleCommandIds.ExplainAnalyze, ["Ctrl+Shift+E"]),
        (ConsoleCommandIds.Evaluate, ["Ctrl+Alt+E"]),
        (ConsoleCommandIds.NextStatement, ["Alt+Down"]),
        (ConsoleCommandIds.PreviousStatement, ["Alt+Up"]),
        (ConsoleCommandIds.SelectStatement, ["Ctrl+Shift+Up"]),
        (ConsoleCommandIds.HistoryPrevious, ["Alt+PageUp"]),
        (ConsoleCommandIds.HistoryNext, ["Alt+PageDown"]),
        (ConsoleCommandIds.AddCaretAbove, ["Ctrl+Alt+Up"]),
        (ConsoleCommandIds.AddCaretBelow, ["Ctrl+Alt+Down"]),
        (ConsoleCommandIds.SelectNextOccurrence, ["Alt+J"]),
        (ConsoleCommandIds.ShowHistory, ["Ctrl+Alt+H"]),
        (ConsoleCommandIds.Complete, ["Ctrl+Space"]),
        (ConsoleCommandIds.ContextHelp, ["Shift+F1"]),
        (ConsoleCommandIds.Find, ["Ctrl+F"]),
        (ConsoleCommandIds.ToggleComment, ["Ctrl+Slash"]),
        (ConsoleCommandIds.UpperCase, ["Ctrl+Shift+U"]),
        (ConsoleCommandIds.InsertUuid, ["Ctrl+Alt+U"]),
        (ConsoleCommandIds.NextOccurrence, ["Ctrl+F3"]),
        (ConsoleCommandIds.PreviousOccurrence, ["Ctrl+Shift+F3"]),
        (ConsoleCommandIds.ToggleBookmark, ["Ctrl+F2"]),
        (ConsoleCommandIds.NextBookmark, ["F2"]),
        (ConsoleCommandIds.WordPartLeft, ["Alt+Left"]),
        (ConsoleCommandIds.WordPartRight, ["Alt+Right"]),
        (ConsoleCommandIds.LookUpObject, ["F12"]),
        (ConsoleCommandIds.GoToDefinition, ["Ctrl+F12"]),
        (ConsoleCommandIds.PeekDefinition, ["Ctrl+Alt+F12"]),
        (ConsoleCommandIds.InsertTemplate, ["Ctrl+Alt+J"]),
        (ConsoleCommandIds.PasteFromStack, ["Ctrl+Shift+V"]),
        (ConsoleCommandIds.ToggleResults, ["Ctrl+Alt+R"]),
        (ConsoleCommandIds.MaximizeResults, ["Ctrl+Shift+M"]),
        (ConsoleCommandIds.FocusResults, ["Alt+Shift+F12"]),
        (ConsoleCommandIds.SelectFirstRows, ["Ctrl+Alt+D1"]),
        (ConsoleCommandIds.CountRows, ["Ctrl+Alt+D2"]),
        (ConsoleCommandIds.SpecifyTemplateValues, ["Ctrl+Alt+Shift+M"]),
        (ConsoleCommandIds.ParameterInfo, ["Ctrl+Shift+Space"]),
        (ConsoleCommandIds.QuickInfo, ["Ctrl+Alt+I"]),
        (ConsoleCommandIds.CompleteWord, ["Ctrl+Alt+Space"]),
        (ConsoleCommandIds.RefreshIntelliSense, ["Ctrl+Shift+R"]),
        (ConsoleCommandIds.MatchingBracket, ["Ctrl+Alt+M"]),
        (ConsoleCommandIds.NavigateBack, ["Ctrl+Alt+Minus"]),
        (ConsoleCommandIds.NavigateForward, ["Ctrl+Alt+Shift+Minus"]),
        (ConsoleCommandIds.FindInSelection, ["Ctrl+Alt+Shift+F"]),
        (ConsoleCommandIds.ShowBookmarks, ["Ctrl+Alt+Shift+B"]),
        (ConsoleCommandIds.ResultsToGrid, ["Ctrl+Alt+Shift+G"]),
        (ConsoleCommandIds.ResultsToText, ["Ctrl+Alt+Shift+X"]),
        (ConsoleCommandIds.ResultsToFile, ["Ctrl+Alt+Shift+O"]),
        (ConsoleCommandIds.QueryShortcut(1), ["Ctrl+Shift+D1"]), (ConsoleCommandIds.QueryShortcut(2), ["Ctrl+Shift+D2"]), (ConsoleCommandIds.QueryShortcut(3), ["Ctrl+Shift+D3"]),
        (ConsoleCommandIds.QueryShortcut(4), ["Ctrl+Shift+D4"]), (ConsoleCommandIds.QueryShortcut(5), ["Ctrl+Shift+D5"]), (ConsoleCommandIds.QueryShortcut(6), ["Ctrl+Shift+D6"]),
        (ConsoleCommandIds.QueryShortcut(7), ["Ctrl+Shift+D7"]), (ConsoleCommandIds.QueryShortcut(8), ["Ctrl+Shift+D8"]), (ConsoleCommandIds.QueryShortcut(9), ["Ctrl+Shift+D9"]),

        (CommandIds.ToggleZenMode, ["Ctrl+Alt+Z"]),
        (CommandIds.ShowTerminal, ["Alt+F12"]),
        (CommandIds.NewQueryFile, ["Ctrl+Alt+Shift+N"]),
        (CommandIds.QuickLoad, ["Ctrl+Alt+O"]),
        (CommandIds.Highlight, ["Ctrl+Alt+K"]),
        (CommandIds.GoToLine, ["Ctrl+G"]),
        (CommandIds.AddFavorite, ["Ctrl+Alt+F"]),
        (CommandIds.QueryLog, ["Ctrl+Alt+Shift+H"]),
        (CommandIds.SwitchDataSource, ["Ctrl+Alt+D"]),
        (CommandIds.Favorite(1), ["Ctrl+D1"]), (CommandIds.Favorite(2), ["Ctrl+D2"]), (CommandIds.Favorite(3), ["Ctrl+D3"]),
        (CommandIds.Favorite(4), ["Ctrl+D4"]), (CommandIds.Favorite(5), ["Ctrl+D5"]), (CommandIds.Favorite(6), ["Ctrl+D6"]),
        (CommandIds.Favorite(7), ["Ctrl+D7"]), (CommandIds.Favorite(8), ["Ctrl+D8"]), (CommandIds.Favorite(9), ["Ctrl+D9"])));

    /// <summary>Shortcuts familiar to users of JetBrains-style IDEs.</summary>
    public static readonly KeymapPreset IdeStyle = Default with
    {
        Name = "IDE-style",
        Description = "Shortcuts familiar from JetBrains-style IDEs",
        Bindings = Override(Default, (CommandIds.SearchEverywhere, ["Shift Shift"]), (CommandIds.OpenSettings, ["Ctrl+Alt+S"]),
            (CommandIds.Switcher, ["Ctrl+Tab"]), (CommandIds.ToggleFocusMode, ["Ctrl+Shift+F12"])),
    };

    /// <summary>Shortcuts familiar to users of Visual Studio-based tools.</summary>
    public static readonly KeymapPreset StudioStyle = Default with
    {
        Name = "Studio-style",
        Description = "Shortcuts familiar from Visual Studio-based tools",
        Bindings = Override(Default, (CommandIds.SearchEverywhere, ["Ctrl+Q"]), (CommandIds.QuickList, ["Ctrl+Alt+Q"]),
            (CommandIds.ToggleFullScreen, ["Shift+Alt+Enter"]), (ConsoleCommandIds.CommentLines, ["Ctrl+K Ctrl+C"]),
            (ConsoleCommandIds.UncommentLines, ["Ctrl+K Ctrl+U"]), (ConsoleCommandIds.InsertTemplate, ["Ctrl+K Ctrl+X"]),
            (ConsoleCommandIds.SurroundWith, ["Ctrl+K Ctrl+S"]), (ConsoleCommandIds.SpecifyTemplateValues, ["Ctrl+Shift+M"]),
            (ConsoleCommandIds.MaximizeResults, ["Ctrl+Alt+Shift+R"]), (ConsoleCommandIds.ShowTemplates, ["Ctrl+Alt+Shift+T"]),
            (ConsoleCommandIds.QuickInfo, ["Ctrl+K Ctrl+I"]), (ConsoleCommandIds.CompleteWord, ["Ctrl+K Ctrl+W"])),
    };

    /// <summary>Emacs-flavoured chords for global actions.</summary>
    public static readonly KeymapPreset EmacsStyle = Default with
    {
        Name = "Emacs-style",
        Description = "Emacs-flavoured chords",
        Bindings = Override(Default, (CommandIds.FindAction, ["Alt+X"]), (CommandIds.OpenWorkspace, ["Ctrl+X Ctrl+F"]),
            (CommandIds.Exit, ["Ctrl+X Ctrl+C"])),
    };

    /// <summary>macOS conventions (Cmd instead of Ctrl).</summary>
    public static readonly KeymapPreset MacOS = Default with
    {
        Name = "macOS",
        Description = "macOS conventions (Command key)",
        Bindings = Default.Bindings.ToDictionary(
            b => b.Key,
            b => (IReadOnlyList<string>)[.. b.Value.Select(g => g.Replace("Ctrl+", "Meta+", StringComparison.Ordinal))],
            StringComparer.Ordinal),
    };

    /// <summary>
    /// For keyboard-only use: every pane, sidebar and tab action has a single-chord shortcut that needs no
    /// mouse and no double-tapped modifiers, and menus open with F10.
    /// </summary>
    public static readonly KeymapPreset KeyboardOnly = Default with
    {
        Name = "Keyboard-only",
        Description = "Everything reachable from the keyboard, no double taps",
        Bindings = Override(Default,
            (CommandIds.SearchEverywhere, ["Ctrl+K", "Alt+S"]),
            (CommandIds.ShowMenu, ["F10"]),
            (CommandIds.ToggleLeftSidebar, ["Ctrl+B", "Alt+D1"]),
            (CommandIds.ToggleBottomPanel, ["Ctrl+J", "Alt+D2"]),
            (CommandIds.ToggleRightSidebar, ["Ctrl+Alt+B", "Alt+D3"]),
            (CommandIds.NextPane, ["F6", "Ctrl+Alt+Right"]),
            (CommandIds.PreviousPane, ["Shift+F6", "Ctrl+Alt+Left"]),
            (CommandIds.ShowContextMenu, ["Shift+F10"])),
    };

    public static IReadOnlyList<KeymapPreset> All { get; } = [Default, IdeStyle, StudioStyle, EmacsStyle, MacOS, KeyboardOnly];

    public static KeymapPreset ByName(string? name) =>
        All.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)) ?? Default;

    private static IReadOnlyDictionary<string, IReadOnlyList<string>> Override(KeymapPreset basePreset, params (string Id, string[] Gestures)[] changes)
    {
        var map = basePreset.Bindings.ToDictionary(b => b.Key, b => b.Value, StringComparer.Ordinal);
        foreach (var (id, gestures) in changes)
        {
            map[id] = gestures;
        }

        return map;
    }
}

/// <summary>Ids of the built-in global commands.</summary>
public static class CommandIds
{
    public const string CommandPalette = "view.commandPalette";
    public const string SearchEverywhere = "view.searchEverywhere";
    public const string FindAction = "view.findAction";
    public const string OpenSettings = "app.settings";
    public const string Switcher = "view.switcher";
    public const string ToggleFullScreen = "view.fullScreen";
    public const string ToggleFocusMode = "view.focusMode";
    public const string TogglePresenterMode = "view.presenterMode";
    public const string ZoomIn = "view.zoomIn";
    public const string ZoomOut = "view.zoomOut";
    public const string ZoomReset = "view.zoomReset";
    public const string ShowNotifications = "view.notifications";
    public const string ShowLog = "view.log";
    public const string ShowFiles = "view.files";
    public const string ShowTasks = "view.tasks";
    public const string ShowWelcome = "view.welcome";
    public const string OpenWorkspace = "file.openWorkspace";
    public const string QuickList = "view.quickList";
    public const string Exit = "app.exit";
    public const string NewWindow = "window.new";
    public const string OpenFile = "file.open";
    public const string OpenRecentScript = "file.openRecent";
    public const string CloseTab = "tab.close";
    public const string CloseOtherTabs = "tab.closeOthers";
    public const string CloseAllTabs = "tab.closeAll";
    public const string CloseTabsToRight = "tab.closeToRight";
    public const string ReopenClosedTab = "tab.reopenClosed";
    public const string PinTab = "tab.pin";
    public const string DuplicateTab = "tab.duplicate";
    public const string RenameTab = "tab.rename";
    public const string NextTab = "tab.next";
    public const string PreviousTab = "tab.previous";
    public const string MoveTabLeft = "tab.moveLeft";
    public const string MoveTabRight = "tab.moveRight";
    public const string SortTabs = "tab.sort";
    public const string SplitRight = "tab.splitRight";
    public const string SplitDown = "tab.splitDown";
    public const string FloatTab = "tab.float";
    public const string TabsTop = "tab.layoutTop";
    public const string TabsLeft = "tab.layoutLeft";
    public const string ToggleLeftSidebar = "view.leftSidebar";
    public const string ToggleRightSidebar = "view.rightSidebar";
    public const string ToggleBottomPanel = "view.bottomPanel";
    public const string ShowProperties = "view.properties";
    public const string NextPane = "view.nextPane";
    public const string PreviousPane = "view.previousPane";
    public const string ShowMenu = "view.menu";
    public const string ShowContextMenu = "view.contextMenu";
    public const string NewFile = "file.new";
    public const string NewModel = "model.new";
    public const string OpenModel = "model.open";
    public const string ModelFromDatabase = "model.fromDatabase";
    public const string SaveFile = "file.save";
    public const string SaveFileAs = "file.saveAs";
    public const string KeymapSettings = "app.settings.keymap";
    public const string AppearanceSettings = "app.settings.appearance";
    public const string ExportSettings = "app.settings.export";
    public const string ImportSettings = "app.settings.import";
    public const string SupportBundle = "app.diagnostics.bundle";
    public const string ClearCaches = "app.diagnostics.clearCaches";
    public const string CopySystemInfo = "app.diagnostics.copySystemInfo";
    public const string OpenLogFile = "app.diagnostics.openLog";

    // Database actions: each runs on the active tab (console or table editor) or the explorer's selection.
    public const string RunStatement = "db.runStatement";
    public const string RunScript = "db.runScript";
    public const string CancelQuery = "db.cancelQuery";
    public const string NewConsole = "db.newConsole";
    public const string FormatSql = "db.format";

    public const string DebugRoutine = "db.debugRoutine";

    public const string RunRoutine = "db.runRoutine";

    public const string InspectScript = "db.inspect";
    public const string Commit = "db.commit";
    public const string Rollback = "db.rollback";
    public const string SubmitChanges = "db.submitChanges";
    public const string ReloadTable = "db.reloadTable";
    public const string RefreshExplorer = "db.refreshExplorer";
    public const string OpenTable = "db.openTable";
    public const string QueryTable = "db.queryTable";
    public const string NewDataSource = "db.newDataSource";
    public const string EditDataSource = "db.editDataSource";
    public const string Disconnect = "db.disconnect";
    public const string SwitchDataSource = "db.switchDataSource";
    public const string ToggleZenMode = "view.zenMode";
    public const string GoToLine = "edit.goToLine";
    public const string CopyLink = "link.copy";
    public const string CopyLinkWithoutHost = "link.copyWithoutHost";
    public const string OpenLink = "link.open";
    public const string AddFavorite = "favorite.add";
    public const string QueryLog = "view.queryLog";
    public const string SaveStartupTabs = "app.saveStartupTabs";
    public const string ShowTerminal = "view.terminal";
    public const string NewQueryFile = "file.newQuery";
    public const string QuickLoad = "editor.quickLoad";
    public const string BookmarkSql = "editor.bookmarkSql";
    public const string Highlight = "editor.highlight";
    public const string LightEdit = "view.lightEdit";
    public const string RevertFile = "file.revert";
    public const string RenameFile = "file.rename";
    public const string ReaderMode = "view.readerMode";

    /// <summary>Command id that opens the n-th favourite (1–9).</summary>
    public static string Favorite(int number) => "favorite." + number.ToString(System.Globalization.CultureInfo.InvariantCulture);

    // Data editor actions: they run on the active data editor (grid edits only while its grid has the focus).
    public const string AddRow = "table.addRow";
    public const string DuplicateRows = "table.duplicateRows";
    public const string DeleteRows = "table.deleteRows";
    public const string SetNull = "table.setNull";
    public const string UndoEdit = "table.undo";
    public const string RedoEdit = "table.redo";
    public const string CopyRows = "table.copy";
    public const string PasteRows = "table.paste";
    public const string FindInGrid = "table.find";
    public const string GoToRow = "table.goToRow";
    public const string EditorBack = "table.back";
    public const string EditorForward = "table.forward";
    public const string ExportData = "table.export";
    public const string ValuePanel = "table.valuePanel";
    public const string TextView = "table.textView";

    /// <summary>Command id that opens the user's quick list called <paramref name="name"/>.</summary>
    public static string QuickListNamed(string name) => "quickList." + name;
}
