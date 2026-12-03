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

    [ObservableProperty]
    public partial SwitcherItem? Selected { get; set; }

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
        Selected = _order.Count == 0 ? null : _order[Math.Max(0, start)];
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

/// <summary>A yes/no question over the window (delete a data source, trust an SSH host key).</summary>
public sealed partial class ConfirmViewModel : ObservableObject
{
    private TaskCompletionSource<bool>? _answer;

    [ObservableProperty]
    public partial bool IsOpen { get; set; }

    [ObservableProperty]
    public partial string Title { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Message { get; set; } = string.Empty;

    /// <summary>Shows the question; a question already open is answered "no" first.</summary>
    public Task<bool> AskAsync(string title, string message)
    {
        _answer?.TrySetResult(false);
        _answer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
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
        var answer = _answer;
        _answer = null;
        answer?.TrySetResult(yes);
    }
}
