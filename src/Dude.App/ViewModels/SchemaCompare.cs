using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.App.Services;
using Dude.Core.Connections;
using Dude.Sdk.Metadata;
using Dude.Sdk.Modeling;
using Dude.Tools.Modeling;

namespace Dude.App.ViewModels;

/// <summary>Where one side of a schema comparison comes from.</summary>
public enum SchemaSideKind
{
    /// <summary>A schema of a connected data source.</summary>
    Live,

    /// <summary>A SQL script (CREATE statements).</summary>
    Script,

    /// <summary>A DUDE model file.</summary>
    Model,

    /// <summary>A SQL Server .dacpac (SQL Server comparisons).</summary>
    Dacpac,

    /// <summary>A SQL project (.sqlproj; SQL Server comparisons).</summary>
    Project,
}

/// <summary>One side of a schema comparison: a live schema, a script or a model file, and the schema in it.</summary>
public sealed partial class SchemaSide : ObservableObject
{
    public SchemaSide(string label, IReadOnlyList<DataSource> sources, DataSource? source, string schema, bool sqlServer = false)
    {
        Label = label;
        Sources = sources;
        Kinds = sqlServer
            ? [new(SchemaSideKind.Live, Loc.Instance["SchemaCompare.Live"]), new(SchemaSideKind.Dacpac, Loc.Instance["Dac.DacpacFile"]), new(SchemaSideKind.Project, Loc.Instance["SqlCmp.Project"])]
            : [new(SchemaSideKind.Live, Loc.Instance["SchemaCompare.Live"]), new(SchemaSideKind.Script, Loc.Instance["SchemaCompare.Script"]), new(SchemaSideKind.Model, Loc.Instance["SchemaCompare.Model"])];
        Kind = Kinds[0];
        Source = source ?? sources.FirstOrDefault();
        Schema = schema;
    }

    /// <summary>"Source" or "Target", for the side's accessible names.</summary>
    public string Label { get; }

    public IReadOnlyList<Choice<SchemaSideKind>> Kinds { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLive), nameof(IsFile))]
    public partial Choice<SchemaSideKind> Kind { get; set; }

    public bool IsLive => Kind.Value == SchemaSideKind.Live;

    public bool IsFile => !IsLive;

    public IReadOnlyList<DataSource> Sources { get; }

    [ObservableProperty]
    public partial DataSource? Source { get; set; }

    /// <summary>The schema (MySQL database) compared; for a file, empty takes its first schema.</summary>
    [ObservableProperty]
    public partial string Schema { get; set; }

    [ObservableProperty]
    public partial string File { get; set; } = string.Empty;

    public string KindName => Loc.Instance.Format("SchemaCompare.SideKind", Label);

    public string SourceName => Loc.Instance.Format("SchemaCompare.SideSource", Label);

    public string SchemaName => Loc.Instance.Format("SchemaCompare.SideSchema", Label);

    public string FileName => Loc.Instance.Format("SchemaCompare.SideFile", Label);

    public string BrowseName => Loc.Instance.Format("SchemaCompare.SideBrowse", Label);

    /// <summary>Chooses a file to read; null when cancelled.</summary>
    public Func<Task<string?>>? PickFile { get; set; }

    [RelayCommand]
    public async Task Browse()
    {
        if (PickFile is not null && await PickFile().ConfigureAwait(true) is { } file)
        {
            File = file;
        }
    }

    /// <summary>What the side reads as, for the report ("Shop: shop", "model.dudemodel: shop").</summary>
    public string Describe(string schema) => IsLive ? $"{Source?.Name}: {schema}" : $"{Path.GetFileName(File)}: {schema}";
}

/// <summary>A difference as the schema comparison lists it.</summary>
public sealed record SchemaDifferenceLine(string Change, string Kind, string Name, string Details);

/// <summary>
/// Compares two schemas, each from a live data source, a SQL script or a model file: lists the tables, views and
/// routines missing, extra or different (with their columns, indexes and foreign keys), writes a report, and the
/// script that makes the target like the source (ALTER statements, or DROP and CREATE as an export does), copied,
/// saved or opened in a console of the target to run.
/// </summary>
public sealed partial class SchemaCompareViewModel : DudeDocument
{
    public const string KindName = "schema-compare";

    private readonly AppServices _services;
    private IReadOnlyList<SchemaDifference> _differences = [];
    private (ModelSchema Source, ModelSchema Target)? _schemas;

    public SchemaCompareViewModel(AppServices services, DataSource source, string schema)
        : base(KindName, $"{KindName}:{Guid.NewGuid():N}", Loc.Instance.Format("SchemaCompare.Title", schema))
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(source);
        _services = services;
        DataSource = source;
        IsSqlServer = source.DriverId == SqlServerTools.DriverId;
        Sql = IsSqlServer ? null : services.Drivers.Get(source.DriverId).ModelSql ?? throw new ArgumentException("The engine has no model SQL.", nameof(source));
        IReadOnlyList<DataSource> sources = [.. services.DataSources.All.Where(s => s.DriverId == source.DriverId)];
        Left = new SchemaSide(Loc.Instance["SchemaCompare.Source"], sources, sources.FirstOrDefault(s => s.Id == source.Id), schema, IsSqlServer);
        Right = new SchemaSide(Loc.Instance["SchemaCompare.Target"], sources, sources.FirstOrDefault(s => s.Id == source.Id), string.Empty, IsSqlServer);
        Modes = [new(SyncMode.Alter, Loc.Instance["SchemaCompare.ModeAlter"]), new(SyncMode.Recreate, Loc.Instance["SchemaCompare.ModeRecreate"])];
        Mode = Modes[0];
    }

    /// <summary>Every comparison is a tab of its own.</summary>
    public override string ObjectKey => Id;

    /// <summary>The data source the comparison started from (its engine writes the scripts).</summary>
    public DataSource DataSource { get; }

    private IModelSql? Sql { get; }

    public SchemaSide Left { get; }

    public SchemaSide Right { get; }

    public IReadOnlyList<Choice<SyncMode>> Modes { get; }

    [ObservableProperty]
    public partial Choice<SyncMode> Mode { get; set; }

    /// <summary>The script drops tables, views and routines only the target has.</summary>
    [ObservableProperty]
    public partial bool DropExtra { get; set; }

    /// <summary>The tables the script creates get the source's rows (read when comparing; a live source only).</summary>
    [ObservableProperty]
    public partial bool CopyData { get; set; }

    /// <summary>Rows read from each table at most when the data is copied.</summary>
    public const int RowLimit = 100_000;

    partial void OnCopyDataChanged(bool value) => WriteScript();

    partial void OnModeChanged(Choice<SyncMode> value) => WriteScript();

    partial void OnDropExtraChanged(bool value) => WriteScript();

    public ObservableCollection<SchemaDifferenceLine> Differences { get; } = [];

    [ObservableProperty]
    public partial string Report { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string Script { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string? Status { get; private set; }

    [ObservableProperty]
    public partial bool StatusIsError { get; private set; }

    /// <summary>Puts text on the clipboard.</summary>
    public Action<string>? Copy { get; set; }

    /// <summary>Chooses a file to write (title, suggested name); null when cancelled.</summary>
    public Func<string, string, Task<string?>>? SaveFile { get; set; }

    /// <summary>Opens a console on a data source holding a script.</summary>
    public Action<DataSource, string>? OpenConsole { get; set; }

    /// <summary>Reads one side into a model schema.</summary>
    private async Task<(ModelSchema Schema, string Name)> ReadAsync(SchemaSide side)
    {
        if (side.IsLive)
        {
            var source = side.Source ?? throw new InvalidOperationException(Loc.Instance["SchemaCompare.NoSource"]);
            var name = side.Schema.Trim();
            await using var connection = await _services.Connections.OpenAsync(source, _services.DataSources).ConfigureAwait(true);
            var root = await ((ISchemaInspector)connection.Session).InspectAsync(InspectionScope.Of(name)).ConfigureAwait(true);
            var model = new DataModel { Engine = source.DriverId };
            CatalogImport.Import(model, CatalogImport.Importable(root).Where(o => o.SchemaName == name), ConflictRule.Skip);
            var schema = model.Schemas.FirstOrDefault(s => s.Name == name) ?? new ModelSchema { Name = name };
            if (side == Left && CopyData)
            {
                var dialect = _services.Drivers.Get(source.DriverId).Dialect;
                foreach (var table in schema.Tables)
                {
                    await foreach (var e in connection.Session.ExecuteAsync($"SELECT * FROM {dialect.Qualify(name, table.Name)}", new Sdk.Sessions.ExecutionOptions { MaxRows = RowLimit }).ConfigureAwait(true))
                    {
                        switch (e)
                        {
                            case Sdk.Sessions.RowsChunk chunk:
                                table.Inserts.AddRange(chunk.Rows.Select(row => row.Select(v => v is null or DBNull ? null : dialect.Literal(v)).ToList()));
                                break;
                            case Sdk.Sessions.RequestCompleted { Error: { } failed }:
                                throw new InvalidOperationException(failed.Text);
                        }
                    }
                }
            }

            return (schema, side.Describe(name));
        }

        var text = await File.ReadAllTextAsync(side.File.Trim()).ConfigureAwait(true);
        var read = side.Kind.Value == SchemaSideKind.Model ? ModelFile.Deserialize(text) : Sql!.ImportScript(text, side.Schema.Trim() is { Length: > 0 } s ? s : "schema");
        var found = read.Schemas.FirstOrDefault(x => string.Equals(x.Name, side.Schema.Trim(), StringComparison.OrdinalIgnoreCase)) ?? read.Schemas.FirstOrDefault()
            ?? throw new InvalidOperationException(Loc.Instance.Format("SchemaCompare.NoSchema", Path.GetFileName(side.File)));
        return (found, side.Describe(found.Name));
    }

    /// <summary>Reads both sides and lists their differences, with the report and the synchronization script.</summary>
    [RelayCommand]
    public async Task CompareAsync()
    {
        if (IsSqlServer)
        {
            await CompareSqlServerAsync().ConfigureAwait(true);
            return;
        }

        IsBusy = true;
        Differences.Clear();
        Status = Loc.Instance["SchemaCompare.Running"];
        StatusIsError = false;
        try
        {
            var (source, sourceName) = await ReadAsync(Left).ConfigureAwait(true);
            var (target, targetName) = await ReadAsync(Right).ConfigureAwait(true);
            _schemas = (source, target);
            _differences = SchemaCompare.Compare(source, target);
            foreach (var difference in _differences)
            {
                Differences.Add(new SchemaDifferenceLine(Loc.Instance["SchemaCompare.Change." + difference.Change], difference.Kind, difference.Name, string.Join("; ", difference.Details)));
            }

            Report = SchemaCompare.Report(_differences, sourceName, targetName);
            WriteScript();
            Status = _differences.Count == 0 ? Loc.Instance["SchemaCompare.Same"] : Loc.Instance.Format("SchemaCompare.Found", _differences.Count);
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException or ArgumentException || TableEditorViewModel.Recoverable(e))
        {
            Status = e.Message;
            StatusIsError = true;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void WriteScript()
    {
        if (_schemas is var (source, target))
        {
            Script = SchemaCompare.SyncScript(source, target, Sql!, _services.Drivers.Get(DataSource.DriverId).Dialect, new SyncOptions(Mode.Value, DropExtra, CopyData));
        }
    }

    [RelayCommand]
    public void CopyReport() => Copy?.Invoke(Report);

    [RelayCommand]
    public void CopyScript() => Copy?.Invoke(Script);

    [RelayCommand]
    public Task SaveReportAsync() => SaveAsync(Report, "schema-diff.txt");

    [RelayCommand]
    public Task SaveScriptAsync() => SaveAsync(Script, "schema-sync.sql");

    private async Task SaveAsync(string text, string name)
    {
        if (SaveFile is not null && await SaveFile(Loc.Instance["SchemaCompare.Save"], name).ConfigureAwait(true) is { } file)
        {
            await File.WriteAllTextAsync(file, text).ConfigureAwait(true);
            Status = Loc.Instance.Format("SchemaCompare.Saved", file);
            StatusIsError = false;
        }
    }

    /// <summary>Opens the script in a console of the target (a live schema) to run it there.</summary>
    [RelayCommand]
    public void OpenScript()
    {
        if (!Right.IsLive || Right.Source is not { } target)
        {
            Status = Loc.Instance["SchemaCompare.TargetNotLive"];
            StatusIsError = true;
            return;
        }

        OpenConsole?.Invoke(target with { Database = Right.Schema.Trim() }, Script);
    }
}
