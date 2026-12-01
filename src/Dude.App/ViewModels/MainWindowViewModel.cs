using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.App.Services;
using Dude.Core.Commands;
using Dude.Core.Notifications;
using Dude.Core.Search;
using Dock.Model.Controls;

namespace Dude.App.ViewModels;

/// <summary>State of the main window: dock layout, header, status bar, overlays and view modes.</summary>
public sealed partial class MainWindowViewModel : ObservableObject
{
    private readonly AppServices _services;

    public MainWindowViewModel(AppServices services)
    {
        ArgumentNullException.ThrowIfNull(services);
        _services = services;
        Factory = new DockFactory(services);
        Layout = Factory.CreateLayout();
        Factory.InitLayout(Layout);
        Palette = new CommandPaletteViewModel(services.Search);
        Settings = new SettingsDocumentViewModel(services, this);
        services.Search.Add(new SettingsSearchProvider(() => Settings.SearchEntries));
        services.Search.Add(new CalculatorSearchProvider(text => ClipboardRequested?.Invoke(this, text)));
        services.Notifications.Posted += (_, p) => Dispatcher.UIThread.Post(() => OnPosted(p.Notification, p.ShowToast));
        services.Commands.Executed += (_, c) => OnCommandExecuted(c);
        if (!services.Settings.Current.Startup.ShowWelcomeOnStartup)
        {
            Factory.CloseDockable(Factory.Welcome);
        }
    }

    public AppServices Services => _services;

    public DockFactory Factory { get; }

    public IRootDock Layout { get; }

    public CommandPaletteViewModel Palette { get; }

    public SettingsDocumentViewModel Settings { get; }

    public ObservableCollection<ToastViewModel> Toasts { get; } = [];

    /// <summary>The window asks the platform clipboard to copy this text.</summary>
    public event EventHandler<string>? ClipboardRequested;

    /// <summary>The window toggles real full screen.</summary>
    public event EventHandler? FullScreenRequested;

    /// <summary>The window closes.</summary>
    public event EventHandler? ExitRequested;

    /// <summary>The window shows a folder picker and calls <see cref="OpenWorkspaceFolder"/>.</summary>
    public event EventHandler? OpenWorkspaceRequested;

    public string Version => _services.Version;

    public string WorkspaceName => _services.Workspaces.Current?.Name ?? Loc.Instance["Header.NoWorkspace"];

    [ObservableProperty]
    public partial int UnreadCount { get; set; }

    [ObservableProperty]
    public partial bool IsFocusMode { get; set; }

    [ObservableProperty]
    public partial bool IsPresenterMode { get; set; }

    [ObservableProperty]
    public partial string? ActionOverlay { get; set; }

    [ObservableProperty]
    public partial string StatusText { get; set; } = string.Empty;

    public bool IsClassicLayout => _services.Settings.Current.Appearance.ClassicLayout;

    /// <summary>Effective zoom: the user's zoom, enlarged while presenting.</summary>
    public double EffectiveZoom => _services.Settings.Current.Appearance.Zoom * (IsPresenterMode ? _services.Settings.Current.Presentation.PresenterScale : 1);

    public string ZoomText => $"{EffectiveZoom * 100:0}%";

    public string UiFontFamily => _services.Settings.Current.Appearance.UiFontFamily;

    public double UiFontSize => _services.Settings.Current.Appearance.UiFontSize;

    public string? BackgroundImage => _services.Settings.Current.Appearance.BackgroundImageFile;

    public double BackgroundOpacity => _services.Settings.Current.Appearance.BackgroundImageOpacity;

    public string SearchHint => Loc.Instance.Format("Header.Search", _services.Keymap.GesturesFor(CommandIds.SearchEverywhere).FirstOrDefault() ?? string.Empty);

    /// <summary>Re-reads settings-dependent properties after the settings change.</summary>
    public void RefreshFromSettings()
    {
        OnPropertyChanged(nameof(IsClassicLayout));
        OnPropertyChanged(nameof(EffectiveZoom));
        OnPropertyChanged(nameof(ZoomText));
        OnPropertyChanged(nameof(UiFontFamily));
        OnPropertyChanged(nameof(UiFontSize));
        OnPropertyChanged(nameof(BackgroundImage));
        OnPropertyChanged(nameof(BackgroundOpacity));
        OnPropertyChanged(nameof(SearchHint));
        OnPropertyChanged(nameof(WorkspaceName));
    }

    public void SetZoom(double zoom)
    {
        _services.Settings.Current.Appearance.Zoom = Math.Round(Math.Clamp(zoom, 0.5, 3.0), 2);
        _services.Settings.Save();
        RefreshFromSettings();
    }

    [RelayCommand]
    public void ZoomIn() => SetZoom(_services.Settings.Current.Appearance.Zoom + 0.1);

    [RelayCommand]
    public void ZoomOut() => SetZoom(_services.Settings.Current.Appearance.Zoom - 0.1);

    [RelayCommand]
    public void ZoomReset() => SetZoom(1.0);

    [RelayCommand]
    public void ToggleFocusMode() => IsFocusMode = !IsFocusMode;

    private readonly List<Dock.Model.Core.IDockable> _hiddenByFocus = [];

    partial void OnIsFocusModeChanged(bool value)
    {
        // Focus mode hides every tool window and leaves only the documents; turning it off restores them.
        if (value)
        {
            _hiddenByFocus.AddRange(Factory.LeftDock.VisibleDockables!.Concat(Factory.BottomDock.VisibleDockables!));
            foreach (var tool in _hiddenByFocus)
            {
                Factory.HideDockable(tool);
            }
        }
        else
        {
            foreach (var tool in _hiddenByFocus)
            {
                Factory.RestoreDockable(tool);
            }

            _hiddenByFocus.Clear();
        }

        StatusText = value ? Loc.Instance["Status.FocusOn"] : string.Empty;
    }

    [RelayCommand]
    public void TogglePresenterMode() => IsPresenterMode = !IsPresenterMode;

    partial void OnIsPresenterModeChanged(bool value)
    {
        OnPropertyChanged(nameof(EffectiveZoom));
        OnPropertyChanged(nameof(ZoomText));
    }

    [RelayCommand]
    public void OpenSettings() => Factory.OpenDocument(Settings);

    [RelayCommand]
    public void ShowWelcome() => Factory.Show(Factory.Welcome);

    [RelayCommand]
    public void ShowTool(string toolId)
    {
        if (IsFocusMode)
        {
            IsFocusMode = false;
        }

        var tool = Factory.AllDockables().First(d => d.Id == toolId);
        Factory.Show(tool);
        if (toolId == "notifications")
        {
            _services.Notifications.MarkAllRead();
            UnreadCount = 0;
        }
    }

    [RelayCommand]
    public void OpenPalette(PaletteMode mode) => Palette.Open(mode);

    /// <summary>Runs a registered command by id (menus and toolbar buttons use this).</summary>
    [RelayCommand]
    public void RunCommand(string commandId) => _services.Commands.TryExecute(commandId);

    public void RequestFullScreen() => FullScreenRequested?.Invoke(this, EventArgs.Empty);

    public void RequestExit() => ExitRequested?.Invoke(this, EventArgs.Empty);

    public void RequestOpenWorkspace() => OpenWorkspaceRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>Opens (or creates, when <paramref name="create"/> is set) a workspace in <paramref name="folder"/>.</summary>
    public void OpenWorkspaceFolder(string folder, bool create = false)
    {
        try
        {
            var workspace = create || !File.Exists(Path.Combine(folder, Dude.Core.Workspaces.Workspace.FileName))
                ? _services.Workspaces.Create(folder, Path.GetFileName(Path.TrimEndingDirectorySeparator(folder)))
                : _services.Workspaces.Open(folder);
            if (_services.Workspaces.TrustOf(workspace.Directory) == Dude.Core.Workspaces.TrustDecision.Untrusted)
            {
                _services.Notifications.Post(Loc.Instance["Workspace.UntrustedTitle"], Loc.Instance.Format("Workspace.UntrustedBody", workspace.Name), NotificationSeverity.Warning, "workspace");
            }

            OnPropertyChanged(nameof(WorkspaceName));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _services.Notifications.Post(Loc.Instance["Workspace.OpenFailed"], ex.Message, NotificationSeverity.Error, "workspace");
        }
    }

    internal void DismissToast(ToastViewModel toast) => Toasts.Remove(toast);

    private void OnPosted(Notification notification, bool showToast)
    {
        UnreadCount = _services.Notifications.UnreadCount;
        if (!showToast)
        {
            return;
        }

        var toast = new ToastViewModel(notification, DismissToast);
        Toasts.Add(toast);
        if (_services.Notifications.AutoCloseAfter(notification) is { } delay)
        {
            DispatcherTimer.RunOnce(() => DismissToast(toast), delay);
        }
    }

    private void OnCommandExecuted(CommandDefinition command)
    {
        if (!IsPresenterMode && !_services.Settings.Current.Presentation.ShowActionOverlay)
        {
            return;
        }

        var gesture = _services.Keymap.GesturesFor(command.Id).FirstOrDefault();
        ActionOverlay = gesture is null ? command.Title : $"{command.Title}  ·  {gesture}";
        DispatcherTimer.RunOnce(() => ActionOverlay = null, TimeSpan.FromSeconds(2.5));
    }
}
