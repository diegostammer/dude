using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.App.Services;
using Dude.Core.Connections;
using Dude.Sdk.Modeling;
using Dude.Tools.SqlServer;

namespace Dude.App.ViewModels;

/// <summary>A deployment switch of DacFx shown as a check box; changing it changes the options it belongs to.</summary>
public sealed partial class SqlOptionRow(SqlDeployOptions options, SqlOption option) : ObservableObject
{
    public string Name => option.Name;

    public bool Value
    {
        get => options.Get(option.Name);
        set
        {
            options.Set(option.Name, value);
            OnPropertyChanged();
        }
    }

    /// <summary>The rows of all switches, in name order.</summary>
    public static IReadOnlyList<SqlOptionRow> For(SqlDeployOptions options) => [.. SqlDeployOptions.Available().Select(o => new SqlOptionRow(options, o))];
}

/// <summary>A SQLCMD variable and its value, as a grid row.</summary>
public sealed partial class SqlVariableRow : ObservableObject
{
    [ObservableProperty]
    public partial string Name { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Value { get; set; } = string.Empty;
}

/// <summary>A connection of a project (a data source and a database it is usually published to or compared with).</summary>
public sealed record SqlConnectionRow(ProjectConnection Connection, string Label);

/// <summary>
/// A SQL project's properties: the target platform, the SQLCMD variables with their default values, the database
/// references (other dacpacs, other projects, the system databases of the platform) and the project's connections.
/// </summary>
public sealed partial class SqlProjectPropertiesViewModel : DudeDocument
{
    public const string KindName = "sql-project-properties";

    private readonly AppServices _services;
    private readonly Action _saved;

    public SqlProjectPropertiesViewModel(AppServices services, SqlProject project, Action saved)
        : base(KindName, $"{KindName}:{project.FilePath}", Loc.Instance.Format("SqlProj.PropertiesTitle", project.Name))
    {
        _services = services;
        _saved = saved;
        Project = project;
        Platform = project.Platform;
        foreach (var variable in project.Variables)
        {
            Variables.Add(new SqlVariableRow { Name = variable.Name, Value = variable.DefaultValue });
        }

        Sources = SqlServerTools.Sources(services);
        ConnectionSource = Sources.FirstOrDefault();
        Reload();
    }

    public override string ObjectKey => Id;

    public SqlProject Project { get; }

    public IReadOnlyList<SqlPlatform> Platforms => SqlPlatform.All;

    [ObservableProperty]
    public partial SqlPlatform Platform { get; set; }

    public ObservableCollection<SqlVariableRow> Variables { get; } = [];

    [ObservableProperty]
    public partial SqlVariableRow? SelectedVariable { get; set; }

    public ObservableCollection<SqlReference> References { get; } = [];

    [ObservableProperty]
    public partial SqlReference? SelectedReference { get; set; }

    /// <summary>The SQLCMD variable a new dacpac or project reference names its database by (empty: same database).</summary>
    [ObservableProperty]
    public partial string ReferenceVariable { get; set; } = string.Empty;

    public IReadOnlyList<string> SystemDatabases => ["master", "msdb"];

    [ObservableProperty]
    public partial string SystemDatabase { get; set; } = "master";

    public IReadOnlyList<DataSource> Sources { get; }

    [ObservableProperty]
    public partial DataSource? ConnectionSource { get; set; }

    [ObservableProperty]
    public partial string ConnectionDatabase { get; set; } = string.Empty;

    public ObservableCollection<SqlConnectionRow> Connections { get; } = [];

    [ObservableProperty]
    public partial SqlConnectionRow? SelectedConnection { get; set; }

    [ObservableProperty]
    public partial string? Status { get; private set; }

    [ObservableProperty]
    public partial bool StatusIsError { get; private set; }

    public IFileDialogs? Dialogs { get; set; }

    private void Reload()
    {
        References.Clear();
        foreach (var reference in Project.References)
        {
            References.Add(reference);
        }

        Connections.Clear();
        foreach (var connection in Project.Connections)
        {
            var name = _services.DataSources.Find(connection.DataSourceId)?.Name ?? connection.DataSourceId.ToString();
            Connections.Add(new SqlConnectionRow(connection, $"{name} / {connection.Database}"));
        }
    }

    partial void OnPlatformChanged(SqlPlatform value) => IsModified = true;

    [RelayCommand]
    public void AddVariable()
    {
        var row = new SqlVariableRow { Name = "Variable" + (Variables.Count + 1) };
        Variables.Add(row);
        SelectedVariable = row;
        IsModified = true;
    }

    [RelayCommand]
    public void RemoveVariable()
    {
        if (SelectedVariable is { } row)
        {
            Variables.Remove(row);
            IsModified = true;
        }
    }

    [RelayCommand]
    public async Task AddDacpacReferenceAsync()
    {
        if (Dialogs is not null && await Dialogs.OpenFilesAsync(Loc.Instance["SqlProj.AddDacpac"], false).ConfigureAwait(true) is [var file, ..])
        {
            AddReference(new SqlReference(SqlReferenceKind.Dacpac, Project.Relative(file)) { DatabaseVariable = Blank(ReferenceVariable) });
        }
    }

    [RelayCommand]
    public async Task AddProjectReferenceAsync()
    {
        if (Dialogs is not null && await Dialogs.OpenFilesAsync(Loc.Instance["SqlProj.AddProject"], false).ConfigureAwait(true) is [var file, ..])
        {
            AddReference(new SqlReference(SqlReferenceKind.Project, Project.Relative(file)) { DatabaseVariable = Blank(ReferenceVariable) });
        }
    }

    [RelayCommand]
    public void AddSystemReference()
    {
        if (SqlReference.ForSystemDatabase(Platform, SystemDatabase) is { } reference)
        {
            AddReference(reference);
        }
        else
        {
            Say(Loc.Instance.Format("SqlProj.NoSystemDatabase", Platform.Name), true);
        }
    }

    private void AddReference(SqlReference reference)
    {
        if (reference.DatabaseVariable is { } variable && Variables.All(v => !string.Equals(v.Name, variable, StringComparison.OrdinalIgnoreCase)))
        {
            Variables.Add(new SqlVariableRow { Name = variable, Value = variable });
        }

        Project.References.Add(reference);
        References.Add(reference);
        IsModified = true;
    }

    [RelayCommand]
    public void RemoveReference()
    {
        if (SelectedReference is { } reference)
        {
            Project.References.Remove(reference);
            References.Remove(reference);
            IsModified = true;
        }
    }

    [RelayCommand]
    public void AddConnection()
    {
        var database = ConnectionDatabase.Trim();
        if (ConnectionSource is { } source && database.Length > 0)
        {
            Project.Connections.Add(new ProjectConnection(source.Id, database));
            Reload();
            IsModified = true;
        }
    }

    [RelayCommand]
    public void RemoveConnection()
    {
        if (SelectedConnection is { } row)
        {
            Project.Connections.Remove(row.Connection);
            Reload();
            IsModified = true;
        }
    }

    [RelayCommand]
    public void Save()
    {
        Project.Platform = Platform;
        Project.Variables.Clear();
        Project.Variables.AddRange(Variables.Where(v => v.Name.Trim().Length > 0).Select(v => new SqlCmdVariable(v.Name.Trim(), v.Value)));
        Project.Save();
        IsModified = false;
        _saved();
        Say(Loc.Instance.Format("SqlProj.Saved", Project.FilePath));
    }

    private void Say(string text, bool error = false)
    {
        Status = text;
        StatusIsError = error;
    }

    private static string? Blank(string value) => value.Trim() is { Length: > 0 } trimmed ? trimmed : null;
}

/// <summary>
/// Publishing a SQL project: it is built, then deployed to a database of a SQL Server data source with the chosen
/// deployment switches and SQLCMD variable values; the script can be generated first, with the warnings about data
/// that could be lost. The settings load from and save to publish profiles (.publish.xml).
/// </summary>
public sealed partial class SqlPublishViewModel : DudeDocument
{
    public const string KindName = "sql-publish";

    private readonly AppServices _services;

    public SqlPublishViewModel(AppServices services, SqlProject project, string? profile = null)
        : base(KindName, $"{KindName}:{project.FilePath}:{profile}", Loc.Instance.Format("SqlPub.Title", project.Name))
    {
        _services = services;
        Project = project;
        Sources = SqlServerTools.Sources(services);
        var connection = project.Connections.FirstOrDefault();
        Source = Sources.FirstOrDefault(s => s.Id == connection?.DataSourceId) ?? Sources.FirstOrDefault();
        Database = connection?.Database ?? project.Name;
        foreach (var variable in project.Variables)
        {
            Variables.Add(new SqlVariableRow { Name = variable.Name, Value = variable.DefaultValue });
        }

        OptionRows = SqlOptionRow.For(Options);
        if (profile is not null)
        {
            Load(profile);
        }
    }

    public override string ObjectKey => Id;

    public SqlProject Project { get; }

    public IReadOnlyList<DataSource> Sources { get; }

    [ObservableProperty]
    public partial DataSource? Source { get; set; }

    [ObservableProperty]
    public partial string Database { get; set; }

    public SqlDeployOptions Options { get; } = new();

    public IReadOnlyList<SqlOptionRow> OptionRows { get; }

    [ObservableProperty]
    public partial string OptionFilter { get; set; } = string.Empty;

    public IEnumerable<SqlOptionRow> VisibleOptions => OptionRows.Where(o => o.Name.Contains(OptionFilter.Trim(), StringComparison.OrdinalIgnoreCase));

    partial void OnOptionFilterChanged(string value) => OnPropertyChanged(nameof(VisibleOptions));

    public ObservableCollection<SqlVariableRow> Variables { get; } = [];

    [ObservableProperty]
    public partial string Script { get; private set; } = string.Empty;

    public ObservableCollection<DeployAlert> Alerts { get; } = [];

    [ObservableProperty]
    public partial string? Status { get; private set; }

    [ObservableProperty]
    public partial bool StatusIsError { get; private set; }

    public IFileDialogs? Dialogs { get; set; }

    /// <summary>Reads a publish profile: target database, switches and variable values (the data source when it names one).</summary>
    public void Load(string path)
    {
        var profile = PublishProfile.Load(path);
        Database = profile.TargetDatabaseName.Length > 0 ? profile.TargetDatabaseName : Database;
        Source = Sources.FirstOrDefault(s => s.Id == profile.DataSourceId) ?? Source;
        Options.Flags.Clear();
        foreach (var (name, value) in profile.Options.Flags.Where(f => SqlDeployOptions.Available().Any(o => string.Equals(o.Name, f.Key, StringComparison.OrdinalIgnoreCase))))
        {
            Options.Set(name, value);
        }

        foreach (var (name, value) in profile.Options.Variables)
        {
            var row = Variables.FirstOrDefault(v => string.Equals(v.Name, name, StringComparison.OrdinalIgnoreCase));
            if (row is null)
            {
                Variables.Add(new SqlVariableRow { Name = name, Value = value });
            }
            else
            {
                row.Value = value;
            }
        }

        foreach (var row in OptionRows)
        {
            row.Value = Options.Get(row.Name);
        }

        Say(Loc.Instance.Format("SqlPub.Loaded", path));
    }

    [RelayCommand]
    public async Task LoadProfileAsync()
    {
        if (Dialogs is not null && await Dialogs.OpenFilesAsync(Loc.Instance["SqlPub.LoadProfile"], false).ConfigureAwait(true) is [var path, ..])
        {
            try
            {
                Load(path);
            }
            catch (Exception e) when (e is IOException or System.Xml.XmlException)
            {
                Say(e.Message, true);
            }
        }
    }

    [RelayCommand]
    public async Task SaveProfileAsync()
    {
        if (Dialogs is not null && await Dialogs.SaveFileAsync(Loc.Instance["SqlPub.SaveProfile"], Project.Name + PublishProfile.Extension).ConfigureAwait(true) is { } path)
        {
            var profile = new PublishProfile { TargetDatabaseName = Database.Trim(), DataSourceId = Source?.Id };
            Copy(profile.Options);
            profile.Save(path);
            Say(Loc.Instance.Format("SqlPub.SavedProfile", path));
        }
    }

    private void Copy(SqlDeployOptions into)
    {
        foreach (var (name, value) in Options.Flags)
        {
            into.Flags[name] = value;
        }

        foreach (var variable in Variables)
        {
            into.Variables[variable.Name] = variable.Value;
        }
    }

    /// <summary>Builds the project and writes the script that publishing would run, with its warnings.</summary>
    [RelayCommand]
    public Task GenerateScriptAsync() => RunAsync(async (dacpac, connection, options) =>
    {
        var preview = await DacTasks.PreviewAsync(dacpac, connection, Database.Trim(), options).ConfigureAwait(true);
        Script = preview.Script;
        Show(preview.Alerts);
        return Loc.Instance.Format("SqlPub.Scripted", preview.Operations.Count);
    });

    /// <summary>Builds the project and publishes it; when data could be lost and that is blocked, nothing changes.</summary>
    [RelayCommand]
    public Task PublishAsync() => RunAsync(async (dacpac, connection, options) =>
    {
        var preview = await DacTasks.PreviewAsync(dacpac, connection, Database.Trim(), options).ConfigureAwait(true);
        Script = preview.Script;
        Show(preview.Alerts);
        if (preview.Alerts.Any(a => a.IsDataLoss) && options.Get("BlockOnPossibleDataLoss"))
        {
            throw new InvalidOperationException(Loc.Instance["SqlPub.Blocked"]);
        }

        await DacTasks.DeployAsync(dacpac, connection, Database.Trim(), options).ConfigureAwait(true);
        return Loc.Instance.Format("SqlPub.Published", Database.Trim());
    });

    private void Show(IReadOnlyList<DeployAlert> alerts)
    {
        Alerts.Clear();
        foreach (var alert in alerts)
        {
            Alerts.Add(alert);
        }
    }

    private async Task RunAsync(Func<string, string, SqlDeployOptions, Task<string>> work)
    {
        if (Source is not { } source || Database.Trim().Length == 0)
        {
            Say(Loc.Instance["SqlTools.NoTarget"], true);
            return;
        }

        IsBusy = true;
        Say(Loc.Instance["SqlTools.Working"]);
        try
        {
            if (!await SqlServerTools.ReadyAsync(_services).ConfigureAwait(true))
            {
                Say(Loc.Instance["SqlTools.Declined"], true);
                return;
            }

            var built = await SqlProjectBuilder.BuildAsync(Project, SqlServerTools.Library!).ConfigureAwait(true);
            if (!built.Succeeded)
            {
                Say(Loc.Instance.Format("SqlProj.BuildFailed", built.Problems.Count(p => p.IsError)) + Environment.NewLine + string.Join(Environment.NewLine, built.Problems.Where(p => p.IsError)), true);
                return;
            }

            var options = new SqlDeployOptions();
            Copy(options);
            Say(await SqlServerTools.WithConnectionAsync(_services, source, null, connection => work(built.Dacpac!, connection, options)).ConfigureAwait(true));
        }
        catch (Exception e) when (SqlServerTools.Recoverable(e))
        {
            Say(e.Message, true);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void Say(string text, bool error = false)
    {
        Status = text;
        StatusIsError = error;
    }
}

/// <summary>A table file of a SQL project in DUDE's table designer; saving writes the table back as T-SQL.</summary>
public sealed partial class SqlTableDesignViewModel : DudeDocument
{
    public const string KindName = "sql-table-design";

    private readonly string _schema;

    public SqlTableDesignViewModel(string path)
        : base(KindName, $"{KindName}:{path}", Path.GetFileNameWithoutExtension(path))
    {
        FilePath = path;
        var (schema, table) = SqlTableScript.Read(File.ReadAllText(path));
        _schema = schema;
        Designer = new TableDesignViewModel(table, SqlTableScript.Instance, () => [], _ => { }, Changed);
        Script = SqlTableScript.Write(_schema, table);
    }

    public override string ObjectKey => Id;

    public string FilePath { get; }

    public TableDesignViewModel Designer { get; }

    /// <summary>The T-SQL the file will hold.</summary>
    [ObservableProperty]
    public partial string Script { get; private set; }

    private void Changed()
    {
        Script = SqlTableScript.Write(_schema, Designer.Table);
        IsModified = true;
    }

    [RelayCommand]
    public void Save()
    {
        File.WriteAllText(FilePath, SqlTableScript.Write(_schema, Designer.Table));
        IsModified = false;
    }

    /// <summary>The table being designed.</summary>
    public ModelTable Table => Designer.Table;
}
