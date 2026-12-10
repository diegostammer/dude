using System.Collections.ObjectModel;
using Avalonia.Data.Converters;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.App.Services;
using Dude.Core.Connections;

namespace Dude.App.ViewModels;

/// <summary>
/// The reference help of a MySQL or MariaDB server, browsed: its categories, their topics, a search (with % and _
/// wildcards) and the text of each topic.
/// </summary>
public sealed partial class ServerHelpViewModel(AppServices services, DataSource source, string? id = null)
    : SourceDocument(services, source, KindName, id ?? $"{KindName}:{source.Id:N}", Loc.Instance.Format("Help.BrowserTitle", source.Name))
{
    public const string KindName = "serverhelp";

    /// <summary>The searches that led here ("contents", a category, …), to go back along.</summary>
    private readonly List<string> _trail = [];

    /// <summary>One browser per data source.</summary>
    public override string ObjectKey => $"{Kind}:{Source.Id:N}";

    /// <summary>The categories and topics of the current list.</summary>
    public ObservableCollection<HelpEntry> Entries { get; } = [];

    [ObservableProperty] public partial string Search { get; set; } = string.Empty;

    [ObservableProperty] public partial HelpEntry? SelectedEntry { get; set; }

    /// <summary>The topic shown, or null.</summary>
    [ObservableProperty] public partial HelpPage? Topic { get; private set; }

    [ObservableProperty] public partial string? Status { get; private set; }

    /// <summary>Where the list is: "contents › Data Types".</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanGoBack))]
    public partial string Location { get; private set; } = string.Empty;

    public bool CanGoBack => _trail.Count > 1;

    partial void OnSelectedEntryChanged(HelpEntry? value)
    {
        if (value is not null)
        {
            _ = ShowAsync(value.Name, list: value.IsCategory);
        }
    }

    /// <summary>The top categories.</summary>
    [RelayCommand]
    public Task ContentsAsync()
    {
        _trail.Clear();
        return ShowAsync("contents", list: true);
    }

    /// <summary>Topics and categories matching the search text.</summary>
    [RelayCommand]
    public Task FindAsync() => Search.Trim().Length == 0 ? Task.CompletedTask : ShowAsync(Search.Trim(), list: true);

    /// <summary>Back to the list before.</summary>
    [RelayCommand]
    public Task BackAsync()
    {
        if (!CanGoBack)
        {
            return Task.CompletedTask;
        }

        _trail.RemoveAt(_trail.Count - 1);
        var previous = _trail[^1];
        _trail.RemoveAt(_trail.Count - 1);
        return ShowAsync(previous, list: true);
    }

    /// <summary>Asks the server's help for <paramref name="search"/>; a list replaces the entries, a topic shows beside them.</summary>
    private async Task ShowAsync(string search, bool list)
    {
        HelpPage page;
        try
        {
            page = await Services.ServerHelp.LookUpAsync(Source, null, null, search).ConfigureAwait(true);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Status = Loc.Instance.Format("Help.Failed", e.Message);
            return;
        }

        Status = page.IsEmpty ? Loc.Instance.Format("Help.NothingFound", search) : null;
        if (page.IsTopic)
        {
            Topic = page;
            return;
        }

        if (!list || page.IsEmpty)
        {
            return;
        }

        _trail.Add(search);
        Location = string.Join(" › ", _trail);
        Entries.Clear();
        foreach (var entry in page.Entries)
        {
            Entries.Add(entry);
        }
    }
}

/// <summary>How help entries look: categories in bold.</summary>
public static class HelpLook
{
    public static readonly IValueConverter Weight = new FuncValueConverter<bool, FontWeight>(category => category ? FontWeight.SemiBold : FontWeight.Normal);
}
