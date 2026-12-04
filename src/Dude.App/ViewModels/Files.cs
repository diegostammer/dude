using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dock.Model.Mvvm.Controls;
using Dude.App.Localization;
using Dude.App.Services;
using Dude.Core.Connections;
using Dude.Core.Notifications;
using Dude.Core.Settings;

namespace Dude.App.ViewModels;

/// <summary>What a top-level row of the Files tool window shows.</summary>
public enum FileRootKind
{
    None,
    Workspace,
    Attached,
    QueryFiles,
    DataSourceQueries,
    Scratches,
    Bookmarks,
    Monitors,
    Home,
}

/// <summary>A file or folder in the Files tool window (or under a data source in the explorer).</summary>
public sealed class FileNode : ExplorerNode
{
    internal static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase) { ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp", ".ico" };

    private readonly FilesToolViewModel _owner;
    private readonly string? _label;

    public FileNode(FilesToolViewModel owner, string path, bool isDirectory, string root, FileRootKind kind = FileRootKind.None, string? label = null)
    {
        _owner = owner;
        _label = label;
        FullPath = path;
        IsDirectory = isDirectory;
        RootFolder = root;
        Kind = kind;
        if (HasLazyChildren)
        {
            Invalidate();
        }
    }

    /// <summary>The file or folder (for the Bookmarks row, the bookmarks themselves are its children).</summary>
    public string FullPath { get; }

    public bool IsDirectory { get; }

    /// <summary>The shown folder this one is in (what scope patterns are relative to).</summary>
    public string RootFolder { get; }

    public FileRootKind Kind { get; }

    public bool IsRoot => Kind != FileRootKind.None;

    public override string Label => _label ?? Path.GetFileName(Path.TrimEndingDirectorySeparator(FullPath));

    public bool IsImage => !IsDirectory && ImageExtensions.Contains(Path.GetExtension(FullPath));

    public override string Icon => Kind switch
    {
        FileRootKind.Workspace => "Briefcase",
        FileRootKind.Attached => "FolderInput",
        FileRootKind.QueryFiles => "FileCode",
        FileRootKind.DataSourceQueries => "Database",
        FileRootKind.Scratches => "Pencil",
        FileRootKind.Bookmarks => "Star",
        FileRootKind.Monitors => "Activity",
        FileRootKind.Home => "House",
        _ when IsDirectory => "Folder",
        _ when IsImage => "Camera",
        _ => Path.GetExtension(FullPath).Equals(".sql", StringComparison.OrdinalIgnoreCase) ? "FileCode" : "File",
    };

    /// <summary>Size and time of a file (when details are shown); the folder of a top-level row.</summary>
    public override string? Detail
    {
        get
        {
            if (IsRoot)
            {
                return Kind == FileRootKind.Bookmarks ? null : FullPath;
            }

            if (IsDirectory || !_owner.ShowDetails || !File.Exists(FullPath))
            {
                return null;
            }

            var info = new FileInfo(FullPath);
            return $"{FilesToolViewModel.Size(info.Length)} · {info.LastWriteTime.ToString("g", CultureInfo.CurrentCulture)}";
        }
    }

    /// <summary>The colour of the first scope the file is in, if any.</summary>
    public string? Color => IsRoot ? null : _owner.ScopeColor(this);

    public bool HasColor => Color is not null;

    public bool IsExcluded => _owner.Options.Excluded.Contains(FullPath);

    public bool IsBookmarked => _owner.Options.Bookmarks.Contains(FullPath);

    public override bool HasLazyChildren => IsDirectory && Kind is not (FileRootKind.Bookmarks or FileRootKind.QueryFiles);

    protected override Task<IReadOnlyList<ExplorerNode>> LoadChildrenAsync() => Task.FromResult(_owner.ListFolder(this));
}

/// <summary>
/// The Files tool window: the workspace folder, attached folders, each data source's query files, scratch files,
/// bookmarked files, monitoring queries and the home folder, with file actions and searching.
/// </summary>
public sealed partial class FilesToolViewModel : Tool
{
    public FilesToolViewModel(AppServices services)
    {
        Services = services;
        Id = "files";
        Title = Loc.Instance["Files.Title"];
        CanClose = false;
        services.DataSources.Changed += (_, _) => Rebuild();
        Rebuild();
    }

    public AppServices Services { get; }

    internal FilesSettings Options => Services.Settings.Current.Files;

    public ObservableCollection<FileNode> Roots { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFileSelected), nameof(IsFolderSelected), nameof(IsMountSelected), nameof(CanChange), nameof(IsBookmarkedSelected), nameof(CanBookmark),
        nameof(IsExcludedSelected), nameof(CanExclude), nameof(IsImageSelected))]
    public partial FileNode? Selected { get; set; }

    /// <summary>Quick filter: only files whose names contain this text are listed.</summary>
    [ObservableProperty]
    public partial string Filter { get; set; } = string.Empty;

    partial void OnFilterChanged(string value) => Rebuild();

    public bool IsFileSelected => Selected is { IsDirectory: false, IsRoot: false };

    public bool IsImageSelected => Selected is { IsImage: true };

    /// <summary>A folder new files and folders can go in.</summary>
    public bool IsFolderSelected => Selected is { IsDirectory: true, Kind: not (FileRootKind.Bookmarks or FileRootKind.QueryFiles) };

    public bool IsMountSelected => Selected is { Kind: FileRootKind.Attached };

    /// <summary>A file or folder that can be renamed or deleted (not a top-level row).</summary>
    public bool CanChange => Selected is { IsRoot: false };

    public bool CanBookmark => IsFileSelected && !Selected!.IsBookmarked;

    public bool IsBookmarkedSelected => IsFileSelected && Selected!.IsBookmarked;

    public bool CanExclude => Selected is { IsDirectory: true, IsRoot: false, IsExcluded: false };

    public bool IsExcludedSelected => Selected is { IsExcluded: true };

    /// <summary>Asks for a line of text (title, initial text); null when cancelled.</summary>
    public Func<string, string, Task<string?>>? AskText { get; set; }

    /// <summary>Asks a yes/no question; null answers yes.</summary>
    public Func<string, string, Task<bool>>? Confirm { get; set; }

    /// <summary>Opens a file or folder with the system's program (folders open in the file manager).</summary>
    public Func<string, bool> Launch { get; set; } = ExternalLauncher.Open;

    /// <summary>Raised to open a text file in a tab.</summary>
    public event EventHandler<string>? OpenFileRequested;

    /// <summary>Raised to open a tab (image viewer, search, scopes).</summary>
    public event EventHandler<DudeDocument>? DocumentRequested;

    /// <summary>Raised to open (or with true, create) a workspace folder.</summary>
    public event EventHandler<(string Folder, bool Create)>? WorkspaceRequested;

    /// <summary>Raised to open another window on the same workspace.</summary>
    public event EventHandler? NewWindowRequested;

    internal string ScratchesFolder => Path.Combine(Services.Paths.Data, "scratches");

    internal string MonitorsFolder => Path.Combine(Services.Paths.Data, "monitors");

    internal static string HomeFolder => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    /// <summary>Where a data source's query files are kept: in the workspace when one is open, else in DUDE's data folder.</summary>
    public string QueryFolderOf(DataSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        var safe = string.Concat(source.Name.Select(c => Path.GetInvalidFileNameChars().Contains(c) || c is '/' or '\\' ? '_' : c)).Trim();
        return Path.Combine(Services.Workspaces.Current?.Directory ?? Services.Paths.Data, "queries", safe.Length == 0 ? source.Id.ToString("N") : safe);
    }

    internal static string Size(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024.0:0.#} KB",
        _ => $"{bytes / 1024.0 / 1024.0:0.#} MB",
    };

    /// <summary>The folders shown: workspace, attached, query files, scratches, monitors (not home: it is too big to search).</summary>
    internal IReadOnlyList<string> SearchFolders() =>
    [
        .. Roots.Where(r => r.Kind is FileRootKind.Workspace or FileRootKind.Attached or FileRootKind.Scratches or FileRootKind.Monitors).Select(r => r.FullPath),
        .. Services.DataSources.All.Select(QueryFolderOf),
    ];

    /// <summary>Shows the top-level rows again, keeping open folders open.</summary>
    public void Rebuild()
    {
        var open = Roots.SelectMany(r => r.SelfAndDescendants()).OfType<FileNode>().Where(n => n.IsExpanded).Select(n => n.FullPath).ToHashSet(StringComparer.Ordinal);
        var selected = Selected?.FullPath;
        Roots.Clear();
        if (Services.Workspaces.Current is { } workspace)
        {
            Roots.Add(new FileNode(this, workspace.Directory, true, workspace.Directory, FileRootKind.Workspace, workspace.Name));
        }

        foreach (var mount in Options.Mounts.Where(m => m.Workspace is null || m.Workspace == Services.Workspaces.Current?.Directory))
        {
            Roots.Add(new FileNode(this, mount.Path, true, mount.Path, FileRootKind.Attached));
        }

        var queries = new FileNode(this, Path.Combine(Services.Workspaces.Current?.Directory ?? Services.Paths.Data, "queries"), true, string.Empty, FileRootKind.QueryFiles, Loc.Instance["Files.QueryFiles"]);
        foreach (var source in Services.DataSources.All)
        {
            var folder = QueryFolderOf(source);
            queries.Children.Add(new FileNode(this, folder, true, folder, FileRootKind.DataSourceQueries, source.Name));
        }

        Roots.Add(queries);
        if (Options.ShowScratches)
        {
            Roots.Add(new FileNode(this, ScratchesFolder, true, ScratchesFolder, FileRootKind.Scratches, Loc.Instance["Files.Scratches"]));
        }

        if (Options.ShowBookmarks)
        {
            var bookmarks = new FileNode(this, string.Empty, true, string.Empty, FileRootKind.Bookmarks, Loc.Instance["Files.Bookmarks"]);
            foreach (var file in Options.Bookmarks.Where(Matches))
            {
                bookmarks.Children.Add(new FileNode(this, file, false, Path.GetDirectoryName(file)!));
            }

            Roots.Add(bookmarks);
        }

        if (Options.ShowMonitors)
        {
            Roots.Add(new FileNode(this, MonitorsFolder, true, MonitorsFolder, FileRootKind.Monitors, Loc.Instance["Files.Monitors"]));
        }

        if (Options.ShowHome)
        {
            Roots.Add(new FileNode(this, HomeFolder, true, HomeFolder, FileRootKind.Home, Loc.Instance["Files.Home"]));
        }

        Reopen(Roots, open);
        Selected = selected is null ? null : Roots.SelectMany(r => r.SelfAndDescendants()).OfType<FileNode>().FirstOrDefault(n => n.FullPath == selected);
    }

    private static void Reopen(IEnumerable<ExplorerNode> nodes, HashSet<string> open)
    {
        foreach (var node in nodes.OfType<FileNode>().Where(n => open.Contains(n.FullPath)))
        {
            node.IsExpanded = true;
            if (node.HasLazyChildren)
            {
                _ = node.LoadAsync().ContinueWith(_ => Reopen(node.Children, open), TaskScheduler.FromCurrentSynchronizationContext());
            }
            else
            {
                Reopen(node.Children, open);
            }
        }
    }

    private bool Matches(string file) => Filter.Length == 0 || Path.GetFileName(file).Contains(Filter, StringComparison.OrdinalIgnoreCase);

    /// <summary>A folder's folders then files, by name; excluded folders only when asked for; files by the quick filter.</summary>
    internal IReadOnlyList<ExplorerNode> ListFolder(FileNode folder)
    {
        if (!Directory.Exists(folder.FullPath))
        {
            return [new MessageNode(Loc.Instance["Files.Empty"], "Info")];
        }

        var folders = Directory.EnumerateDirectories(folder.FullPath).Where(d => Options.ShowExcluded || !Options.Excluded.Contains(d))
            .Order(NaturalComparer.Instance).Select(d => (ExplorerNode)new FileNode(this, d, true, folder.RootFolder));
        var files = Directory.EnumerateFiles(folder.FullPath).Where(Matches).Order(NaturalComparer.Instance)
            .Select(f => (ExplorerNode)new FileNode(this, f, false, folder.RootFolder));
        List<ExplorerNode> result = [.. folders, .. files];
        return result.Count == 0 ? [new MessageNode(Loc.Instance["Files.Empty"], "Info")] : result;
    }

    // ---- Scopes ---------------------------------------------------------------------------------

    private static Regex Glob(string glob) => new(
        "^" + Regex.Escape(glob).Replace(@"\*\*", "\u0001", StringComparison.Ordinal).Replace(@"\*", "[^/]*", StringComparison.Ordinal)
            .Replace(@"\?", "[^/]", StringComparison.Ordinal).Replace("\u0001", ".*", StringComparison.Ordinal) + "$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    /// <summary>
    /// Whether a file is in a scope: one of its comma-separated globs matches (relative to the shown folder, or the
    /// file name for a glob without "/") and none of its "!" globs does; only "!" globs take everything else.
    /// </summary>
    internal static bool InScope(FileScope scope, string relative)
    {
        var name = relative.Contains('/', StringComparison.Ordinal) ? relative[(relative.LastIndexOf('/') + 1)..] : relative;
        bool Hit(string glob) => Glob(glob).IsMatch(glob.Contains('/', StringComparison.Ordinal) ? relative : name);
        var parts = scope.Pattern.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var includes = parts.Where(p => !p.StartsWith('!')).ToList();
        return (includes.Count == 0 || includes.Any(Hit)) && !parts.Where(p => p.StartsWith('!')).Any(p => Hit(p[1..]));
    }

    internal string? ScopeColor(FileNode node)
    {
        if (Options.Scopes.Count == 0 || node.RootFolder.Length == 0)
        {
            return null;
        }

        var relative = Path.GetRelativePath(node.RootFolder, node.FullPath).Replace('\\', '/');
        return Options.Scopes.FirstOrDefault(s => InScope(s, relative))?.Color;
    }

    // ---- Options --------------------------------------------------------------------------------

    private void SetOption(Action<FilesSettings> set)
    {
        set(Options);
        Services.Settings.Save();
        Rebuild();
        OnPropertyChanged(string.Empty);
    }

    public bool ShowDetails
    {
        get => Options.ShowDetails;
        set => SetOption(o => o.ShowDetails = value);
    }

    public bool ShowExcluded
    {
        get => Options.ShowExcluded;
        set => SetOption(o => o.ShowExcluded = value);
    }

    public bool ShowHome
    {
        get => Options.ShowHome;
        set => SetOption(o => o.ShowHome = value);
    }

    public bool ShowScratches
    {
        get => Options.ShowScratches;
        set => SetOption(o => o.ShowScratches = value);
    }

    public bool ShowBookmarks
    {
        get => Options.ShowBookmarks;
        set => SetOption(o => o.ShowBookmarks = value);
    }

    public bool ShowMonitors
    {
        get => Options.ShowMonitors;
        set => SetOption(o => o.ShowMonitors = value);
    }

    /// <summary>Show query files under each data source in the database explorer.</summary>
    public bool QueryFilesInExplorer
    {
        get => Options.QueryFilesInExplorer;
        set
        {
            SetOption(o => o.QueryFilesInExplorer = value);
            QueryFilesOptionChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Raised when the explorer should lay its data sources out again.</summary>
    public event EventHandler? QueryFilesOptionChanged;

    // ---- Actions --------------------------------------------------------------------------------

    private async Task<string?> Ask(string titleKey, string text) =>
        AskText is null ? null : await AskText(Loc.Instance[titleKey], text).ConfigureAwait(true);

    private void Notify(string message, NotificationSeverity severity = NotificationSeverity.Info) =>
        Services.Notifications.Post(Loc.Instance["Files.Title"], message, severity, "files");

    /// <summary>Opens a file: images in the image viewer, everything else in a text tab.</summary>
    public void OpenFile(string path)
    {
        if (FileNode.ImageExtensions.Contains(Path.GetExtension(path)))
        {
            DocumentRequested?.Invoke(this, new ImageDocumentViewModel(this, path));
        }
        else
        {
            OpenFileRequested?.Invoke(this, path);
        }
    }

    /// <summary>Opens the selected file, or opens/closes the selected folder.</summary>
    [RelayCommand]
    public void Open()
    {
        if (IsFileSelected)
        {
            OpenFile(Selected!.FullPath);
        }
        else if (Selected is { } folder)
        {
            folder.IsExpanded = !folder.IsExpanded;
        }
    }

    [RelayCommand]
    public void OpenExternally()
    {
        if (Selected is { Kind: not FileRootKind.Bookmarks } node && !Launch(node.FullPath))
        {
            Notify(Loc.Instance.Format("Files.LaunchFailed", node.FullPath), NotificationSeverity.Warning);
        }
    }

    /// <summary>Shows the selected file's folder (or the folder itself) in the system's file manager.</summary>
    [RelayCommand]
    public void Reveal()
    {
        if (Selected is { Kind: not FileRootKind.Bookmarks } node)
        {
            var folder = node.IsDirectory ? node.FullPath : Path.GetDirectoryName(node.FullPath)!;
            Directory.CreateDirectory(folder);
            if (!Launch(folder))
            {
                Notify(Loc.Instance.Format("Files.LaunchFailed", folder), NotificationSeverity.Warning);
            }
        }
    }

    /// <summary>Reloads the selected folder (or everything).</summary>
    [RelayCommand]
    public void Refresh() => Rebuild();

    private FileNode? TargetFolder => Selected switch
    {
        { IsDirectory: true, Kind: not (FileRootKind.Bookmarks or FileRootKind.QueryFiles) } folder => folder,
        { IsDirectory: false, Parent: FileNode { Kind: not FileRootKind.Bookmarks } parent } => parent,
        _ => null,
    };

    /// <summary>Creates a file in the selected folder and opens it.</summary>
    [RelayCommand]
    public async Task NewFile()
    {
        if (TargetFolder is { } folder && await Ask("Files.NewFile", "query.sql").ConfigureAwait(true) is { Length: > 0 } name)
        {
            var path = Path.Combine(folder.FullPath, Path.GetFileName(name.Trim()));
            Directory.CreateDirectory(folder.FullPath);
            if (!File.Exists(path))
            {
                await File.WriteAllTextAsync(path, string.Empty).ConfigureAwait(true);
            }

            await ReloadAsync(folder).ConfigureAwait(true);
            OpenFile(path);
        }
    }

    [RelayCommand]
    public async Task NewFolder()
    {
        if (TargetFolder is { } folder && await Ask("Files.NewFolder", string.Empty).ConfigureAwait(true) is { Length: > 0 } name)
        {
            Directory.CreateDirectory(Path.Combine(folder.FullPath, Path.GetFileName(name.Trim())));
            await ReloadAsync(folder).ConfigureAwait(true);
        }
    }

    /// <summary>A new scratch file (kept in DUDE's data folder, whatever the workspace), opened right away.</summary>
    [RelayCommand]
    public async Task NewScratch()
    {
        Directory.CreateDirectory(ScratchesFolder);
        var number = 1;
        while (File.Exists(Path.Combine(ScratchesFolder, $"scratch_{number}.sql")))
        {
            number++;
        }

        var path = Path.Combine(ScratchesFolder, $"scratch_{number}.sql");
        await File.WriteAllTextAsync(path, string.Empty).ConfigureAwait(true);
        if (Roots.FirstOrDefault(r => r.Kind == FileRootKind.Scratches) is { } scratches)
        {
            await ReloadAsync(scratches).ConfigureAwait(true);
        }

        OpenFile(path);
    }

    private static async Task ReloadAsync(FileNode folder)
    {
        folder.IsExpanded = true;
        await folder.LoadAsync().ConfigureAwait(true);
    }

    [RelayCommand]
    public async Task Rename()
    {
        if (Selected is not { IsRoot: false } node || await Ask("Files.Rename", node.Label).ConfigureAwait(true) is not { Length: > 0 } name)
        {
            return;
        }

        var target = Path.Combine(Path.GetDirectoryName(node.FullPath)!, Path.GetFileName(name.Trim()));
        try
        {
            if (node.IsDirectory)
            {
                Directory.Move(node.FullPath, target);
            }
            else
            {
                File.Move(node.FullPath, target);
            }

            Replace(node.FullPath, target);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Notify(e.Message, NotificationSeverity.Error);
        }

        await ReloadParentAsync(node).ConfigureAwait(true);
    }

    /// <summary>Bookmarks and exclusions follow a renamed or moved file or folder.</summary>
    private void Replace(string from, string to)
    {
        static string Moved(string path, string from, string to) =>
            path == from ? to : path.StartsWith(from + Path.DirectorySeparatorChar, StringComparison.Ordinal) ? to + path[from.Length..] : path;
        Options.Bookmarks = [.. Options.Bookmarks.Select(p => Moved(p, from, to))];
        Options.Excluded = [.. Options.Excluded.Select(p => Moved(p, from, to))];
        Services.Settings.Save();
    }

    private async Task ReloadParentAsync(FileNode node)
    {
        if (node.Parent is FileNode { HasLazyChildren: true } parent)
        {
            await ReloadAsync(parent).ConfigureAwait(true);
        }
        else
        {
            Rebuild();
        }
    }

    [RelayCommand]
    public async Task Delete()
    {
        if (Selected is not { IsRoot: false } node
            || (Confirm is not null && !await Confirm(Loc.Instance["Files.Delete"], Loc.Instance.Format("Files.DeleteConfirm", node.FullPath)).ConfigureAwait(true)))
        {
            return;
        }

        try
        {
            if (node.IsDirectory)
            {
                Directory.Delete(node.FullPath, recursive: true);
            }
            else
            {
                File.Delete(node.FullPath);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Notify(e.Message, NotificationSeverity.Error);
        }

        Options.Bookmarks.Remove(node.FullPath);
        Services.Settings.Save();
        await ReloadParentAsync(node).ConfigureAwait(true);
    }

    /// <summary>Attaches a folder: to the open workspace (shown only with it), or for every workspace when none is open.</summary>
    [RelayCommand]
    public async Task Attach()
    {
        if (await Ask("Files.Attach", string.Empty).ConfigureAwait(true) is not { Length: > 0 } answer)
        {
            return;
        }

        var path = Path.GetFullPath(answer.Trim().StartsWith('~') ? HomeFolder + answer.Trim()[1..] : answer.Trim());
        if (!Directory.Exists(path))
        {
            Notify(Loc.Instance.Format("File.NotFound", path), NotificationSeverity.Warning);
            return;
        }

        SetOption(o =>
        {
            o.Mounts.RemoveAll(m => m.Path == path);
            o.Mounts.Add(new MountedFolder(path) { Workspace = Services.Workspaces.Current?.Directory });
        });
    }

    [RelayCommand]
    public void Detach()
    {
        if (Selected is { Kind: FileRootKind.Attached } node)
        {
            SetOption(o => o.Mounts.RemoveAll(m => m.Path == node.FullPath));
        }
    }

    /// <summary>Leaves the selected folder out of the tree and of searches, or takes it back.</summary>
    [RelayCommand]
    public void ToggleExcluded()
    {
        if (Selected is { IsDirectory: true, IsRoot: false } node)
        {
            SetOption(o =>
            {
                if (!o.Excluded.Remove(node.FullPath))
                {
                    o.Excluded.Add(node.FullPath);
                }
            });
        }
    }

    [RelayCommand]
    public void ToggleBookmark()
    {
        if (IsFileSelected)
        {
            var path = Selected!.FullPath;
            SetOption(o =>
            {
                if (!o.Bookmarks.Remove(path))
                {
                    o.Bookmarks.Add(path);
                }
            });
        }
    }

    [RelayCommand]
    public void FindInFiles() => DocumentRequested?.Invoke(this, new FindInFilesViewModel(this));

    [RelayCommand]
    public void ManageScopes() => DocumentRequested?.Invoke(this, new FileScopesViewModel(this));

    /// <summary>Makes a new workspace in a folder (asked) and opens it.</summary>
    [RelayCommand]
    public async Task NewWorkspace()
    {
        if (await Ask("Files.NewWorkspace", Path.Combine(HomeFolder, "dude-workspace")).ConfigureAwait(true) is { Length: > 0 } folder)
        {
            WorkspaceRequested?.Invoke(this, (Path.GetFullPath(folder.Trim()), true));
            Rebuild();
        }
    }

    /// <summary>Moves the open workspace's folder somewhere else (asked) and opens it there.</summary>
    [RelayCommand]
    public async Task MoveWorkspace()
    {
        if (Services.Workspaces.Current is not { } workspace
            || await Ask("Files.MoveWorkspace", workspace.Directory).ConfigureAwait(true) is not { Length: > 0 } answer)
        {
            return;
        }

        var target = Path.GetFullPath(answer.Trim());
        try
        {
            Directory.Move(workspace.Directory, target);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Notify(e.Message, NotificationSeverity.Error);
            return;
        }

        var trusted = Services.Workspaces.TrustOf(workspace.Directory) == Core.Workspaces.TrustDecision.Trusted;
        Services.Settings.Current.RecentWorkspaces.Remove(workspace.Directory);
        foreach (var mount in Options.Mounts.Where(m => m.Workspace == workspace.Directory).ToList())
        {
            Options.Mounts[Options.Mounts.IndexOf(mount)] = mount with { Workspace = target };
        }

        Replace(workspace.Directory, target);
        if (trusted)
        {
            Services.Workspaces.Distrust(workspace.Directory);
            Services.Workspaces.Trust(target);
        }

        WorkspaceRequested?.Invoke(this, (target, false));
        Rebuild();
    }

    /// <summary>Opens another window; it works on the same workspace.</summary>
    [RelayCommand]
    public void NewWindow() => NewWindowRequested?.Invoke(this, EventArgs.Empty);
}

/// <summary>A line of a file that matched a search.</summary>
public sealed record FileMatch(string Path, int Line, string Text)
{
    public string Name => System.IO.Path.GetFileName(Path);

    public string Location => $"{Name}:{Line}";
}

/// <summary>Searches the text of the files shown in the Files tool window (not the home folder).</summary>
public sealed partial class FindInFilesViewModel : DudeDocument
{
    public const string KindName = "findfiles";

    private const int MaxMatches = 1000;
    private readonly FilesToolViewModel _files;

    public FindInFilesViewModel(FilesToolViewModel files, string? id = null)
        : base(KindName, id ?? $"{KindName}:{Guid.NewGuid():N}", Loc.Instance["Files.Find"], "Files.Find") => _files = files;

    public ObservableCollection<FileMatch> Results { get; } = [];

    [ObservableProperty]
    public partial string Query { get; set; } = string.Empty;

    /// <summary>Which files: comma-separated name globs ("*.sql, *.txt").</summary>
    [ObservableProperty]
    public partial string Mask { get; set; } = "*";

    [ObservableProperty]
    public partial bool MatchCase { get; set; }

    [ObservableProperty]
    public partial bool UseRegex { get; set; }

    [ObservableProperty]
    public partial FileMatch? SelectedMatch { get; set; }

    [ObservableProperty]
    public partial string? Status { get; set; }

    [RelayCommand]
    public async Task SearchAsync()
    {
        Results.Clear();
        if (Query.Length == 0)
        {
            return;
        }

        Regex pattern;
        try
        {
            pattern = new Regex(UseRegex ? Query : Regex.Escape(Query), (MatchCase ? RegexOptions.None : RegexOptions.IgnoreCase) | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
        }
        catch (ArgumentException e)
        {
            Status = e.Message;
            return;
        }

        var masks = Mask.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(m => new FileScope(string.Empty, m, string.Empty)).ToList();
        var folders = _files.SearchFolders();
        var excluded = _files.Options.Excluded.ToHashSet(StringComparer.Ordinal);
        var found = await Task.Run(() => Search(folders, excluded, masks, pattern)).ConfigureAwait(true);
        foreach (var match in found)
        {
            Results.Add(match);
        }

        Status = Loc.Instance.Format("Files.Found", found.Count, found.Select(m => m.Path).Distinct().Count());
    }

    private static List<FileMatch> Search(IReadOnlyList<string> folders, HashSet<string> excluded, List<FileScope> masks, Regex pattern)
    {
        var matches = new List<FileMatch>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in folders.Where(Directory.Exists).SelectMany(f => Files(f, excluded)))
        {
            if (!seen.Add(file) || (masks.Count > 0 && !masks.Any(m => FilesToolViewModel.InScope(m, Path.GetFileName(file)))) || new FileInfo(file).Length > 5_000_000)
            {
                continue;
            }

            var lines = File.ReadAllLines(file);
            if (lines.Any(l => l.Contains('\0', StringComparison.Ordinal)))
            {
                continue; // a binary file
            }

            for (var i = 0; i < lines.Length && matches.Count < MaxMatches; i++)
            {
                if (pattern.IsMatch(lines[i]))
                {
                    matches.Add(new FileMatch(file, i + 1, lines[i].Trim()));
                }
            }
        }

        return matches;
    }

    private static IEnumerable<string> Files(string folder, HashSet<string> excluded) =>
        Directory.EnumerateFiles(folder).Concat(Directory.EnumerateDirectories(folder).Where(d => !excluded.Contains(d)).SelectMany(d => Files(d, excluded)));

    /// <summary>Opens the file of the selected match.</summary>
    [RelayCommand]
    public void OpenMatch()
    {
        if (SelectedMatch is { } match)
        {
            _files.OpenFile(match.Path);
        }
    }
}

/// <summary>An image file, shown as it is; it can be opened in the system's image program.</summary>
public sealed partial class ImageDocumentViewModel(FilesToolViewModel files, string path)
    : DudeDocument(KindName, $"{KindName}:{path}", System.IO.Path.GetFileName(path))
{
    public const string KindName = "image";

    public string Path { get; } = path;

    public override string ObjectKey => "file:" + Path;

    [RelayCommand]
    public void OpenExternally() => files.Launch(Path);
}

/// <summary>The file scopes: named sets of files (by glob patterns) shown in a colour of their own.</summary>
public sealed partial class FileScopesViewModel : DudeDocument
{
    public const string KindName = "fscopes";

    private readonly FilesToolViewModel _files;

    public FileScopesViewModel(FilesToolViewModel files, string? id = null)
        : base(KindName, id ?? KindName, Loc.Instance["Files.Scopes"], "Files.Scopes")
    {
        _files = files;
        Refresh();
    }

    public ObservableCollection<FileScope> Scopes { get; } = [];

    /// <summary>The colours a scope can have.</summary>
    public static IReadOnlyList<string> Colors { get; } = ["#E5534B", "#D29922", "#3FB950", "#2F81F7", "#A371F7", "#DB61A2", "#768390"];

    [ObservableProperty]
    public partial FileScope? SelectedScope { get; set; }

    [ObservableProperty]
    public partial string Name { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Pattern { get; set; } = "*.sql";

    [ObservableProperty]
    public partial string Color { get; set; } = Colors[0];

    private void Refresh()
    {
        Scopes.Clear();
        foreach (var scope in _files.Options.Scopes)
        {
            Scopes.Add(scope);
        }
    }

    private void Changed()
    {
        _files.Services.Settings.Save();
        _files.Rebuild();
        Refresh();
    }

    [RelayCommand]
    public void AddScope()
    {
        if (Name.Trim().Length > 0 && Pattern.Trim().Length > 0)
        {
            _files.Options.Scopes.RemoveAll(s => s.Name == Name.Trim());
            _files.Options.Scopes.Add(new FileScope(Name.Trim(), Pattern.Trim(), Color));
            Changed();
            Name = string.Empty;
        }
    }

    [RelayCommand]
    public void RemoveScope()
    {
        if (SelectedScope is { } scope)
        {
            _files.Options.Scopes.Remove(scope);
            Changed();
        }
    }
}
