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
                key = part.Length == 1 ? part.ToUpperInvariant() : char.ToUpperInvariant(part[0]) + part[1..];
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
        (CommandIds.ShowTasks, ["Ctrl+Shift+T"]),
        (CommandIds.ShowWelcome, ["Ctrl+Shift+H"]),
        (CommandIds.OpenWorkspace, ["Ctrl+O"]),
        (CommandIds.QuickList, ["Ctrl+Q"]),
        (CommandIds.Exit, ["Alt+F4"])));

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
            (CommandIds.ToggleFullScreen, ["Shift+Alt+Enter"])),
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

    public static IReadOnlyList<KeymapPreset> All { get; } = [Default, IdeStyle, StudioStyle, EmacsStyle, MacOS];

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
    public const string ShowTasks = "view.tasks";
    public const string ShowWelcome = "view.welcome";
    public const string OpenWorkspace = "file.openWorkspace";
    public const string QuickList = "view.quickList";
    public const string Exit = "app.exit";
}
