using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.Core.Connections;
using Dude.Core.Notifications;
using Dude.Core.Search;
using Dude.Core.Settings;
using Dude.Core.Text;

namespace Dude.App.ViewModels;

/// <summary>A favourite in the Favorites menu: its number (Ctrl+1…9 opens the first nine) and what it opens.</summary>
public sealed class FavoriteItem(int number, string name, string target, Action<string> open)
{
    public string Title => number <= 9 ? $"_{number}. {name}" : name;

    public string Name => name;

    public string Target => target;

    public string Gesture => number <= 9 ? $"Ctrl+{number}" : string.Empty;

    /// <summary>The accessible name of its "Remove" button in Settings.</summary>
    public string RemoveName => Loc.Instance.Format("Settings.RemoveFavorite", name);

    public System.Windows.Input.ICommand Open { get; } = new RelayCommand(() => open(target));

    /// <summary>Removes it from the favourites (set by the settings page).</summary>
    public System.Windows.Input.ICommand? Remove { get; init; }
}

/// <summary>
/// Productivity features of the main window: zen mode, go to line, tab labels and clicks, links to objects,
/// favourites, which window new tabs open in, the query log, recovery of unsaved files and numbered data source switching.
/// </summary>
public sealed partial class MainWindowViewModel
{
    // ---- Zen mode ----------------------------------------------------------------------------------

    /// <summary>Zen mode: only the tabs remain, without header, menu, stripes, status bar or tool windows.</summary>
    [ObservableProperty]
    public partial bool IsZenMode { get; set; }

    partial void OnIsZenModeChanged(bool value)
    {
        IsFocusMode = value;
        OnPropertyChanged(nameof(ShowMenuBar));
    }

    [RelayCommand]
    public void ToggleZenMode() => IsZenMode = !IsZenMode;

    // ---- Go to line --------------------------------------------------------------------------------

    /// <summary>Asks for "line" or "line:column" and moves the caret of the active file tab there.</summary>
    public void PromptGoToLine()
    {
        if (Factory.ActiveDocument is FileDocumentViewModel file)
        {
            Prompt.Open(Loc.Instance["Cmd.GoToLine"], $"{file.CaretLine}:{file.CaretColumn}", text => file.GoTo(text));
        }
        else if (Factory.ActiveDocument is QueryConsoleViewModel console)
        {
            Prompt.Open(Loc.Instance["Cmd.GoToLine"], console.CaretPosition, text => console.GoTo(text));
        }
    }

    // ---- Tab labels and clicks ---------------------------------------------------------------------

    private void ApplyTabLabels()
    {
        DudeDocument.LabelPattern = _services.Settings.Current.Tabs.LabelPattern;
        foreach (var document in Factory.OpenDocuments)
        {
            document.RefreshTitle();
        }
    }

    /// <summary>A middle click on a tab closes it, when the settings say so.</summary>
    public void TabMiddleClicked(DudeDocument document)
    {
        if (_services.Settings.Current.Tabs.MiddleClickCloses)
        {
            Factory.CloseTab(document);
        }
    }

    /// <summary>A double click on a tab pins, duplicates or detaches it, as chosen in the settings.</summary>
    public void TabDoubleClicked(DudeDocument document)
    {
        switch (_services.Settings.Current.Tabs.DoubleClick)
        {
            case TabDoubleClick.Pin:
                Factory.TogglePin(document);
                break;
            case TabDoubleClick.Duplicate:
                Factory.DuplicateTab(document);
                break;
            case TabDoubleClick.Detach:
                Factory.Float(document);
                break;
        }
    }

    // ---- Which window a new tab opens in ------------------------------------------------------------

    private MainWindowViewModel ViewModelOf(Avalonia.Controls.Window window) => (MainWindowViewModel)window.DataContext!;

    /// <summary>The window a new tab on <paramref name="source"/> (or a file, when null) opens in (Settings → Tabs).</summary>
    private MainWindowViewModel TargetFor(DataSource? source)
    {
        if (Windows is not { } windows)
        {
            return this;
        }

        MainWindowViewModel target;
        switch (_services.Settings.Current.Tabs.OpenIn)
        {
            case TabTarget.MainWindow:
                target = ViewModelOf(windows.Windows[0]);
                break;
            case TabTarget.NewWindow:
                target = ViewModelOf(windows.Open());
                break;
            case TabTarget.DataSourceWindow when source is not null:
                target = windows.Windows.Select(ViewModelOf).FirstOrDefault(vm => vm.Factory.OpenDocuments.OfType<IDataSourceDocument>().Any(d => d.Source.Id == source.Id))
                    ?? (Factory.OpenDocuments.OfType<IDataSourceDocument>().Any() ? ViewModelOf(windows.Open()) : this);
                break;
            default:
                return this;
        }

        windows.Focus(target);
        return target;
    }

    // ---- Links to objects ---------------------------------------------------------------------------

    /// <summary>The link of what the user works on: the active table or console, or the explorer's selection.</summary>
    public ObjectLink? CurrentLink()
    {
        var explorer = Factory.Explorer;
        if (Factory.RecentlyUsed.FirstOrDefault() == explorer || Factory.ActiveDocument is not IDataSourceDocument)
        {
            return explorer.Selected switch
            {
                ObjectNode node => ObjectLink.For(node.EffectiveSource, node.Model.Kind.ToString().ToLowerInvariant(), node.Model.SchemaName, node.Model.Name),
                _ when explorer.SelectedSource is { } source => ObjectLink.For(source.Source),
                _ => null,
            };
        }

        return Factory.ActiveDocument is TableEditorViewModel table
            ? ObjectLink.For(table.Source, "table", table.Table.Schema, table.Table.Name)
            : ObjectLink.For(((IDataSourceDocument)Factory.ActiveDocument).Source);
    }

    /// <summary>Copies the link of what the user works on, with or without the host.</summary>
    public void CopyLink(bool includeHost)
    {
        if (CurrentLink() is { } link)
        {
            CopyToClipboard(link.ToUri(includeHost));
            _services.Notifications.Post(Loc.Instance["Cmd.CopyLink"], Loc.Instance["Link.Copied"], NotificationSeverity.Success, "links");
        }
    }

    /// <summary>Asks for a link and opens it.</summary>
    public void PromptOpenLink() => Prompt.Open(Loc.Instance["Cmd.OpenLink"], string.Empty, OpenLink);

    /// <summary>
    /// Opens a link: on the local data source on the same server; otherwise the user chooses one of the data
    /// sources, most similar first, or makes a new one from the link.
    /// </summary>
    public void OpenLink(string text)
    {
        if (ObjectLink.Parse(text) is not { } link)
        {
            _services.Notifications.Post(Loc.Instance["Cmd.OpenLink"], Loc.Instance.Format("Link.Invalid", text), NotificationSeverity.Warning, "links");
            return;
        }

        if (link.BestMatch(_services.DataSources.All) is { } best && link.Similarity(best) >= 4)
        {
            OpenLinkOn(link, best);
            return;
        }

        var choices = _services.DataSources.All
            .OrderByDescending(link.Similarity).ThenBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(source => new SearchResult(SearchResultKind.DataSource, source.Name, source.Host, 0, () => OpenLinkOn(link, source)))
            .Append(new SearchResult(SearchResultKind.Action, Loc.Instance["Link.NewSource"], link.Host ?? string.Empty, 0, () =>
                OpenDataSourceEditor(new DataSource { Name = _services.DataSources.UniqueName(link.Source), Host = link.Host ?? "localhost", Port = link.Port, Database = link.Database })));
        Palette.OpenQuickList(Loc.Instance["Link.Choose"], [.. choices]);
    }

    private void OpenLinkOn(ObjectLink link, DataSource source)
    {
        if (link.Kind is "table" or "view" or "materializedview" or "foreigntable" && link.Name is { } name)
        {
            OpenTable(source, new Sdk.Editing.TableRef(link.Schema, name));
        }
        else
        {
            RevealDataSource(source);
        }
    }

    // ---- Favourites ---------------------------------------------------------------------------------

    /// <summary>The favourites, numbered, for the Favorites menu.</summary>
    public ObservableCollection<FavoriteItem> Favorites { get; } = [];

    private void RefreshFavorites()
    {
        var saved = _services.Settings.Current.Favorites;
        if (saved.Select(f => f.Name + "\n" + f.Target).SequenceEqual(Favorites.Select(f => f.Name + "\n" + f.Target)))
        {
            return;
        }

        Favorites.Clear();
        for (var i = 0; i < saved.Count; i++)
        {
            Favorites.Add(new FavoriteItem(i + 1, saved[i].Name, saved[i].Target, OpenFavoriteTarget));
        }
    }

    /// <summary>Adds what the user works on to the favourites: an object or data source, a file, or a tool window.</summary>
    public void AddFavorite()
    {
        string? name = null;
        string? target = null;
        if (Factory.RecentlyUsed.FirstOrDefault() is Dock.Model.Controls.ITool tool && tool != Factory.Explorer)
        {
            (name, target) = (tool.Title!, "tool:" + tool.Id);
        }
        else if (Factory.ActiveDocument is FileDocumentViewModel { Path: { } path } file && Factory.RecentlyUsed.FirstOrDefault() != Factory.Explorer)
        {
            (name, target) = (file.DefaultTitle, path);
        }
        else if (CurrentLink() is { } link)
        {
            (name, target) = (link.Name ?? link.Source, link.ToUri());
        }

        if (target is null || _services.Settings.Current.Favorites.Any(f => f.Target == target))
        {
            return;
        }

        _services.Settings.Current.Favorites.Add(new Favorite { Name = name!, Target = target });
        _services.Settings.Save();
        _services.Notifications.Post(Loc.Instance["Cmd.AddFavorite"], Loc.Instance.Format("Favorites.Added", name), NotificationSeverity.Success, "favorites");
    }

    /// <summary>Opens the n-th favourite (1-based); false when there is none.</summary>
    public bool OpenFavorite(int number)
    {
        var saved = _services.Settings.Current.Favorites;
        if (number < 1 || number > saved.Count)
        {
            return false;
        }

        OpenFavoriteTarget(saved[number - 1].Target);
        return true;
    }

    private void OpenFavoriteTarget(string target)
    {
        if (target.StartsWith(ObjectLink.Scheme + "://", StringComparison.Ordinal))
        {
            OpenLink(target);
        }
        else if (target.StartsWith("tool:", StringComparison.Ordinal))
        {
            ShowTool(target[5..]);
        }
        else
        {
            OpenFiles([target]);
        }
    }

    // ---- Query log ----------------------------------------------------------------------------------

    /// <summary>Opens (or brings forward) the log of every statement DUDE ran.</summary>
    public QueryLogDocumentViewModel OpenQueryLog() => (QueryLogDocumentViewModel)Factory.OpenDocument(new QueryLogDocumentViewModel(_services));

    // ---- Recovery of unsaved files --------------------------------------------------------------------

    private DispatcherTimer? _recoveryTimer;

    /// <summary>Where copies of unsaved texts are kept.</summary>
    public RecoveryStore Recovery => new(Path.Combine(_services.Paths.Data, "recovery"));

    private void ScheduleRecovery()
    {
        var seconds = _services.Settings.Current.Text.RecoverySeconds;
        _recoveryTimer?.Stop();
        _recoveryTimer = null;
        if (seconds > 0)
        {
            _recoveryTimer = new DispatcherTimer(TimeSpan.FromSeconds(seconds), DispatcherPriority.Background, (_, _) => KeepUnsavedTexts());
            _recoveryTimer.Start();
        }
    }

    /// <summary>
    /// Copies the text of every changed file tab to the recovery folder (saved tabs leave it), and saves the session, so
    /// that consoles and other tabs come back with their text even after a crash.
    /// </summary>
    public void KeepUnsavedTexts()
    {
        Windows?.SaveSession();
        var recovery = Recovery;
        foreach (var file in Factory.OpenDocuments.OfType<FileDocumentViewModel>())
        {
            if (file.IsModified)
            {
                recovery.Save(new RecoveredText(file.Id, file.Path, file.EncodingName, file.Text));
            }
            else
            {
                recovery.Delete(file.Id);
            }
        }
    }

    /// <summary>Opens recovered texts in file tabs (changed, not yet saved) and forgets them.</summary>
    public void RestoreUnsavedTexts(IReadOnlyList<RecoveredText> texts)
    {
        ArgumentNullException.ThrowIfNull(texts);
        foreach (var text in texts)
        {
            var file = WithTarget(new FileDocumentViewModel(text.Id, text.Path is { } path && File.Exists(path) ? path : null, _services.Settings.Current.Text));
            file.Text = text.Text;
            file.EncodingName = text.Encoding;
            Factory.OpenDocument(file);
            Recovery.Delete(text.Id);
        }
    }

    // ---- Numbered data source switching ----------------------------------------------------------------

    /// <summary>A numbered list of the data sources (starred first): a digit switches to that data source's tab or shows it in the explorer.</summary>
    public void OpenDataSourceSwitcher()
    {
        var sources = _services.DataSources.All
            .OrderByDescending(s => s.Starred).ThenBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(source => new SearchResult(SearchResultKind.DataSource, source.Name, source.Host, 0, () => SwitchTo(source)));
        Palette.OpenQuickList(Loc.Instance["Cmd.SwitchDataSource"], [.. sources]);
    }

    private void SwitchTo(DataSource source)
    {
        if (Factory.OpenDocuments.OfType<IDataSourceDocument>().FirstOrDefault(d => d.Source.Id == source.Id) is DudeDocument tab)
        {
            Factory.Show(tab);
        }
        else
        {
            RevealDataSource(source);
        }
    }
}
