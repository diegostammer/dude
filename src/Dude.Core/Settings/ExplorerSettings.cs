using System.Text.Json.Serialization;

namespace Dude.Core.Settings;

/// <summary>How the database explorer orders objects.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ExplorerSortOrder>))]
public enum ExplorerSortOrder
{
    /// <summary>By name, ignoring case, with numbers in numeric order ("t2" before "t10").</summary>
    Alphabetical,

    /// <summary>In the order the server lists them.</summary>
    Natural,
}

/// <summary>What double-clicking a table or view in the explorer does.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ExplorerDoubleClick>))]
public enum ExplorerDoubleClick
{
    OpenData,
    ShowDefinition,
    Expand,
}

/// <summary>How much the explorer shows.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ExplorerViewMode>))]
public enum ExplorerViewMode
{
    /// <summary>Every kind of object, grouped in folders.</summary>
    Advanced,

    /// <summary>Only tables and views, without their columns and keys.</summary>
    Simple,

    /// <summary>The kinds the user chose (<see cref="ExplorerSettings.HiddenKinds"/>).</summary>
    Custom,
}

/// <summary>A database object the user pinned in the explorer.</summary>
public sealed record ObjectBookmark(Guid DataSourceId, string? Database, IReadOnlyList<string> Path, string Kind);

/// <summary>Options of the database explorer.</summary>
public sealed class ExplorerSettings
{
    public bool ShowSystemObjects { get; set; }

    public bool ShowOnlyFavourites { get; set; }

    public bool ShowConnectedOnly { get; set; }

    /// <summary>Show hidden data sources too.</summary>
    public bool ShowHidden { get; set; }

    /// <summary>Data sources the user hid, by id.</summary>
    public List<Guid> HiddenDataSources { get; set; } = [];

    /// <summary>Privacy mode: no host or database names next to data sources.</summary>
    public bool HideHosts { get; set; }

    /// <summary>Show comments instead of types and row counts.</summary>
    public bool ShowComments { get; set; }

    public bool ShowSizes { get; set; }

    /// <summary>Show when each schema was last loaded.</summary>
    public bool ShowRefreshTime { get; set; }

    public ExplorerSortOrder SortOrder { get; set; }

    public ExplorerViewMode ViewMode { get; set; }

    /// <summary>Object kinds hidden in the custom view mode (ObjectKind names).</summary>
    public List<string> HiddenKinds { get; set; } = [];

    /// <summary>Folders per kind ("Tables", "Views"); off lists objects directly under their schema.</summary>
    public bool GroupByKind { get; set; } = true;

    /// <summary>Objects sharing a name prefix ("order_…") get a folder of their own.</summary>
    public bool GroupByPrefix { get; set; }

    /// <summary>A folder holding one object shows the object instead.</summary>
    public bool CompactFolders { get; set; }

    /// <summary>Columns, keys and indexes under tables.</summary>
    public bool ShowTableChildren { get; set; } = true;

    /// <summary>Keys, indexes and triggers also listed under their schema.</summary>
    public bool ConstraintsUnderSchema { get; set; }

    /// <summary>Hide tables the server estimates to be empty.</summary>
    public bool NonEmptyTablesOnly { get; set; }

    /// <summary>Only the connected database and its default schema.</summary>
    public bool DefaultSchemaOnly { get; set; }

    public ExplorerDoubleClick DoubleClick { get; set; }

    /// <summary>Objects open in a tab are shown in bold.</summary>
    public bool BoldOpenObjects { get; set; } = true;

    /// <summary>Load view and routine sources with the tree (slower, but searchable).</summary>
    public bool LoadSources { get; set; }

    /// <summary>Reload connected data sources every so many minutes (0 = never).</summary>
    public int RefreshMinutes { get; set; }

    /// <summary>Reload a data source after a console changes its structure (CREATE, ALTER, DROP…).</summary>
    public bool SyncAfterDdl { get; set; } = true;

    public List<ObjectBookmark> Bookmarks { get; set; } = [];

    /// <summary>Objects the user hid from the tree.</summary>
    public List<ObjectBookmark> HiddenObjects { get; set; } = [];

    /// <summary>Objects the tree is narrowed to ("show only this"), per data source.</summary>
    public List<ObjectBookmark> OnlyObjects { get; set; } = [];

    /// <summary>Select the object of the active tab in the tree when switching tabs.</summary>
    public bool FollowActiveTab { get; set; }
}
