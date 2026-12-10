using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dock.Model.Core;
using Dock.Model.Mvvm.Controls;
using Dude.App.Localization;
using Dude.App.Services;
using Dude.Sql.Editing;

namespace Dude.App.ViewModels;

/// <summary>A TODO comment found in an open tab.</summary>
public sealed record TodoRow(string Tab, int Line, string Text, Action Open)
{
    public string Where => $"{Tab}:{Line}";
}

/// <summary>
/// TODO (bottom tool window): TODO and FIXME comments (and the words set in Settings) of every open console and SQL
/// file, filtered by text; a row opens its tab at that line.
/// </summary>
public sealed partial class TodoToolViewModel : Tool
{
    private readonly AppServices _services;

    public TodoToolViewModel(AppServices services)
    {
        _services = services;
        Id = "todo";
        Title = Loc.Instance["Todo.Title"];
        CanClose = false;
    }

    /// <summary>The open tabs with SQL text, and how to show one at a line (set by the window).</summary>
    public Func<IEnumerable<(IDockable Tab, string Title, string Text)>>? Tabs { get; set; }

    public Action<IDockable, int>? Reveal { get; set; }

    public ObservableCollection<TodoRow> Rows { get; } = [];

    [ObservableProperty] public partial string Filter { get; set; } = string.Empty;

    [ObservableProperty] public partial TodoRow? Selected { get; set; }

    partial void OnFilterChanged(string value) => Refresh();

    partial void OnSelectedChanged(TodoRow? value) => value?.Open();

    [RelayCommand]
    public void Refresh()
    {
        Rows.Clear();
        var patterns = _services.Settings.Current.Editor.TodoPatterns.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        foreach (var (tab, title, text) in Tabs is { } tabs ? tabs() : [])
        {
            var dialect = tab is QueryConsoleViewModel console ? console.Dialect : Dude.Drivers.PostgreSql.PostgresDialect.Instance;
            foreach (var item in Todos.Find(text, dialect, patterns)
                         .Where(i => Filter.Length == 0 || i.Text.Contains(Filter, StringComparison.OrdinalIgnoreCase)))
            {
                Rows.Add(new TodoRow(title, item.Line, item.Text, () => Reveal?.Invoke(tab, item.Line)));
            }
        }
    }
}
