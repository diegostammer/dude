using System.Collections.ObjectModel;
using System.Xml.Linq;
using Avalonia.Collections;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.App.Services;
using Dude.Core.Connections;
using Dude.Tools.SqlServer;

namespace Dude.App.ViewModels;

/// <summary>A difference of a SQL Server comparison as a grid row, with the check box that includes it in the update.</summary>
public sealed partial class SqlDifferenceRow(SqlSchemaComparison comparison, SqlDifference difference) : ObservableObject
{
    public SqlDifference Difference { get; } = difference;

    public string Action => Loc.Instance["SqlCmp.Action." + Difference.Change];

    public string Type => Difference.Type;

    public string Schema => Difference.Schema.Length > 0 ? Difference.Schema : Loc.Instance["SqlCmp.NoSchema"];

    public string Name => Difference.Name;

    /// <summary>The accessible name of the row's check box.</summary>
    public string IncludeName => Loc.Instance.Format("SqlCmp.IncludeOne", Difference.Name);

    public bool Included
    {
        get => Difference.Included;
        set
        {
            comparison.Include(Difference, value);
            OnPropertyChanged();
        }
    }
}

/// <summary>An object type a SQL Server comparison can leave out.</summary>
public sealed partial class SqlObjectTypeRow(SqlDeployOptions options, string name) : ObservableObject
{
    public string Name => name;

    public bool Excluded
    {
        get => options.ExcludedTypes.Contains(name);
        set
        {
            if (value)
            {
                options.ExcludedTypes.Add(name);
            }
            else
            {
                options.ExcludedTypes.Remove(name);
            }

            OnPropertyChanged();
        }
    }
}

/// <summary>
/// The SQL Server side of the schema comparison: databases, .dacpac files and SQL projects compared by DacFx, the
/// differences grouped by action, schema or type and included or left out one by one, DacFx's comparison options and
/// object types, the update script with its data-loss warnings, the update applied to the target (a database or a
/// project's files), and the comparison saved to and opened from .scmp files.
/// </summary>
public sealed partial class SchemaCompareViewModel
{
    private SqlSchemaComparison? _comparison;
    private bool _stale;

    /// <summary>
    /// The endpoints the comparison's databases are reached through: DacFx connects again to script and to apply, so
    /// their tunnels (SSH, proxy, HTTP) stay open until the next comparison or until the tab closes.
    /// </summary>
    private List<ClientEndpoint> _endpoints = [];

    /// <summary>A comparison of SQL Server schemas (DacFx), not of DUDE models.</summary>
    public bool IsSqlServer { get; }

    public bool IsModelCompare => !IsSqlServer;

    /// <summary>A SQL Server comparison, optionally of a project (the source) or read from a .scmp file.</summary>
    public static SchemaCompareViewModel ForSqlServer(AppServices services, SqlProject? project = null, string? scmp = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        var source = SqlServerTools.Sources(services).FirstOrDefault() ?? new DataSource { Name = "SQL Server", DriverId = SqlServerTools.DriverId };
        var compare = new SchemaCompareViewModel(services, source, project?.Name ?? string.Empty);
        compare.Fill();
        compare.Grouping = compare.Groupings[1];

        // A result belongs to the sides it was compared on: once a side changes, it must be compared again.
        compare.Left.PropertyChanged += (_, _) => compare._stale = true;
        compare.Right.PropertyChanged += (_, _) => compare._stale = true;
        if (project is not null)
        {
            compare.Left.Kind = compare.Left.Kinds.First(k => k.Value == SchemaSideKind.Project);
            compare.Left.File = project.FilePath;
            if (project.Connections.FirstOrDefault() is { } connection)
            {
                compare.Right.Source = compare.Right.Sources.FirstOrDefault(s => s.Id == connection.DataSourceId) ?? compare.Right.Source;
                compare.Right.Schema = connection.Database;
            }
        }

        if (scmp is not null)
        {
            compare.OpenComparison(scmp);
        }

        return compare;
    }

    public SqlDeployOptions DacOptions { get; private set; } = NewOptions();

    private static SqlDeployOptions NewOptions()
    {
        var options = new SqlDeployOptions();
        options.ExcludedTypes.UnionWith(SqlSchemaComparison.ServerLevelTypes);
        return options;
    }

    [ObservableProperty]
    public partial IReadOnlyList<SqlOptionRow> OptionRows { get; private set; } = [];

    [ObservableProperty]
    public partial IReadOnlyList<SqlObjectTypeRow> TypeRows { get; private set; } = [];

    public ObservableCollection<SqlDifferenceRow> SqlDifferences { get; } = [];

    /// <summary>The differences as the grid shows them, grouped as chosen.</summary>
    public DataGridCollectionView SqlDifferenceView => _view ??= new DataGridCollectionView(SqlDifferences);

    private DataGridCollectionView? _view;

    public IReadOnlyList<Choice<string>> Groupings { get; } =
    [
        new(string.Empty, Loc.Instance["SqlCmp.GroupNone"]), new(nameof(SqlDifferenceRow.Action), Loc.Instance["SqlCmp.ActionHeader"]),
        new(nameof(SqlDifferenceRow.Schema), Loc.Instance["Design.Template.schema"]), new(nameof(SqlDifferenceRow.Type), Loc.Instance["SchemaCompare.Kind"]),
    ];

    [ObservableProperty]
    public partial Choice<string>? Grouping { get; set; }

    partial void OnGroupingChanged(Choice<string>? value)
    {
        SqlDifferenceView.GroupDescriptions.Clear();
        if (value is { Value.Length: > 0 } chosen)
        {
            SqlDifferenceView.GroupDescriptions.Add(new DataGridPathGroupDescription(chosen.Value));
        }
    }

    [ObservableProperty]
    public partial SqlDifferenceRow? SelectedSqlDifference { get; set; }

    /// <summary>The selected difference's definition on each side.</summary>
    public string SourceDefinition => SelectedSqlDifference?.Difference.SourceScript ?? string.Empty;

    public string TargetDefinition => SelectedSqlDifference?.Difference.TargetScript ?? string.Empty;

    partial void OnSelectedSqlDifferenceChanged(SqlDifferenceRow? value)
    {
        OnPropertyChanged(nameof(SourceDefinition));
        OnPropertyChanged(nameof(TargetDefinition));
    }

    /// <summary>Asks before applying an update that could lose data (set by the window).</summary>
    public Func<string, string, Task<bool>>? Confirm { get; set; }

    /// <summary>Chooses a file to read (title); null when cancelled.</summary>
    public Func<string, Task<string?>>? OpenFile { get; set; }

    private void Fill()
    {
        OptionRows = SqlOptionRow.For(DacOptions);
        TypeRows = [.. SqlDeployOptions.ObjectTypes().Select(t => new SqlObjectTypeRow(DacOptions, t))];
    }

    private async Task<SqlEndpoint> EndpointAsync(SchemaSide side, List<ClientEndpoint> opened)
    {
        switch (side.Kind.Value)
        {
            case SchemaSideKind.Dacpac:
                return new SqlEndpoint(SqlEndpointKind.Dacpac, Required(side.File));
            case SchemaSideKind.Project:
                return new SqlEndpoint(SqlEndpointKind.Project, Required(side.File));
            default:
                var source = side.Source ?? throw new InvalidOperationException(Loc.Instance["SchemaCompare.NoSource"]);
                var database = Required(side.Schema);
                var (endpoint, connection) = await SqlServerTools.OpenAsync(_services, source, database).ConfigureAwait(true);
                opened.Add(endpoint);
                return new SqlEndpoint(SqlEndpointKind.Database, connection);
        }
    }

    private static string Required(string value) => value.Trim() is { Length: > 0 } trimmed ? trimmed : throw new InvalidOperationException(Loc.Instance["SqlCmp.Incomplete"]);

    /// <summary>Compares with DacFx; differences that were left out stay left out.</summary>
    private Task CompareSqlServerAsync() => RunSqlAsync(async () =>
    {
        var opened = new List<ClientEndpoint>();
        var compared = CompareAsync(opened);
        await Task.WhenAny(compared).ConfigureAwait(true);
        if (!compared.IsCompletedSuccessfully)
        {
            // A side that could not be reached or compared: what was opened for the comparison closes.
            await CloseAsync(opened).ConfigureAwait(true);
        }

        var comparison = await compared.ConfigureAwait(true);

        // The new comparison's endpoints replace the last one's.
        (var earlier, _endpoints) = (_endpoints, opened);
        await CloseAsync(earlier).ConfigureAwait(true);
        _stale = false;
        ShowDifferences();
        if (comparison.Errors.Count > 0)
        {
            throw new InvalidOperationException(string.Join(Environment.NewLine, comparison.Errors));
        }

        return comparison.Differences.Count == 0 ? Loc.Instance["SchemaCompare.Same"] : Loc.Instance.Format("SchemaCompare.Found", comparison.Differences.Count);
    });

    /// <summary>Opens both sides (into <paramref name="opened"/>) and compares them.</summary>
    private async Task<SqlSchemaComparison> CompareAsync(List<ClientEndpoint> opened)
    {
        var source = await EndpointAsync(Left, opened).ConfigureAwait(true);
        var target = await EndpointAsync(Right, opened).ConfigureAwait(true);
        if (_comparison is null)
        {
            _comparison = new SqlSchemaComparison(source, target);
        }
        else
        {
            _comparison.Source = source;
            _comparison.Target = target;
        }

        _comparison.Options = DacOptions;
        await _comparison.CompareAsync().ConfigureAwait(true);
        return _comparison;
    }

    private void ShowDifferences()
    {
        SqlDifferences.Clear();
        foreach (var difference in _comparison!.Differences)
        {
            SqlDifferences.Add(new SqlDifferenceRow(_comparison, difference));
        }

        Report = string.Join(Environment.NewLine, _comparison.Differences.Select(d => $"{Loc.Instance["SqlCmp.Action." + d.Change]} {d.Type} {d.Name}")
            .Concat(_comparison.Warnings.Select(w => "! " + w)));
    }

    /// <summary>Writes the script that updates the target with the included differences.</summary>
    [RelayCommand]
    public Task GenerateSqlScriptAsync() => RunSqlAsync(async () =>
    {
        var script = await Compared().ScriptAsync(Right.Schema.Trim() is { Length: > 0 } database ? database : Path.GetFileNameWithoutExtension(Right.File)).ConfigureAwait(true);
        Script = script.Script;
        var losses = script.Alerts.Where(a => a.IsDataLoss).Select(a => a.Text).ToList();
        return losses.Count == 0 ? Loc.Instance["SqlCmp.Scripted"] : Loc.Instance["SqlCmp.DataLoss"] + Environment.NewLine + string.Join(Environment.NewLine, losses);
    });

    /// <summary>Applies the included differences to the target (a database, or a project's files), asking first when rows could be lost.</summary>
    [RelayCommand]
    public Task ApplyAsync() => RunSqlAsync(async () =>
    {
        var comparison = Compared();
        var accepted = false;
        if (Right.Kind.Value == SchemaSideKind.Live)
        {
            var script = await comparison.ScriptAsync(Right.Schema.Trim()).ConfigureAwait(true);
            if (script.Alerts.Where(a => a.IsDataLoss).Select(a => a.Text).ToList() is var losses && losses.Count > 0)
            {
                if (!(Confirm is { } ask && await ask(Loc.Instance["SqlCmp.Apply"], Loc.Instance["SqlCmp.DataLoss"] + Environment.NewLine + string.Join(Environment.NewLine, losses)).ConfigureAwait(true)))
                {
                    return Loc.Instance["SqlCmp.NotApplied"];
                }

                accepted = true;
            }
        }

        // The user accepted the loss, so DacFx must not stop at it: the options are fixed when comparing, so it compares
        // again without the block (exclusions stay); the option is put back afterwards.
        var block = comparison.Options.Get(BlockOnDataLoss);
        IReadOnlyList<string> errors;
        try
        {
            if (accepted)
            {
                comparison.Options.Set(BlockOnDataLoss, false);
                await comparison.CompareAsync().ConfigureAwait(true);
            }

            errors = await comparison.ApplyAsync().ConfigureAwait(true);
        }
        finally
        {
            comparison.Options.Set(BlockOnDataLoss, block);
        }

        if (errors.Count > 0)
        {
            throw new InvalidOperationException(string.Join(Environment.NewLine, errors));
        }

        ProjectChanged?.Invoke(Right.File);
        return Loc.Instance["SqlCmp.Applied"];
    });

    private const string BlockOnDataLoss = "BlockOnPossibleDataLoss";

    /// <summary>Raised with the project file after an update changed a project's files.</summary>
    public Action<string>? ProjectChanged { get; set; }

    private SqlSchemaComparison Compared() => !_stale && _comparison is { Differences.Count: > 0 } comparison ? comparison : throw new InvalidOperationException(Loc.Instance["SqlCmp.CompareFirst"]);

    [RelayCommand]
    public async Task SaveComparisonAsync()
    {
        if (SaveFile is not null && await SaveFile(Loc.Instance["SqlCmp.Save"], "comparison" + SqlSchemaComparison.Extension).ConfigureAwait(true) is { } file)
        {
            await RunSqlAsync(async () =>
            {
                // A comparison not run yet opens its sides to save them, and closes them again.
                var opened = new List<ClientEndpoint>();
                var saved = SaveAsync(file, opened);
                await Task.WhenAny(saved).ConfigureAwait(true);
                await CloseAsync(opened).ConfigureAwait(true);
                return await saved.ConfigureAwait(true);
            }).ConfigureAwait(true);
        }
    }

    [RelayCommand]
    public async Task OpenComparisonFileAsync()
    {
        if (OpenFile is not null && await OpenFile(Loc.Instance["SqlCmp.Open"]).ConfigureAwait(true) is { } file)
        {
            OpenComparison(file);
        }
    }

    /// <summary>
    /// Reads a .scmp file: its sides, options and exclusions. A database side gets the data source DUDE saved it with
    /// (from the file beside it), or else the data source on the server the file names; a data source that no longer
    /// exists is reported and left for the user to choose.
    /// </summary>
    public void OpenComparison(string path)
    {
        try
        {
            _comparison = SqlSchemaComparison.Load(path);
            var saved = File.Exists(SourcesFileOf(path)) ? XDocument.Load(SourcesFileOf(path)).Descendants("Connection").ToList() : [];
            DacOptions = _comparison.Options;
            Fill();
            var missing = new List<string>();
            Read(Left, _comparison.Source, saved.FirstOrDefault(c => (string?)c.Attribute("Side") == "Source"), missing);
            Read(Right, _comparison.Target, saved.FirstOrDefault(c => (string?)c.Attribute("Side") == "Target"), missing);
            SqlDifferences.Clear();
            (Status, StatusIsError) = missing.Count > 0 ? (string.Join(Environment.NewLine, missing), true) : (Loc.Instance.Format("SqlCmp.Opened", path), false);
        }
        catch (Exception e) when (SqlServerTools.Recoverable(e))
        {
            Status = e.Message;
            StatusIsError = true;
        }
    }

    private async Task<string> SaveAsync(string file, List<ClientEndpoint> opened)
    {
        var comparison = _comparison ?? new SqlSchemaComparison(await EndpointAsync(Left, opened).ConfigureAwait(true), await EndpointAsync(Right, opened).ConfigureAwait(true));
        comparison.Options = DacOptions;
        comparison.Save(file);
        SaveSources(file);
        return Loc.Instance.Format("SchemaCompare.Saved", file);
    }

    /// <summary>
    /// Where DUDE keeps the data sources of a comparison's database sides: beside the .scmp file (as a project keeps its
    /// connections in its .user file), so DacFx and other tools read the .scmp file as ever. The file's connection
    /// strings may name a tunnel's local port; the data source reconnects through its tunnels.
    /// </summary>
    internal static string SourcesFileOf(string path) => path + ".user";

    private void SaveSources(string file)
    {
        var sides = new[] { ("Source", Left), ("Target", Right) }
            .Where(s => s.Item2.IsLive && s.Item2.Source is not null)
            .Select(s => new XElement("Connection", new XAttribute("Side", s.Item1), new XAttribute("DataSource", s.Item2.Source!.Id),
                new XAttribute("Name", s.Item2.Source.Name), new XAttribute("Database", s.Item2.Schema.Trim())))
            .ToList();
        if (sides.Count > 0)
        {
            new XDocument(new XElement("SchemaComparison", new XElement("DudeConnections", sides))).Save(SourcesFileOf(file));
        }
        else
        {
            // A file saved again without data sources does not keep the ones of an earlier save.
            File.Delete(SourcesFileOf(file));
        }
    }

    /// <summary>Closes the endpoints of the comparison (when the tab closes): their tunnels close with them.</summary>
    public async ValueTask CloseEndpointsAsync()
    {
        (var open, _endpoints) = (_endpoints, []);
        await CloseAsync(open).ConfigureAwait(true);
    }

    private static async Task CloseAsync(List<ClientEndpoint> endpoints)
    {
        foreach (var endpoint in endpoints)
        {
            await endpoint.DisposeAsync().ConfigureAwait(true);
        }
    }

    private static void Read(SchemaSide side, SqlEndpoint endpoint, XElement? saved, List<string> missing)
    {
        side.Kind = side.Kinds.First(k => k.Value == endpoint.Kind switch
        {
            SqlEndpointKind.Dacpac => SchemaSideKind.Dacpac,
            SqlEndpointKind.Project => SchemaSideKind.Project,
            _ => SchemaSideKind.Live,
        });
        if (endpoint.Kind == SqlEndpointKind.Database && saved is not null)
        {
            var id = (Guid)saved.Attribute("DataSource")!;
            side.Source = side.Sources.FirstOrDefault(s => s.Id == id);
            side.Schema = (string)saved.Attribute("Database")!;
            if (side.Source is null)
            {
                missing.Add(Loc.Instance.Format("SqlCmp.MissingSource", side.Label, (string?)saved.Attribute("Name")));
            }
        }
        else if (endpoint.Kind == SqlEndpointKind.Database)
        {
            var server = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(endpoint.Location).DataSource;
            side.Source = side.Sources.FirstOrDefault(s => string.Equals(server, SqlServerTools.ServerOf(s.Host, s.Port), StringComparison.OrdinalIgnoreCase)) ?? side.Source;
            side.Schema = endpoint.Database!;
        }
        else
        {
            side.File = endpoint.Location;
        }
    }

    private async Task RunSqlAsync(Func<Task<string>> work)
    {
        IsBusy = true;
        Status = Loc.Instance["SchemaCompare.Running"];
        StatusIsError = false;
        try
        {
            if (!await SqlServerTools.ReadyAsync(_services).ConfigureAwait(true))
            {
                Status = Loc.Instance["SqlTools.Declined"];
                StatusIsError = true;
                return;
            }

            Status = await work().ConfigureAwait(true);
        }
        catch (Exception e) when (SqlServerTools.Recoverable(e))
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
