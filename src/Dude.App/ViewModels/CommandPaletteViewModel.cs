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
}

/// <summary>One popup for Search Everywhere, the command palette, Find Action and settings search.</summary>
public sealed partial class CommandPaletteViewModel(SearchEverywhere search) : ObservableObject
{
    public ObservableCollection<SearchResult> Results { get; } = [];

    [ObservableProperty]
    public partial bool IsOpen { get; set; }

    [ObservableProperty]
    public partial string Query { get; set; } = string.Empty;

    [ObservableProperty]
    public partial PaletteMode Mode { get; set; }

    [ObservableProperty]
    public partial int SelectedIndex { get; set; } = -1;

    partial void OnQueryChanged(string value) => Refresh();

    partial void OnModeChanged(PaletteMode value) => Refresh();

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
        SearchResultKind? only = Mode switch
        {
            PaletteMode.Actions => SearchResultKind.Action,
            PaletteMode.Settings => SearchResultKind.Setting,
            _ => null,
        };
        Results.Clear();
        foreach (var result in search.Search(Query, only))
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
    }
}

/// <summary>A pop-up notification in the bottom-right corner.</summary>
public sealed partial class ToastViewModel(Dude.Core.Notifications.Notification notification, Action<ToastViewModel> dismiss) : ObservableObject
{
    public Dude.Core.Notifications.Notification Notification => notification;

    public string Title => notification.Title;

    public string Message => notification.Message;

    public string Severity => notification.Severity.ToString();

    [RelayCommand]
    private void Dismiss() => dismiss(this);
}
