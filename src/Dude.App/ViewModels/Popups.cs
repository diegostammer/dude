using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dock.Model.Core;

namespace Dude.App.ViewModels;

/// <summary>One entry of the switcher: an open tab or a tool window.</summary>
public sealed record SwitcherItem(IDockable Dockable, string Title, bool IsTool);

/// <summary>
/// The switcher popup (Ctrl+Tab): lists open tabs and tool windows, most recently used first. Holding
/// Ctrl and pressing Tab again moves down, Shift+Tab moves up, releasing Ctrl (or Enter) switches.
/// </summary>
public sealed partial class SwitcherViewModel(Func<IReadOnlyList<IDockable>> source, Action<IDockable> activate) : ObservableObject
{
    public ObservableCollection<SwitcherItem> Documents { get; } = [];

    public ObservableCollection<SwitcherItem> Tools { get; } = [];

    [ObservableProperty]
    public partial bool IsOpen { get; set; }

    /// <summary>
    /// The highlighted entry. The tabs list and the tool windows list both show it, and the list that does not hold
    /// it reports "nothing selected"; that is ignored, so the highlight stays.
    /// </summary>
    public SwitcherItem? Selected
    {
        get => _selected;
        set
        {
            if (value is not null)
            {
                SetProperty(ref _selected, value);
            }
        }
    }

    private SwitcherItem? _selected;

    private List<SwitcherItem> _order = [];

    /// <summary>Opens the popup with the previously used item selected, or moves on when already open.</summary>
    public void OpenOrNext(int delta = 1)
    {
        if (IsOpen)
        {
            Move(delta);
            return;
        }

        _order = [.. source().Select(d => new SwitcherItem(d, d.Title ?? d.Id ?? string.Empty, d is Dock.Model.Controls.ITool))];
        Documents.Clear();
        Tools.Clear();
        foreach (var item in _order)
        {
            (item.IsTool ? Tools : Documents).Add(item);
        }

        // Keep the visual order (tabs first) for keyboard movement.
        _order = [.. Documents, .. Tools];
        var recent = source();
        var start = _order.Count > 1 && recent.Count > 1 ? _order.FindIndex(i => i.Dockable == recent[1]) : 0;
        if (_order.Count == 0)
        {
            SetProperty(ref _selected, null, nameof(Selected));
        }
        else
        {
            Selected = _order[Math.Max(0, start)];
        }

        if (delta < 0 && _order.Count > 0)
        {
            Selected = _order[^1];
        }

        IsOpen = _order.Count > 0;
    }

    public void Move(int delta)
    {
        if (_order.Count == 0)
        {
            return;
        }

        var index = Selected is null ? 0 : _order.IndexOf(Selected);
        Selected = _order[(index + delta + _order.Count) % _order.Count];
    }

    /// <summary>Switches to the selected item and closes.</summary>
    [RelayCommand]
    public void Commit()
    {
        if (!IsOpen)
        {
            return;
        }

        IsOpen = false;
        if (Selected is { } item)
        {
            activate(item.Dockable);
        }
    }

    [RelayCommand]
    public void Cancel() => IsOpen = false;
}

/// <summary>A one-line input popup (rename tab, open file by path) with optional suggestions.</summary>
public sealed partial class PromptViewModel : ObservableObject
{
    private Action<string>? _accept;
    private Func<string, IEnumerable<string>>? _suggest;

    [ObservableProperty]
    public partial bool IsOpen { get; set; }

    [ObservableProperty]
    public partial string Title { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Text { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string? SelectedSuggestion { get; set; }

    /// <summary>Masks the text (passwords).</summary>
    [ObservableProperty]
    public partial bool IsSecret { get; set; }

    /// <summary>Shows a "save password" check box (<see cref="Save"/>).</summary>
    [ObservableProperty]
    public partial bool CanSave { get; set; }

    [ObservableProperty]
    public partial bool Save { get; set; }

    /// <summary>Shows a "Browse…" button that opens the native picker.</summary>
    [ObservableProperty]
    public partial bool CanBrowse { get; set; }

    public ObservableCollection<string> Suggestions { get; } = [];

    public event EventHandler? BrowseRequested;

    public void Open(string title, string text, Action<string> accept, Func<string, IEnumerable<string>>? suggest = null, bool canBrowse = false)
    {
        // A new prompt replaces a pending secret question, which then counts as cancelled.
        var pending = _cancel;
        _cancel = null;
        pending?.Invoke();
        IsSecret = false;
        CanSave = false;
        Title = title;
        _accept = accept;
        _suggest = suggest;
        CanBrowse = canBrowse;
        Text = text;
        RefreshSuggestions();
        IsOpen = true;
    }

    partial void OnTextChanged(string value) => RefreshSuggestions();

    partial void OnSelectedSuggestionChanged(string? value)
    {
        if (value is not null)
        {
            Text = value;
        }
    }

    private void RefreshSuggestions()
    {
        Suggestions.Clear();
        foreach (var suggestion in _suggest?.Invoke(Text).Take(12) ?? [])
        {
            Suggestions.Add(suggestion);
        }
    }

    /// <summary>Completes the text with the first suggestion (Tab key).</summary>
    public void Complete()
    {
        if (Suggestions.Count > 0)
        {
            Text = Suggestions[0];
        }
    }

    [RelayCommand]
    public void Accept()
    {
        if (!IsOpen)
        {
            return;
        }

        IsOpen = false;
        _accept?.Invoke(Text);
    }

    [RelayCommand]
    public void Cancel()
    {
        IsOpen = false;
        _cancel?.Invoke();
        _cancel = null;
    }

    private Action? _cancel;

    /// <summary>Asks for a line of text; returns it, or null when cancelled.</summary>
    public Task<string?> AskAsync(string title, string text, Func<string, IEnumerable<string>>? suggest = null)
    {
        var answer = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        Open(title, text, value =>
        {
            _cancel = null;
            answer.TrySetResult(value);
        }, suggest);
        _cancel = () => answer.TrySetResult(null);
        return answer.Task;
    }

    /// <summary>Asks for a secret (masked); returns the text and the "save" choice, or null when cancelled.</summary>
    public Task<(string Text, bool Save)?> AskSecretAsync(string title, bool canSave)
    {
        var answer = new TaskCompletionSource<(string, bool)?>(TaskCreationOptions.RunContinuationsAsynchronously);
        Open(title, string.Empty, text =>
        {
            _cancel = null;
            answer.TrySetResult((text, Save));
        });
        IsSecret = true;
        CanSave = canSave;
        Save = canSave;
        _cancel = () => answer.TrySetResult(null);
        return answer.Task;
    }

    [RelayCommand]
    public void Browse() => BrowseRequested?.Invoke(this, EventArgs.Empty);
}

/// <summary>A tool window button on a window edge: shows the tool's icon, lights up while it is open.</summary>
public sealed partial class ToolStripeItem(IDockable tool, string icon, Func<string?> shortcut, Action toggle) : ObservableObject
{
    public IDockable Tool => tool;

    public string Icon => icon;

    public string ToolTip => shortcut() is { } gesture ? $"{tool.Title}  ({gesture})" : tool.Title ?? string.Empty;

    [ObservableProperty]
    public partial bool IsVisible { get; set; }

    [RelayCommand]
    public void Toggle() => toggle();
}

/// <summary>
/// A yes/no question over the window (delete a data source, trust an SSH host key, reset settings). Questions with an
/// id offer "Don't ask again": once answered "yes" with it ticked, they are answered "yes" without asking until the
/// user resets confirmations in Settings → Advanced.
/// </summary>
public sealed partial class ConfirmViewModel(Dude.Core.Settings.SettingsStore? settings = null) : ObservableObject
{
    private TaskCompletionSource<bool>? _answer;
    private string? _suppressId;

    [ObservableProperty]
    public partial bool IsOpen { get; set; }

    [ObservableProperty]
    public partial string Title { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Message { get; set; } = string.Empty;

    /// <summary>Shows the "Don't ask again" check box.</summary>
    [ObservableProperty]
    public partial bool CanSuppress { get; set; }

    /// <summary>"Don't ask again" is ticked.</summary>
    [ObservableProperty]
    public partial bool Suppress { get; set; }

    /// <summary>Shows the question; a question already open is answered "no" first.</summary>
    public Task<bool> AskAsync(string title, string message) => AskAsync(title, message, null);

    /// <summary>Shows a question the user may turn off (<paramref name="suppressId"/>), or answers "yes" when they did.</summary>
    public Task<bool> AskAsync(string title, string message, string? suppressId)
    {
        if (suppressId is not null && settings?.Current.SuppressedConfirmations.Contains(suppressId) == true)
        {
            return Task.FromResult(true);
        }

        _answer?.TrySetResult(false);
        _answer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _suppressId = suppressId;
        CanSuppress = suppressId is not null && settings is not null;
        Suppress = false;
        Title = title;
        Message = message;
        IsOpen = true;
        return _answer.Task;
    }

    [RelayCommand]
    public void Yes() => Answer(true);

    [RelayCommand]
    public void No() => Answer(false);

    private void Answer(bool yes)
    {
        IsOpen = false;
        if (yes && Suppress && CanSuppress)
        {
            settings!.Current.SuppressedConfirmations.Add(_suppressId!);
            settings.Save();
        }

        var answer = _answer;
        _answer = null;
        answer?.TrySetResult(yes);
    }
}

/// <summary>A colour and an icon chosen for a folder, data source or connection type (null = the default).</summary>
public sealed record Appearance(string? Color, string? Icon);

/// <summary>A colour swatch of the appearance picker (null: no colour of its own).</summary>
public sealed record ColorChoice(string? Hex)
{
    /// <summary>Tooltip and accessible name: the hex value, or "no colour".</summary>
    public string Label => Hex ?? Localization.Loc.Instance["Appearance.NoColor"];
}

/// <summary>The colour and icon picker over the window: swatches or a #RRGGBB value, and a grid of icons.</summary>
public sealed partial class AppearanceViewModel : ObservableObject
{
    private TaskCompletionSource<Appearance?>? _answer;

    /// <summary>Swatches that read well on light and dark themes; the first one means "no colour of its own".</summary>
    public static IReadOnlyList<ColorChoice> Palette { get; } =
    [
        .. new[]
        {
            null, "#F85149", "#FB8F44", "#D29922", "#E3B341", "#3FB950", "#2DA44E", "#39C5CF", "#58A6FF", "#5B8DEF",
            "#A371F7", "#DB61A2", "#8B949E", "#6E4B3A",
        }.Select(hex => new ColorChoice(hex)),
    ];

    /// <summary>Icons offered for folders, data sources and connection types.</summary>
    public static IReadOnlyList<string> Icons { get; } =
    [
        "Folder", "Database", "Server", "Cloud", "HardDrive", "Container", "Cpu", "Globe", "House", "Building",
        "Factory", "Warehouse", "Landmark", "School", "GraduationCap", "Briefcase", "Wallet", "ShoppingCart", "Truck",
        "Users", "User", "Mail", "Smartphone", "Code", "SquareTerminal", "Wrench", "Construction", "FlaskConical",
        "TestTube", "Bug", "Rocket", "Shield", "ShieldCheck", "Lock", "Flame", "Zap", "Gauge", "ChartColumn", "Brain",
        "Star", "Heart", "Flag", "Tag", "Archive", "Box", "Leaf", "Sprout", "Coffee", "Anchor", "MapPin", "Camera",
        "Gamepad2", "Ban", "Circle",
    ];

    [ObservableProperty]
    public partial bool IsOpen { get; set; }

    [ObservableProperty]
    public partial string Title { get; set; } = string.Empty;

    /// <summary>#RRGGBB, or empty for none.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsColorValid), nameof(PreviewColor))]
    [NotifyCanExecuteChangedFor(nameof(AcceptCommand))]
    public partial string Color { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PreviewIcon))]
    public partial string? Icon { get; set; }

    /// <summary>The icon shown when none is chosen (a folder for folders, a database for data sources).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PreviewIcon))]
    public partial string DefaultIcon { get; set; } = "Folder";

    public string PreviewIcon => Icon ?? DefaultIcon;

    public string? PreviewColor => IsColorValid && Color.Length > 0 ? Color.Trim() : null;

    /// <summary>Empty, or # followed by six hex digits.</summary>
    public bool IsColorValid => IsHex(Color);

    public static bool IsHex(string? text)
    {
        var value = (text ?? string.Empty).Trim();
        return value.Length == 0 || (value.Length == 7 && value[0] == '#' && value[1..].All(char.IsAsciiHexDigit));
    }

    /// <summary>Shows the picker; a picker already open is cancelled first. Returns null when cancelled.</summary>
    public Task<Appearance?> AskAsync(string title, string? color, string? icon, string defaultIcon = "Folder")
    {
        _answer?.TrySetResult(null);
        _answer = new TaskCompletionSource<Appearance?>(TaskCreationOptions.RunContinuationsAsynchronously);
        Title = title;
        Color = color ?? string.Empty;
        Icon = icon;
        DefaultIcon = defaultIcon;
        IsOpen = true;
        return _answer.Task;
    }

    [RelayCommand]
    public void PickColor(string? hex) => Color = hex ?? string.Empty;

    [RelayCommand]
    public void PickIcon(string? icon) => Icon = icon;

    [RelayCommand(CanExecute = nameof(IsColorValid))]
    public void Accept()
    {
        var color = Color.Trim();
        Close(new Appearance(color.Length == 0 ? null : color.ToUpperInvariant(), Icon));
    }

    [RelayCommand]
    public void Cancel() => Close(null);

    private void Close(Appearance? result)
    {
        IsOpen = false;
        var answer = _answer;
        _answer = null;
        answer?.TrySetResult(result);
    }
}

/// <summary>A question with several answers over the window (commit, roll back or cancel); the last answer cancels.</summary>
public sealed partial class ChoiceViewModel : ObservableObject
{
    private TaskCompletionSource<int>? _answer;

    [ObservableProperty]
    public partial bool IsOpen { get; set; }

    [ObservableProperty]
    public partial string Title { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Message { get; set; } = string.Empty;

    /// <summary>The answers, as button texts.</summary>
    public ObservableCollection<string> Options { get; } = [];

    /// <summary>Shows the question; returns the index of the answer (the last one when cancelled with Escape).</summary>
    public Task<int> AskAsync(string title, string message, IReadOnlyList<string> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _answer?.TrySetResult(Options.Count - 1);
        _answer = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        Title = title;
        Message = message;
        Options.Clear();
        foreach (var option in options)
        {
            Options.Add(option);
        }

        IsOpen = true;
        return _answer.Task;
    }

    [RelayCommand]
    public void Choose(string option) => Answer(Options.IndexOf(option));

    /// <summary>Cancels: the last answer.</summary>
    public void Cancel() => Answer(Options.Count - 1);

    private void Answer(int index)
    {
        IsOpen = false;
        var answer = _answer;
        _answer = null;
        answer?.TrySetResult(index);
    }
}
