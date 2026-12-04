namespace Dude.Core.Settings;

/// <summary>A folder shown in the Files tool window: for every workspace, or only for one.</summary>
public sealed record MountedFolder(string Path)
{
    /// <summary>The workspace folder it was attached to; null when shown whatever the workspace.</summary>
    public string? Workspace { get; init; }
}

/// <summary>
/// A named set of files ("*.sql", "reports/**", "!tmp/*": globs relative to a shown folder, "!" excluding) and the
/// colour its files are shown in.
/// </summary>
public sealed record FileScope(string Name, string Pattern, string Color);

/// <summary>Options of the Files tool window.</summary>
public sealed class FilesSettings
{
    /// <summary>Folders attached by the user.</summary>
    public List<MountedFolder> Mounts { get; set; } = [];

    /// <summary>Folders (full paths) left out of the tree and of searches.</summary>
    public List<string> Excluded { get; set; } = [];

    /// <summary>Files (full paths) shown in the "Bookmarks" folder.</summary>
    public List<string> Bookmarks { get; set; } = [];

    public List<FileScope> Scopes { get; set; } = [];

    /// <summary>Show size and modification time next to files.</summary>
    public bool ShowDetails { get; set; }

    /// <summary>Show excluded folders (dimmed) instead of leaving them out.</summary>
    public bool ShowExcluded { get; set; }

    public bool ShowHome { get; set; } = true;

    public bool ShowScratches { get; set; } = true;

    public bool ShowBookmarks { get; set; } = true;

    public bool ShowMonitors { get; set; } = true;

    /// <summary>Show each data source's query files under its node in the database explorer.</summary>
    public bool QueryFilesInExplorer { get; set; } = true;
}
