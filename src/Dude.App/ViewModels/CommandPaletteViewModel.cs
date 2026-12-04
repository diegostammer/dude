using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.Core.Search;

namespace Dude.App.ViewModels;

/// <summary>What the palette shows: everything, only actions (Find Action) or only settings.</summary>
public enum PaletteMode
{
    All,
    Actions,
    Settings,

    /// <summary>A user-defined quick list: a fixed, numbered set of actions.</summary>
    QuickList,
}

/// <summary>
/// One popup for Search Everywhere, the command palette, Find Action and settings search. <paramref name="limit"/>
/// gives the most results shown (Settings → Advanced "search.maxResults").
/// </summary>
public sealed partial class CommandPaletteViewModel(SearchEverywhere search, Func<int>? limit = null) : ObservableObject
{
    public ObservableCollection<SearchResult> Results { get; } = [];

    [ObservableProperty]
    public partial bool IsOpen { get; set; }

    [ObservableProperty]
    public partial string Query { get; set; } = string.Empty;

    [ObservableProperty]
    public partial PaletteMode Mode { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Preview))]
    public partial int SelectedIndex { get; set; } = -1;

    /// <summary>A preview of the selected result (file contents, columns, a data source's address…), or null.</summary>
    public string? Preview => SelectedIndex >= 0 && SelectedIndex < Results.Count ? Results[SelectedIndex].Preview?.Invoke() : null;

    /// <summary>Name of the open quick list (shown as the popup title).</summary>
    [ObservableProperty]
    public partial string? QuickListName { get; set; }

    public bool IsQuickList => Mode == PaletteMode.QuickList;

    private IReadOnlyList<SearchResult> _quickList = [];

    /// <summary>Opens a quick list: its actions numbered 1–9 (typing a digit runs that entry).</summary>
    public void OpenQuickList(string name, IReadOnlyList<SearchResult> items)
    {
        QuickListName = name;
        _quickList = [.. items.Select((r, i) => r with { Title = i < 9 ? $"{i + 1}. {r.Title}" : r.Title })];
        Mode = PaletteMode.QuickList;
        Query = string.Empty;
        Refresh();
        IsOpen = true;
    }

    /// <summary>Runs the n-th entry (1-based) of an open quick list.</summary>
    public bool RunNumber(int number)
    {
        if (!IsOpen || !IsQuickList || number < 1 || number > Math.Min(9, _quickList.Count))
        {
            return false;
        }

        Close();
        _quickList[number - 1].Activate();
        return true;
    }

    partial void OnQueryChanged(string value) => Refresh();

    partial void OnModeChanged(PaletteMode value)
    {
        OnPropertyChanged(nameof(IsQuickList));
        Refresh();
    }

    [RelayCommand]
    public void Open(PaletteMode mode)
    {
        Mode = mode;
        Query = string.Empty;
        Refresh();
        IsOpen = true;
    }

    [RelayCommand]
    public void Close() => IsOpen = false;

    [RelayCommand]
    public void SetMode(PaletteMode mode) => Mode = mode;

    /// <summary>Runs the selected result and closes the palette.</summary>
    [RelayCommand]
    public void Accept()
    {
        if (SelectedIndex < 0 || SelectedIndex >= Results.Count)
        {
            return;
        }

        var result = Results[SelectedIndex];
        Close();
        result.Activate();
    }

    public void MoveSelection(int delta)
    {
        if (Results.Count == 0)
        {
            return;
        }

        SelectedIndex = (SelectedIndex + delta + Results.Count) % Results.Count;
    }

    private void Refresh()
    {
        if (Mode == PaletteMode.QuickList)
        {
            Results.Clear();
            foreach (var item in _quickList.Where(r => Query.Length == 0 || FuzzyMatcher.Score(Query, r.Title) is not null))
            {
                Results.Add(item);
            }

            SelectedIndex = Results.Count > 0 ? 0 : -1;
            return;
        }

        SearchResultKind? only = Mode switch
        {
            PaletteMode.Actions => SearchResultKind.Action,
            PaletteMode.Settings => SearchResultKind.Setting,
            _ => null,
        };
        Results.Clear();
        foreach (var result in search.Search(Query, only, limit?.Invoke() ?? 50))
        {
            // The calculator also answers in "Actions" mode: typing 2+2 anywhere should just work.
            Results.Add(result);
        }

        if (only is not null && Query.Length > 0)
        {
            foreach (var calc in search.Search(Query, SearchResultKind.Calculation, limit: 1))
            {
                Results.Insert(0, calc);
            }
        }

        SelectedIndex = Results.Count > 0 ? 0 : -1;
        OnPropertyChanged(nameof(Preview));
    }
}

/// <summary>A pop-up notification in the bottom-right corner.</summary>
public sealed partial class ToastViewModel(Dude.Core.Notifications.Notification notification, Action<ToastViewModel> dismiss) : ObservableObject
{
    public Dude.Core.Notifications.Notification Notification => notification;

    public string Title => notification.Title;

    public string Message => notification.Message;

    public string Severity => notification.Severity.ToString();

    /// <summary>The notification's buttons: each runs its action and closes the toast.</summary>
    public IReadOnlyList<NotificationActionViewModel> Actions => _actions ??= [.. notification.Actions.Select(a => new NotificationActionViewModel(a.Key, a.Key, () =>
    {
        dismiss(this);
        a.Value();
    }))];

    private IReadOnlyList<NotificationActionViewModel>? _actions;

    [RelayCommand]
    private void Dismiss() => dismiss(this);
}

/// <summary>A button of a notification (a toast or a row of the notifications window).</summary>
public sealed class NotificationActionViewModel(string label, string accessibleName, Action run)
{
    public string Label => label;

    /// <summary>The button's name for screen readers (unique among the buttons on screen).</summary>
    public string AccessibleName => accessibleName;

    public System.Windows.Input.ICommand Run { get; } = new RelayCommand(run);
}
