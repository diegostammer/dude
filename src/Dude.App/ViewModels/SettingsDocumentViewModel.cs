using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.App.Services;
using Dude.Core.Commands;
using Dude.Core.Diagnostics;
using Dude.Core.Notifications;
using Dude.Core.Search;
using Dude.Core.Settings;
using Dock.Model.Mvvm.Controls;
using Microsoft.Extensions.Logging;

namespace Dude.App.ViewModels;

/// <summary>A page in the settings tree.</summary>
public sealed record SettingsPage(string Id, string TitleKey)
{
    public string Title => Loc.Instance[TitleKey];
}

/// <summary>One row of the keymap editor.</summary>
public sealed partial class ShortcutRowViewModel(CommandDefinition command, string gestures, bool conflict) : ObservableObject
{
    public string CommandId => command.Id;

    public string Title => command.Title;

    public string Category => command.Category;

    [ObservableProperty]
    public partial string Gestures { get; set; } = gestures;

    public bool HasConflict => conflict;
}

/// <summary>Unified settings editor (a document tab). Every change is saved immediately.</summary>
public sealed partial class SettingsDocumentViewModel : Document
{
    private readonly AppServices _services;
    private readonly MainWindowViewModel _main;

    public SettingsDocumentViewModel(AppServices services, MainWindowViewModel main)
    {
        _services = services;
        _main = main;
        Id = "settings";
        Title = Loc.Instance["Settings.Tab"];
        CanClose = true;
        SelectedPage = Pages[0];
        RefreshShortcuts();
    }

    private AppSettings S => _services.Settings.Current;

    /// <summary>Raised when appearance options change, so the application re-applies theme and fonts.</summary>
    public event EventHandler? AppearanceChanged;

    public IReadOnlyList<SettingsPage> Pages { get; } =
    [
        new("appearance", "Settings.Page.Appearance"),
        new("language", "Settings.Page.Language"),
        new("keymap", "Settings.Page.Keymap"),
        new("notifications", "Settings.Page.Notifications"),
        new("passwords", "Settings.Page.Passwords"),
        new("network", "Settings.Page.Network"),
        new("startup", "Settings.Page.Startup"),
        new("presentation", "Settings.Page.Presentation"),
        new("advanced", "Settings.Page.Advanced"),
        new("diagnostics", "Settings.Page.Diagnostics"),
    ];

    [ObservableProperty]
    public partial SettingsPage SelectedPage { get; set; }

    [ObservableProperty]
    public partial string Filter { get; set; } = string.Empty;

    /// <summary>Pages that match the filter (speed search over page titles and their options).</summary>
    public IEnumerable<SettingsPage> VisiblePages =>
        Filter.Length == 0 ? Pages
        : Pages.Where(p => SearchEntries.Any(e => e.Page == p.Title && FuzzyMatcher.Score(Filter, e.Title) is not null)
                           || FuzzyMatcher.Score(Filter, p.Title) is not null);

    partial void OnFilterChanged(string value) => OnPropertyChanged(nameof(VisiblePages));

    /// <summary>Options searchable from Search Everywhere and the settings filter.</summary>
    public IEnumerable<SettingsEntry> SearchEntries =>
    [
        Entry("appearance", "Settings.Theme"), Entry("appearance", "Settings.Accent"), Entry("appearance", "Settings.UiFont"),
        Entry("appearance", "Settings.EditorFont"), Entry("appearance", "Settings.Zoom"), Entry("appearance", "Settings.BackgroundImage"),
        Entry("appearance", "Settings.ClassicLayout"), Entry("appearance", "Settings.CustomTheme"),
        Entry("language", "Settings.Language"),
        Entry("keymap", "Settings.KeymapPreset"), Entry("keymap", "Settings.Shortcuts"), Entry("keymap", "Settings.QuickLists"),
        Entry("notifications", "Settings.AutoClose"), Entry("notifications", "Settings.ShowToasts"), Entry("notifications", "Settings.MutedGroups"),
        Entry("passwords", "Settings.PasswordStorage"),
        Entry("network", "Settings.Proxy"), Entry("network", "Settings.Certificates"),
        Entry("startup", "Settings.ShowWelcome"), Entry("startup", "Settings.RestoreLayout"), Entry("startup", "Settings.MultipleInstances"),
        Entry("startup", "Settings.ReopenWorkspace"),
        Entry("presentation", "Settings.PresenterScale"), Entry("presentation", "Settings.ActionOverlay"),
        Entry("advanced", "Settings.Preview"), Entry("advanced", "Settings.LogLevel"), Entry("advanced", "Settings.AdvancedOptions"),
        Entry("advanced", "Settings.Confirmations"),
        Entry("diagnostics", "Settings.SupportBundle"), Entry("diagnostics", "Settings.ClearCaches"), Entry("diagnostics", "Settings.Folders"),
        Entry("diagnostics", "Settings.ExportImport"),
    ];

    private SettingsEntry Entry(string pageId, string key)
    {
        var page = Pages.First(p => p.Id == pageId);
        return new SettingsEntry(Loc.Instance[key], page.Title, () => Open(pageId));
    }

    /// <summary>Opens the settings tab on a page.</summary>
    public void Open(string pageId)
    {
        SelectedPage = Pages.First(p => p.Id == pageId);
        _main.OpenSettings();
    }

    private void Save(bool appearance = false)
    {
        _services.Settings.Save();
        _main.RefreshFromSettings();
        if (appearance)
        {
            AppearanceChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    // ---- Appearance -------------------------------------------------------------------------

    public IReadOnlyList<ThemeMode> Themes { get; } = Enum.GetValues<ThemeMode>();

    public ThemeMode Theme
    {
        get => S.Appearance.Theme;
        set { S.Appearance.Theme = value; Save(appearance: true); OnPropertyChanged(); }
    }

    public string AccentColor
    {
        get => S.Appearance.AccentColor;
        set { S.Appearance.AccentColor = value; Save(appearance: true); OnPropertyChanged(); }
    }

    public string UiFontFamily
    {
        get => S.Appearance.UiFontFamily;
        set { S.Appearance.UiFontFamily = value; Save(appearance: true); OnPropertyChanged(); }
    }

    public double UiFontSize
    {
        get => S.Appearance.UiFontSize;
        set { S.Appearance.UiFontSize = Math.Clamp(value, 9, 32); Save(appearance: true); OnPropertyChanged(); }
    }

    public string EditorFontFamily
    {
        get => S.Appearance.EditorFontFamily;
        set { S.Appearance.EditorFontFamily = value; Save(); OnPropertyChanged(); }
    }

    public double EditorFontSize
    {
        get => S.Appearance.EditorFontSize;
        set { S.Appearance.EditorFontSize = Math.Clamp(value, 8, 48); Save(); OnPropertyChanged(); }
    }

    public double ZoomPercent
    {
        get => S.Appearance.Zoom * 100;
        set { _main.SetZoom(value / 100); OnPropertyChanged(); }
    }

    public string? BackgroundImageFile
    {
        get => S.Appearance.BackgroundImageFile;
        set { S.Appearance.BackgroundImageFile = string.IsNullOrWhiteSpace(value) ? null : value; Save(); OnPropertyChanged(); }
    }

    public double BackgroundImageOpacity
    {
        get => S.Appearance.BackgroundImageOpacity * 100;
        set { S.Appearance.BackgroundImageOpacity = Math.Clamp(value / 100, 0, 1); Save(); OnPropertyChanged(); }
    }

    public string? CustomThemeFile
    {
        get => S.Appearance.CustomThemeFile;
        set { S.Appearance.CustomThemeFile = string.IsNullOrWhiteSpace(value) ? null : value; Save(appearance: true); OnPropertyChanged(); }
    }

    public bool ClassicLayout
    {
        get => S.Appearance.ClassicLayout;
        set { S.Appearance.ClassicLayout = value; Save(); OnPropertyChanged(); }
    }

    // ---- Language ---------------------------------------------------------------------------

    public IReadOnlyList<LanguageItem> Languages => Loc.Languages;

    public LanguageItem Language
    {
        get => Loc.Languages.FirstOrDefault(l => l.Key == S.Language, Loc.Languages[0]);
        set
        {
            S.Language = value.Key;
            Loc.Instance.SetLanguage(value.Key);
            Save();
            OnPropertyChanged();
            OnPropertyChanged(nameof(Pages));
        }
    }

    // ---- Keymap -----------------------------------------------------------------------------

    public IReadOnlyList<string> KeymapPresets { get; } = [.. Dude.Core.Commands.KeymapPresets.All.Select(p => p.Name)];

    public string KeymapPreset
    {
        get => S.Keymap;
        set { S.Keymap = value; Save(); RefreshShortcuts(); OnPropertyChanged(); }
    }

    public ObservableCollection<ShortcutRowViewModel> Shortcuts { get; } = [];

    [ObservableProperty]
    public partial ShortcutRowViewModel? SelectedShortcut { get; set; }

    /// <summary>Replaces the shortcuts of the selected command ("Ctrl+K, Alt+F2"; empty removes them).</summary>
    [RelayCommand]
    public void ApplyShortcut()
    {
        if (SelectedShortcut is not { } row)
        {
            return;
        }

        S.Shortcuts[row.CommandId] = [.. row.Gestures.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(Keymap.Normalize)];
        Save();
        RefreshShortcuts();
    }

    [RelayCommand]
    public void ResetShortcuts()
    {
        S.Shortcuts.Clear();
        Save();
        RefreshShortcuts();
    }

    public void RefreshShortcuts()
    {
        var keymap = _services.Keymap;
        var conflicts = keymap.Conflicts();
        Shortcuts.Clear();
        foreach (var command in _services.Commands.All.OrderBy(c => c.Category, StringComparer.CurrentCulture).ThenBy(c => c.Title, StringComparer.CurrentCulture))
        {
            var gestures = keymap.GesturesFor(command.Id);
            Shortcuts.Add(new ShortcutRowViewModel(command, string.Join(", ", gestures), gestures.Any(g => conflicts.ContainsKey(Keymap.Normalize(g)))));
        }
    }

    // ---- Notifications ----------------------------------------------------------------------

    public int AutoCloseSeconds
    {
        get => S.Notifications.AutoCloseSeconds;
        set { S.Notifications.AutoCloseSeconds = Math.Clamp(value, 0, 120); Save(); OnPropertyChanged(); }
    }

    public bool ShowToasts
    {
        get => S.Notifications.ShowToasts;
        set { S.Notifications.ShowToasts = value; Save(); OnPropertyChanged(); }
    }

    public string MutedGroups
    {
        get => string.Join(", ", S.Notifications.MutedGroups);
        set { S.Notifications.MutedGroups = [.. value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)]; Save(); OnPropertyChanged(); }
    }

    // ---- Passwords --------------------------------------------------------------------------

    public IReadOnlyList<PasswordStorage> PasswordStorages { get; } = Enum.GetValues<PasswordStorage>();

    public PasswordStorage PasswordStorage
    {
        get => S.Security.PasswordStorage;
        set { S.Security.PasswordStorage = value; Save(); OnPropertyChanged(); }
    }

    // ---- Network ----------------------------------------------------------------------------

    public IReadOnlyList<ProxyMode> ProxyModes { get; } = Enum.GetValues<ProxyMode>();

    public ProxyMode ProxyMode
    {
        get => S.Proxy.Mode;
        set { S.Proxy.Mode = value; Save(); OnPropertyChanged(); OnPropertyChanged(nameof(IsManualProxy)); }
    }

    public bool IsManualProxy => S.Proxy.Mode == ProxyMode.Manual;

    public string? ProxyHost
    {
        get => S.Proxy.Host;
        set { S.Proxy.Host = value; Save(); OnPropertyChanged(); }
    }

    public int ProxyPort
    {
        get => S.Proxy.Port;
        set { S.Proxy.Port = Math.Clamp(value, 1, 65535); Save(); OnPropertyChanged(); }
    }

    public string ProxyBypass
    {
        get => string.Join(", ", S.Proxy.Bypass);
        set { S.Proxy.Bypass = [.. value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)]; Save(); OnPropertyChanged(); }
    }

    public string TrustedCertificates
    {
        get => string.Join(Environment.NewLine, S.Security.TrustedCertificateFiles);
        set { S.Security.TrustedCertificateFiles = [.. value.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)]; Save(); OnPropertyChanged(); }
    }

    // ---- Startup ----------------------------------------------------------------------------

    public bool ShowWelcomeOnStartup
    {
        get => S.Startup.ShowWelcomeOnStartup;
        set { S.Startup.ShowWelcomeOnStartup = value; Save(); OnPropertyChanged(); }
    }

    public bool RestoreLayout
    {
        get => S.Startup.RestoreLayout;
        set { S.Startup.RestoreLayout = value; Save(); OnPropertyChanged(); }
    }

    public bool AllowMultipleInstances
    {
        get => S.Startup.AllowMultipleInstances;
        set { S.Startup.AllowMultipleInstances = value; Save(); OnPropertyChanged(); }
    }

    public bool ReopenLastWorkspace
    {
        get => S.Startup.ReopenLastWorkspace;
        set { S.Startup.ReopenLastWorkspace = value; Save(); OnPropertyChanged(); }
    }

    // ---- Presentation -----------------------------------------------------------------------

    public double PresenterScalePercent
    {
        get => S.Presentation.PresenterScale * 100;
        set { S.Presentation.PresenterScale = Math.Clamp(value / 100, 1, 3); Save(); OnPropertyChanged(); }
    }

    public bool ShowActionOverlay
    {
        get => S.Presentation.ShowActionOverlay;
        set { S.Presentation.ShowActionOverlay = value; Save(); OnPropertyChanged(); }
    }

    // ---- Advanced ---------------------------------------------------------------------------

    public bool PreviewFeatures
    {
        get => S.PreviewFeatures;
        set { S.PreviewFeatures = value; Save(); OnPropertyChanged(); }
    }

    public IReadOnlyList<LogLevel> LogLevels { get; } = [LogLevel.Trace, LogLevel.Debug, LogLevel.Information, LogLevel.Warning, LogLevel.Error, LogLevel.Critical];

    public LogLevel LogLevel
    {
        get => S.LogLevel;
        set { S.LogLevel = value; Save(); OnPropertyChanged(); }
    }

    /// <summary>Advanced options as "key = value" lines.</summary>
    public string AdvancedOptions
    {
        get => string.Join(Environment.NewLine, S.Advanced.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => $"{kv.Key} = {kv.Value}"));
        set
        {
            S.Advanced = value.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(line => line.Split('=', 2, StringSplitOptions.TrimEntries))
                .Where(parts => parts.Length == 2 && parts[0].Length > 0)
                .GroupBy(parts => parts[0], StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.Last()[1], StringComparer.Ordinal);
            Save();
            OnPropertyChanged();
        }
    }

    public int SuppressedConfirmationCount => S.SuppressedConfirmations.Count;

    [RelayCommand]
    public void ResetConfirmations()
    {
        S.SuppressedConfirmations.Clear();
        Save();
        OnPropertyChanged(nameof(SuppressedConfirmationCount));
    }

    // ---- Diagnostics ------------------------------------------------------------------------

    public string ConfigFolder => _services.Paths.Config;

    public string DataFolder => _services.Paths.Data;

    public string CacheFolder => _services.Paths.Cache;

    public string LogsFolder => _services.Paths.Logs;

    public bool IsPortable => _services.Paths.Portable;

    [RelayCommand]
    public void CreateSupportBundle()
    {
        var file = Path.Combine(_services.Paths.Logs, $"dude-support-{DateTime.Now:yyyyMMdd-HHmmss}.zip");
        _services.Tasks.Run(Loc.Instance["Settings.SupportBundle"], (_, _) =>
        {
            DiagnosticsTools.CreateSupportBundle(_services.Paths, _services.Version, file);
            _services.Notifications.Post(Loc.Instance["Settings.SupportBundle"], Loc.Instance.Format("Diagnostics.BundleCreated", file), NotificationSeverity.Success, "diagnostics");
            return Task.CompletedTask;
        });
    }

    [RelayCommand]
    public void ClearCaches()
    {
        var freed = DiagnosticsTools.ClearCaches(_services.Paths);
        _services.Notifications.Post(Loc.Instance["Settings.ClearCaches"], Loc.Instance.Format("Diagnostics.CachesCleared", freed / 1024), NotificationSeverity.Success, "diagnostics");
    }

    [RelayCommand]
    public void ExportSettings(string file)
    {
        _services.Settings.Export(file);
        _services.Notifications.Post(Loc.Instance["Settings.ExportImport"], Loc.Instance.Format("Diagnostics.Exported", file), NotificationSeverity.Success, "settings");
    }

    [RelayCommand]
    public void ImportSettings(string file)
    {
        _services.Settings.Import(file);
        Loc.Instance.SetLanguage(S.Language);
        Save(appearance: true);
        RefreshShortcuts();
        OnPropertyChanged(string.Empty);
    }

    [RelayCommand]
    public void ResetSettings()
    {
        _services.Settings.Reset();
        Loc.Instance.SetLanguage(S.Language);
        Save(appearance: true);
        RefreshShortcuts();
        OnPropertyChanged(string.Empty);
    }
}

/// <summary>Shows a settings page when its id equals the converter parameter.</summary>
public static class PageConverter
{
    public static readonly Avalonia.Data.Converters.IValueConverter Is =
        new Avalonia.Data.Converters.FuncValueConverter<string?, string?, bool>((id, page) => id == page);
}
