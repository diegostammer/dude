using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.Core.Connections;
using Dude.Core.Files;
using Dude.Core.Notifications;
using Dude.Core.Search;

namespace Dude.App.ViewModels;

/// <summary>SQL files: their data sources, changes on disk, autosave, new query files, Quick Load, SQL bookmarks and LightEdit.</summary>
public partial class MainWindowViewModel
{
    private DispatcherTimer? _fileTimer;

    /// <summary>Gives a file tab what it needs from the window: questions, its dialect and its data source.</summary>
    private void PrepareFile(FileDocumentViewModel file)
    {
        file.SettingsSource = () => _services.Settings.Current.Text;
        file.Confirm = Confirm.AskAsync;
        file.AskText = (title, text) => Prompt.AskAsync(title, text);
        file.Dialect = () => file.Target.Selected?.Value is { } id && _services.DataSources.Find(id) is { } source
            ? _services.Drivers.Get(source.DriverId).Dialect
            : _services.OfflineDialect;
        file.Renamed += (_, renamed) => _services.ScriptAttachments.Move(renamed.From, renamed.To);
        // A new tab is not attached yet: the attachment remembered for the file, its header, or its folder decides.
        if (file.Path is { } path
            && (_services.ScriptAttachments.Get(path)
                ?? (file.FrontMatter.DataSource is { } name ? _services.DataSources.FindByName(name)?.Id : null)
                ?? _services.DataSources.All.FirstOrDefault(s => IsInside(path, _services.FilesFolderOf(s)))?.Id) is { } attached)
        {
            file.Target.Select(attached);
        }

        file.Target.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SqlFileTarget.Selected) && file.Path is { } saved)
            {
                _services.ScriptAttachments.Set(saved, file.Target.Selected?.Value);
            }
        };
        UsePowerShellEditor(file);
        file.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(FileDocumentViewModel.Path))
            {
                UsePowerShellEditor(file);
            }
        };
        StartFileTimer();
    }

    /// <summary>A PowerShell script gets the PowerShell editor (again after its name changed); other files lose it.</summary>
    private void UsePowerShellEditor(FileDocumentViewModel file)
    {
        file.PowerShell?.Close();
        file.PowerShell = PowerShellScriptViewModel.IsScript(file.Path)
            ? new PowerShellScriptViewModel(file, _services, (pwsh, lines) =>
            {
                ShowTool("terminal");
                Factory.Terminal.Run(pwsh, lines);
            })
            : null;
    }

    private static bool IsInside(string file, string folder) =>
        Path.GetFullPath(file).StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)) + Path.DirectorySeparatorChar, StringComparison.Ordinal);

    /// <summary>Once a second: files changed by other programs are reloaded (or flagged), and changed files are autosaved.</summary>
    private void StartFileTimer()
    {
        if (_fileTimer is null)
        {
            _fileTimer = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => CheckFiles());
            _fileTimer.Start();
        }
    }

    /// <summary>Stops watching files (the window closes).</summary>
    public void StopFileTimer()
    {
        _fileTimer?.Stop();
        _fileTimer = null;
    }

    /// <summary>Checks every open file tab against its file on disk and autosaves those idle long enough.</summary>
    public void CheckFiles()
    {
        var autosave = _services.Settings.Current.Text.AutoSaveSeconds;
        foreach (var file in Factory.OpenDocuments.OfType<FileDocumentViewModel>().ToList())
        {
            file.CheckDisk();
            if (autosave > 0 && file is { IsModified: true, DiskChanged: false, Path: not null } && DateTime.UtcNow - file.LastEdit >= TimeSpan.FromSeconds(autosave))
            {
                file.Save();
            }
        }
    }

    /// <summary>The data source a new query file is for: the explorer's selection, else the active tab's.</summary>
    private DataSource? CurrentSource() => Factory.Explorer.SelectedSource?.Source
        ?? Factory.ActiveDocument switch
        {
            IDataSourceDocument document => document.Source,
            FileDocumentViewModel { Target.Selected.Value: { } id } => _services.DataSources.Find(id),
            _ => null,
        };

    /// <summary>New query file: asks for its name and folder (the data source's files folder by default), creates it and opens it attached.</summary>
    public async Task NewQueryFileAsync()
    {
        if (CurrentSource() is not { } source)
        {
            _services.Notifications.Post(Loc.Instance["Cmd.NewQueryFile"], Loc.Instance["Files.ChooseDataSource"], NotificationSeverity.Info, "files");
            return;
        }

        var folder = _services.FilesFolderOf(source);
        var suggestion = Path.Combine(folder, "query.sql");
        for (var n = 2; File.Exists(suggestion); n++)
        {
            suggestion = Path.Combine(folder, $"query-{n}.sql");
        }

        if (await Prompt.AskAsync(Loc.Instance.Format("Files.NewQueryFor", source.Name), suggestion).ConfigureAwait(true) is not { Length: > 0 } answer)
        {
            return;
        }

        var path = Path.GetFullPath(answer.EndsWith(".sql", StringComparison.OrdinalIgnoreCase) ? answer : answer + ".sql");
        if (File.Exists(path))
        {
            _services.Notifications.Post(Loc.Instance["Cmd.NewQueryFile"], Loc.Instance.Format("File.Exists", Path.GetFileName(path)), NotificationSeverity.Warning, "files");
            return;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, string.Empty).ConfigureAwait(true);
        _services.ScriptAttachments.Set(path, source.Id);
        OpenFiles([path]);
        Factory.Files.Rebuild();
    }

    /// <summary>Copies .sql files (and folders of them, recursively) into a data source's files folder; returns how many were copied.</summary>
    public int ImportSqlFiles(DataSource source, IEnumerable<string> paths)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(paths);
        var target = _services.FilesFolderOf(source);
        var count = 0;
        foreach (var path in paths)
        {
            var files = Directory.Exists(path)
                ? Directory.EnumerateFiles(path, "*.sql", SearchOption.AllDirectories).Select(f => (File: f, Relative: Path.Combine(Path.GetFileName(Path.TrimEndingDirectorySeparator(path)), Path.GetRelativePath(path, f))))
                : File.Exists(path) ? [(File: path, Relative: Path.GetFileName(path))] : [];
            foreach (var (file, relative) in files)
            {
                var destination = Path.Combine(target, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                File.Copy(file, destination, overwrite: true);
                _services.ScriptAttachments.Set(destination, source.Id);
                count++;
            }
        }

        _services.Notifications.Post(Loc.Instance["Files.Import"], Loc.Instance.Format("Files.Imported", count, source.Name), NotificationSeverity.Success, "files");
        Factory.Files.Rebuild();
        return count;
    }

    // ---- Quick Load ---------------------------------------------------------------------------

    /// <summary>
    /// Quick Load: a type-ahead list of open tabs, SQL bookmarks, bookmarked files, monitors and history entries; the
    /// chosen text goes into the active editor (a new file tab when none is active).
    /// </summary>
    public void QuickLoad()
    {
        var items = new List<SearchResult>();
        foreach (var document in Factory.OpenDocuments)
        {
            var text = document switch
            {
                QueryConsoleViewModel console => console.Text,
                FileDocumentViewModel file => file.Text,
                _ => null,
            };
            if (text is { Length: > 0 } && document != Factory.ActiveDocument)
            {
                items.Add(new SearchResult(SearchResultKind.Action, document.Title!, Loc.Instance["QuickLoad.Tab"], 0, () => Load(text)));
            }
        }

        void AddFiles(string folder, string kind)
        {
            if (Directory.Exists(folder))
            {
                items.AddRange(Directory.EnumerateFiles(folder).Order(StringComparer.Ordinal)
                    .Select(f => new SearchResult(SearchResultKind.File, Path.GetFileNameWithoutExtension(f), kind, 0, () => Load(File.ReadAllText(f)))));
            }
        }

        AddFiles(_services.SqlBookmarksFolder, Loc.Instance["QuickLoad.Bookmark"]);
        items.AddRange(_services.Settings.Current.Files.Bookmarks.Where(File.Exists)
            .Select(f => new SearchResult(SearchResultKind.File, Path.GetFileName(f), Loc.Instance["QuickLoad.File"], 0, () => Load(File.ReadAllText(f)))));
        AddFiles(Factory.Files.MonitorsFolder, Loc.Instance["QuickLoad.Monitor"]);
        items.AddRange(_services.History.Search(new Core.History.HistoryQuery { Limit = 30 })
            .Select(h => new SearchResult(SearchResultKind.Action, h.Sql.ReplaceLineEndings(" "), Loc.Instance.Format("QuickLoad.History", h.DataSourceName ?? string.Empty), 0, () => Load(h.Sql))));
        Palette.OpenQuickList(Loc.Instance["Cmd.QuickLoad"], items);
    }

    /// <summary>Puts text into the active console or file tab (after its text), or into a new file tab.</summary>
    private void Load(string text)
    {
        switch (Factory.ActiveDocument)
        {
            case QueryConsoleViewModel console:
                console.Text = console.Text.Length == 0 ? text : console.Text.TrimEnd() + Environment.NewLine + text;
                break;
            case FileDocumentViewModel { CanEdit: true } file:
                file.Text = file.Text.Length == 0 ? text : file.Text.TrimEnd() + Environment.NewLine + text;
                break;
            default:
                NewFile().Text = text;
                break;
        }
    }

    // ---- SQL bookmarks ----------------------------------------------------------------------------

    /// <summary>Keeps the active console's SQL as a bookmark script, with its data source, database and schema in a header.</summary>
    public async Task BookmarkSqlAsync()
    {
        if (Factory.ActiveDocument is not QueryConsoleViewModel console || console.Text.Trim().Length == 0
            || await Prompt.AskAsync(Loc.Instance["Cmd.BookmarkSql"], console.Title ?? "query").ConfigureAwait(true) is not { Length: > 0 } name)
        {
            return;
        }

        var safe = string.Concat(name.Trim().Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
        Directory.CreateDirectory(_services.SqlBookmarksFolder);
        var path = Path.Combine(_services.SqlBookmarksFolder, safe + ".sql");
        var header = FrontMatter.Write(
        [
            new("title", name.Trim()),
            new("datasource", console.Source.Name),
            new("database", console.Source.Database),
            new("schema", console.Source.DefaultSchema),
        ]);
        await File.WriteAllTextAsync(path, header + console.Text).ConfigureAwait(true);
        _services.ScriptAttachments.Set(path, console.Source.Id);
        Factory.Files.Rebuild();
        _services.Notifications.Post(Loc.Instance["Cmd.BookmarkSql"], Loc.Instance.Format("Files.Bookmarked", name.Trim()), NotificationSeverity.Success, "files");
    }

    // ---- LightEdit --------------------------------------------------------------------------------

    /// <summary>LightEdit: one file in a plain window, without tool windows, header or status bar (as from "dude --light-edit file").</summary>
    [ObservableProperty]
    public partial bool IsLightEdit { get; set; }

    partial void OnIsLightEditChanged(bool value) => IsZenMode = value;

    /// <summary>The file LightEdit shows.</summary>
    public string? LightEditFile => (Factory.ActiveDocument as FileDocumentViewModel)?.Path;

    /// <summary>Opens a file alone in LightEdit.</summary>
    public void OpenLightEdit(string path)
    {
        OpenFiles([path]);
        IsLightEdit = true;
        OnPropertyChanged(nameof(LightEditFile));
    }

    /// <summary>Turns LightEdit on for the active file tab, or off.</summary>
    public void ToggleLightEdit()
    {
        IsLightEdit = !IsLightEdit && Factory.ActiveDocument is FileDocumentViewModel;
        OnPropertyChanged(nameof(LightEditFile));
    }

    /// <summary>Leaves LightEdit for the full window.</summary>
    [RelayCommand]
    public void LeaveLightEdit() => IsLightEdit = false;
}
