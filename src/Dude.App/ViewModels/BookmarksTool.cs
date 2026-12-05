using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dock.Model.Mvvm.Controls;
using Dude.App.Localization;

namespace Dude.App.ViewModels;

/// <summary>A bookmark of an open console as the Bookmarks window lists it.</summary>
public sealed record BookmarkRow(QueryConsoleViewModel Console, int Line, BookmarkLabel Label)
{
    /// <summary>"Folder / Name", or the name alone.</summary>
    public string Name => Label.Folder.Length == 0 ? Label.Name : Label.Folder + " / " + Label.Name;

    /// <summary>The console and line, and the line's text.</summary>
    public string Where => Loc.Instance.Format("Bookmarks.Where", Console.Title, Line, Console.LineText(Line));
}

/// <summary>
/// Bookmarks (right tool window): the bookmarked lines of every open console, by folder and name; a bookmark is gone
/// to, renamed, put into a folder or removed.
/// </summary>
public sealed partial class BookmarksToolViewModel : Tool
{
    public BookmarksToolViewModel()
    {
        Id = "bookmarks";
        Title = Loc.Instance["Bookmarks.Title"];
        CanClose = false;
    }

    /// <summary>The open consoles (set by the window).</summary>
    public Func<IEnumerable<QueryConsoleViewModel>> Consoles { get; set; } = () => [];

    /// <summary>Asks the user for a text (title, current value); set by the window.</summary>
    public Func<string, string, Task<string?>> AskText { get; set; } = (_, _) => Task.FromResult<string?>(null);

    /// <summary>Shows a console (set by the window).</summary>
    public Action<QueryConsoleViewModel> ShowConsole { get; set; } = _ => { };

    public ObservableCollection<BookmarkRow> Rows { get; } = [];

    [ObservableProperty] public partial string Filter { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    public partial BookmarkRow? Selected { get; set; }

    public bool HasSelection => Selected is not null;

    partial void OnFilterChanged(string value) => Refresh();

    /// <summary>Lists the bookmarks again, by folder, name and line.</summary>
    [RelayCommand]
    public void Refresh()
    {
        var filter = Filter.Trim();
        var rows = Consoles()
            .SelectMany(c => c.Bookmarks.Select(line => new BookmarkRow(c, line, c.LabelOf(line))))
            .Where(r => filter.Length == 0 || r.Name.Contains(filter, StringComparison.CurrentCultureIgnoreCase) || r.Where.Contains(filter, StringComparison.CurrentCultureIgnoreCase))
            .OrderBy(r => r.Label.Folder, StringComparer.CurrentCultureIgnoreCase).ThenBy(r => r.Label.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(r => r.Line)
            .ToList();
        Rows.Clear();
        foreach (var row in rows)
        {
            Rows.Add(row);
        }
    }

    /// <summary>Shows the selected bookmark's console with the caret on its line.</summary>
    [RelayCommand]
    public void GoTo()
    {
        if (Selected is { } row)
        {
            ShowConsole(row.Console);

            // Once the console's editor is shown again.
            Avalonia.Threading.Dispatcher.UIThread.Post(() => row.Console.GoToLine(row.Line), Avalonia.Threading.DispatcherPriority.Background);
        }
    }

    [RelayCommand]
    public async Task RenameAsync()
    {
        if (Selected is { } row && await AskText(Loc.Instance["Bookmarks.Rename"], row.Label.Name).ConfigureAwait(true) is { } name && name.Trim().Length > 0)
        {
            row.Console.LabelBookmark(row.Line, name, row.Label.Folder);
        }
    }

    /// <summary>Puts the selected bookmark into a folder ("" takes it out of its folder).</summary>
    [RelayCommand]
    public async Task MoveToFolderAsync()
    {
        if (Selected is { } row && await AskText(Loc.Instance["Bookmarks.Folder"], row.Label.Folder).ConfigureAwait(true) is { } folder)
        {
            row.Console.LabelBookmark(row.Line, row.Label.Name, folder);
        }
    }

    [RelayCommand]
    public void Remove()
    {
        if (Selected is { } row)
        {
            row.Console.RemoveBookmark(row.Line);
        }
    }
}
