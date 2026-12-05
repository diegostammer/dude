using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.Core.Connections;

namespace Dude.App.ViewModels;

/// <summary>
/// The data source a SQL file is attached to: chosen (switched or detached) from the file tab's toolbar, remembered
/// with the session, and used to run the file or open it in a console.
/// </summary>
public sealed partial class SqlFileTarget : ObservableObject
{
    private Guid? _restored;
    private Func<IReadOnlyList<DataSource>>? _sources;

    /// <summary>"No data source" first, then every data source.</summary>
    public ObservableCollection<FilterChoice<Guid?>> Choices { get; } = [];

    [ObservableProperty] public partial FilterChoice<Guid?>? Selected { get; set; }

    public bool IsAttached => Selected?.Value is not null;

    /// <summary>Opens a console on a data source with text (run it when the flag is set), from a folder for @include.</summary>
    public Action<DataSource, string, bool, string?>? OpenConsole { get; set; }

    /// <summary>The file's text and path, supplied by its tab.</summary>
    public Func<(string Text, string? Path)>? File { get; set; }

    partial void OnSelectedChanged(FilterChoice<Guid?>? value) => OnPropertyChanged(nameof(IsAttached));

    /// <summary>Connects the target to the saved data sources.</summary>
    public void Attach(Func<IReadOnlyList<DataSource>> sources, Action<DataSource, string, bool, string?> openConsole, Func<(string Text, string? Path)> file)
    {
        _sources = sources;
        OpenConsole = openConsole;
        File = file;
        Refresh();
    }

    /// <summary>Re-reads the data sources (after one was added, renamed or deleted).</summary>
    public void Refresh()
    {
        var keep = Selected?.Value ?? _restored;
        Choices.Clear();
        Choices.Add(new(Loc.Instance["File.NoDataSource"], null));
        foreach (var source in (_sources?.Invoke() ?? []).OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            Choices.Add(new(source.Name, source.Id));
        }

        Selected = Choices.FirstOrDefault(c => c.Value == keep) ?? Choices[0];
    }

    /// <summary>Attaches the file to a data source by id (nothing changes when it is not in the list).</summary>
    public void Select(Guid id) => Selected = Choices.FirstOrDefault(c => c.Value == id) ?? Selected;

    private DataSource? Source => Selected?.Value is { } id ? _sources?.Invoke().FirstOrDefault(s => s.Id == id) : null;

    /// <summary>Runs the whole file on the attached data source, in a new console.</summary>
    [RelayCommand]
    public void Run() => Open(run: true);

    /// <summary>Opens the file's text in a new console on the attached data source.</summary>
    [RelayCommand]
    public void OpenInConsole() => Open(run: false);

    private void Open(bool run)
    {
        if (Source is { } source && File?.Invoke() is { } file)
        {
            OpenConsole?.Invoke(source, file.Text, run, file.Path is null ? null : Path.GetDirectoryName(file.Path));
        }
    }

    public void Capture(Dictionary<string, string> state)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (Selected?.Value is { } id)
        {
            state["dataSource"] = id.ToString("N");
        }
    }

    public void Restore(IReadOnlyDictionary<string, string> state)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (state.TryGetValue("dataSource", out var text) && Guid.TryParseExact(text, "N", out var id))
        {
            _restored = id;
            Refresh();
        }
    }
}
