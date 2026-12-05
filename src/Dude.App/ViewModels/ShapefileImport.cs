using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.App.Services;
using Dude.Core.Connections;
using Dude.Tools.Import;

namespace Dude.App.ViewModels;

/// <summary>
/// Loads an ESRI shapefile (.shp with its .dbf, .prj and .cpg) into a MySQL or MariaDB table: a new table with a
/// column per attribute, a geometry column with the SRID and a spatial index, or an existing table whose columns of
/// the same names take the attributes.
/// </summary>
public sealed partial class ShapefileImportViewModel : AdminDocument
{
    public const string KindName = "shapefile-import";

    private Shapefile? _file;

    public ShapefileImportViewModel(AppServices services, DataSource source, string schema, string? table)
        : base(services, source, KindName, $"{KindName}:{source.Id:N}:{Guid.NewGuid():N}", Loc.Instance.Format("Shapefile.Title", schema))
    {
        Schema = schema;
        Targets = [new(false, Loc.Instance["Shapefile.NewTable"]), new(true, Loc.Instance["Shapefile.ExistingTable"])];
        Target = Targets[table is null ? 0 : 1];
        ExistingTable = table;
    }

    /// <summary>Every import is a tab of its own.</summary>
    public override string ObjectKey => Id;

    /// <summary>The database the table is in.</summary>
    public string Schema { get; }

    [ObservableProperty]
    public partial string FilePath { get; set; } = string.Empty;

    /// <summary>What the file holds: its features, geometry type and attributes.</summary>
    [ObservableProperty]
    public partial string? FileSummary { get; private set; }

    /// <summary>A new table or an existing one.</summary>
    public IReadOnlyList<Choice<bool>> Targets { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNewTable), nameof(IsExistingTable))]
    public partial Choice<bool> Target { get; set; }

    public bool IsExistingTable => Target.Value;

    public bool IsNewTable => !Target.Value;

    /// <summary>The new table's name (the file's name at first).</summary>
    [ObservableProperty]
    public partial string NewTable { get; set; } = string.Empty;

    /// <summary>The database's tables.</summary>
    public ObservableCollection<string> Tables { get; } = [];

    [ObservableProperty]
    public partial string? ExistingTable { get; set; }

    /// <summary>The geometry column (of a new table: its name; of an existing one: chosen from its spatial columns).</summary>
    [ObservableProperty]
    public partial string GeometryColumn { get; set; } = "shape";

    /// <summary>The existing table's spatial columns.</summary>
    public ObservableCollection<string> GeometryColumns { get; } = [];

    /// <summary>The spatial reference system of the shapes (from the .prj file when it names one).</summary>
    [ObservableProperty]
    public partial decimal Srid { get; set; }

    /// <summary>A new table gets a spatial index on its geometry column (which is then NOT NULL).</summary>
    [ObservableProperty]
    public partial bool SpatialIndex { get; set; } = true;

    /// <summary>Chooses the .shp file (title); null when cancelled.</summary>
    public Func<string, Task<string?>>? PickFile { get; set; }

    /// <summary>The server's version text (VERSION()).</summary>
    private string _version = string.Empty;

    protected override async Task LoadAsync()
    {
        var rows = await QueryAsync(
            $"SELECT TABLE_NAME FROM information_schema.TABLES WHERE TABLE_SCHEMA = {Dialect.Literal(Schema)} AND TABLE_TYPE = 'BASE TABLE' ORDER BY TABLE_NAME").ConfigureAwait(true);
        var selected = ExistingTable;
        Tables.Clear();
        foreach (var row in rows)
        {
            Tables.Add(Text(row[0]));
        }

        ExistingTable = selected;
        _version = Text((await QueryAsync("SELECT VERSION()").ConfigureAwait(true))[0][0]);
        await LoadGeometryColumnsAsync().ConfigureAwait(true);
    }

    partial void OnExistingTableChanged(string? value) => _ = LoadGeometryColumnsAsync();

    private async Task LoadGeometryColumnsAsync()
    {
        if (ExistingTable is not { } table || _version.Length == 0)
        {
            return;
        }

        var rows = await QueryAsync(
            $"SELECT COLUMN_NAME FROM information_schema.COLUMNS WHERE TABLE_SCHEMA = {Dialect.Literal(Schema)} AND TABLE_NAME = {Dialect.Literal(table)} "
            + "AND DATA_TYPE IN ('geometry','point','linestring','polygon','multipoint','multilinestring','multipolygon','geometrycollection','geomcollection') ORDER BY ORDINAL_POSITION").ConfigureAwait(true);
        GeometryColumns.Clear();
        foreach (var row in rows)
        {
            GeometryColumns.Add(Text(row[0]));
        }

        if (IsExistingTable && GeometryColumns.Count > 0)
        {
            GeometryColumn = GeometryColumns[0];
        }
    }

    [RelayCommand]
    public async Task BrowseAsync()
    {
        if (PickFile is not null && await PickFile(Loc.Instance["Shapefile.Choose"]).ConfigureAwait(true) is { } file)
        {
            FilePath = file;
        }
    }

    /// <summary>Reads the file as soon as it is chosen: its summary, the SRID of its .prj and a table name.</summary>
    partial void OnFilePathChanged(string value)
    {
        _file = null;
        FileSummary = null;
        if (!File.Exists(value))
        {
            return;
        }

        try
        {
            _file = Shapefile.Read(value);
            FileSummary = Loc.Instance.Format("Shapefile.Summary", _file.Records.Count, _file.GeometryType, string.Join(", ", _file.Fields.Select(f => $"{f.Name} {f.SqlType}")),
                _file.Srid?.ToString(CultureInfo.InvariantCulture) ?? Loc.Instance["Shapefile.NoSrid"]);
            Srid = _file.Srid ?? 0;
            NewTable = Path.GetFileNameWithoutExtension(value).ToLowerInvariant();
            StatusIsError = false;
            Status = null;
        }
        catch (Exception e) when (e is InvalidDataException or IOException or ArgumentException)
        {
            Status = Loc.Instance.Format("Shapefile.Unreadable", e.Message);
            StatusIsError = true;
        }
    }

    private bool IsMySql8 => !_version.Contains("MariaDB", StringComparison.OrdinalIgnoreCase) && Version.TryParse(_version.Split('-')[0], out var v) && v.Major >= 8;

    /// <summary>Creates the table (when new) and inserts the features.</summary>
    [RelayCommand]
    public async Task ImportAsync()
    {
        if (_file is not { } file)
        {
            Status = Loc.Instance["Shapefile.NoFile"];
            StatusIsError = true;
            return;
        }

        var table = IsNewTable ? NewTable.Trim() : ExistingTable ?? string.Empty;
        if (table.Length == 0 || GeometryColumn.Trim().Length == 0)
        {
            Status = Loc.Instance["Shapefile.NoTable"];
            StatusIsError = true;
            return;
        }

        IsBusy = true;
        try
        {
            var srid = (int)Srid;
            var geographic = IsMySql8 && srid != 0 && Convert.ToInt64((await QueryAsync(
                $"SELECT COUNT(*) FROM INFORMATION_SCHEMA.ST_SPATIAL_REFERENCE_SYSTEMS WHERE SRS_ID = {srid} AND DEFINITION LIKE 'GEOGCS%'").ConfigureAwait(true))[0][0], CultureInfo.InvariantCulture) > 0;
            var options = new ShapefileImportOptions(Schema, table, GeometryColumn.Trim(), srid, IsNewTable && SpatialIndex, IsMySql8, geographic);
            IReadOnlyList<string?> columns;
            var notNull = options.SpatialIndex;
            if (IsNewTable)
            {
                await QueryAsync(ShapefileImport.CreateTable(file, Dialect, options)).ConfigureAwait(true);
                columns = [.. file.Fields.Select(f => (string?)f.Name)];
            }
            else
            {
                var existing = await QueryAsync(
                    $"SELECT COLUMN_NAME, IS_NULLABLE FROM information_schema.COLUMNS WHERE TABLE_SCHEMA = {Dialect.Literal(Schema)} AND TABLE_NAME = {Dialect.Literal(table)} ORDER BY ORDINAL_POSITION").ConfigureAwait(true);
                columns = ShapefileImport.MatchColumns(file, [.. existing.Select(r => Text(r[0]))], options.GeometryColumn);
                notNull = existing.Any(r => string.Equals(Text(r[0]), options.GeometryColumn, StringComparison.OrdinalIgnoreCase) && Text(r[1]) == "NO");
            }

            foreach (var insert in ShapefileImport.Inserts(file, Dialect, options, columns, notNull))
            {
                await QueryAsync(insert).ConfigureAwait(true);
            }

            var loaded = file.Records.Count(r => !notNull || r.Wkt is not null);
            Status = Loc.Instance.Format("Shapefile.Done", loaded, table, file.Records.Count - loaded);
            StatusIsError = false;
            if (IsNewTable)
            {
                await LoadAsync().ConfigureAwait(true);
            }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Status = e.Message;
            StatusIsError = true;
        }
        finally
        {
            IsBusy = false;
        }
    }
}
