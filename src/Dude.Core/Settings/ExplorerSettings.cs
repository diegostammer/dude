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

    /// <summary>Inserts the name of a table, view, routine or column at the caret of the data source's console.</summary>
    InsertName,

    /// <summary>Opens the object's designer (tables, users, logins and every other object with a form).</summary>
    OpenDesigner,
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

/// <summary>How much the explorer loads of a schema.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ExplorerLevel>))]
public enum ExplorerLevel
{
    /// <summary>Names only (fastest).</summary>
    NamesOnly,

    /// <summary>Everything but view and routine sources.</summary>
    NoSources,

    /// <summary>Everything, sources included.</summary>
    Full,
}

/// <summary>A schema's introspection level set by the user, overriding the data source's.</summary>
public sealed record SchemaLevel(Guid DataSourceId, string Schema, ExplorerLevel Level);

/// <summary>
/// An object filter: names to keep (include) and to hide (exclude), with % and _ wildcards, for one kind or every kind,
/// everywhere or in one data source and container ("db.schema").
/// </summary>
public sealed record ObjectFilter(string? Kind, string? Include, string? Exclude)
{
    public Guid? DataSourceId { get; init; }

    /// <summary>Path of the container the filter applies under ("db" or "db.schema"); null: everywhere.</summary>
    public string? Container { get; init; }
}

/// <summary>A named set of object filters; one set is active at a time.</summary>
public sealed record FilterSet(string Name, IReadOnlyList<ObjectFilter> Filters);

/// <summary>Tags the user put on an object in the tree (data sources keep theirs in their own Tags).</summary>
public sealed record ObjectTags(Guid DataSourceId, string? Database, IReadOnlyList<string> Path, string Kind, IReadOnlyList<string> Tags);

/// <summary>A label the user gave an object in the tree (its real name stays in the tooltip).</summary>
public sealed record ObjectLabel(Guid DataSourceId, string? Database, IReadOnlyList<string> Path, string Kind, string Label);

/// <summary>
/// A virtual folder grouping databases or objects of a container (the "Databases" level, or "db.schema" for its
/// tables, views…); "a/b" nests folders. Hidden folders hide their members.
/// </summary>
public sealed record VirtualFolder(Guid DataSourceId, string Container, string Name, IReadOnlyList<string> Members)
{
    public bool Hidden { get; init; }
}

/// <summary>Where a data source's virtual objects are kept, when not in the default place.</summary>
public sealed record VirtualObjectsFile(Guid DataSourceId, string Path);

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

    /// <summary>Mark SQL Server data sources, databases and policies that fail an enabled policy (the server's policy health state).</summary>
    public bool ShowPolicyHealth { get; set; }

    public ExplorerSortOrder SortOrder { get; set; }

    public ExplorerViewMode ViewMode { get; set; }

    /// <summary>Object kinds hidden in the custom view mode (ObjectKind names).</summary>
    public List<string> HiddenKinds { get; set; } = [];

    /// <summary>Folders per kind ("Tables", "Views"); off lists objects directly under their schema.</summary>
    public bool GroupByKind { get; set; } = true;

    /// <summary>Objects sharing a name prefix ("order_…") get a folder of their own.</summary>
    public bool GroupByPrefix { get; set; }

    /// <summary>Only the data sources of this driver show (each engine's registrations apart); null for all.</summary>
    public string? EngineFilter { get; set; }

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

    /// <summary>Seconds a node may take to load its children before the explorer gives up and says so (0 = no limit).</summary>
    public int ExpandTimeoutSeconds { get; set; }

    /// <summary>Reload a data source after a console changes its structure (CREATE, ALTER, DROP…).</summary>
    public bool SyncAfterDdl { get; set; } = true;

    public List<ObjectBookmark> Bookmarks { get; set; } = [];

    /// <summary>Objects the user hid from the tree.</summary>
    public List<ObjectBookmark> HiddenObjects { get; set; } = [];

    /// <summary>Objects the tree is narrowed to ("show only this"), per data source.</summary>
    public List<ObjectBookmark> OnlyObjects { get; set; } = [];

    /// <summary>Select the object of the active tab in the tree when switching tabs.</summary>
    public bool FollowActiveTab { get; set; }

    /// <summary>Pick each schema's level from its size (small and default schemas in full, huge ones names only).</summary>
    public bool AutoLevel { get; set; }

    /// <summary>Levels the user set on single schemas.</summary>
    public List<SchemaLevel> SchemaLevels { get; set; } = [];

    /// <summary>Show each schema's introspection level next to it.</summary>
    public bool ShowLevels { get; set; }

    /// <summary>Refresh always reloads everything instead of only what changed.</summary>
    public bool FullReloads { get; set; }

    public List<FilterSet> FilterSets { get; set; } = [];

    /// <summary>Name of the filter set in use; null: none.</summary>
    public string? ActiveFilterSet { get; set; }

    public List<ObjectLabel> Labels { get; set; } = [];

    /// <summary>Tags on objects of the tree.</summary>
    public List<ObjectTags> ObjectTags { get; set; } = [];

    /// <summary>The colour of each tag (#RRGGBB); a tag without one gets a colour from its name.</summary>
    public Dictionary<string, string> TagColors { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public List<VirtualFolder> VirtualFolders { get; set; } = [];

    /// <summary>Show the members of virtual folders without the folders.</summary>
    public bool FlattenVirtualFolders { get; set; }

    /// <summary>System catalogs (pg_catalog, information_schema) taken from DUDE's bundled metadata instead of the server.</summary>
    public List<string> BundledCatalogs { get; set; } = [];

    /// <summary>The command-line client opened by "Open psql" (a name on the PATH or a full path).</summary>
    public string PsqlPath { get; set; } = "psql";

    /// <summary>Virtual object files kept somewhere else than the default place.</summary>
    public List<VirtualObjectsFile> VirtualObjectFiles { get; set; } = [];
}
