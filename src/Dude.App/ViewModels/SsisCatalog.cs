using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.App.Services;
using Dude.Core.Connections;
using Dude.Tools.SqlServer;

namespace Dude.App.ViewModels;

/// <summary>What a node of the catalog's tree is.</summary>
public enum SsisNodeKind
{
    Folder,
    Projects,
    Project,
    Package,
    Environments,
    Environment,
}

/// <summary>A node of the Integration Services catalog's tree: a folder, its projects and packages, its environments.</summary>
public sealed class SsisNode(SsisNodeKind kind, string label, string folder)
{
    public SsisNodeKind Kind { get; } = kind;

    public string Label { get; } = label;

    public string Folder { get; } = folder;

    public SsisProject? Project { get; init; }

    public SsisCatalogPackage? Package { get; init; }

    public SsisEnvironment? Environment { get; init; }

    public ObservableCollection<SsisNode> Children { get; } = [];

    public override string ToString() => Label;
}

/// <summary>An execution as the report lists it, with its status in words.</summary>
public sealed record SsisExecutionRow(SsisExecution Execution)
{
    public long Id => Execution.Id;

    public string Package => $"{Execution.Folder}\\{Execution.Project}\\{Execution.Package}";

    public string Status => Loc.Instance["Ssis.Status." + Execution.Status.ToString(CultureInfo.InvariantCulture)];

    public string Start => Execution.Start?.ToLocalTime().ToString("g", CultureInfo.CurrentCulture) ?? string.Empty;

    public string End => Execution.End?.ToLocalTime().ToString("g", CultureInfo.CurrentCulture) ?? string.Empty;

    public string ExecutedAs => Execution.ExecutedAs;
}

/// <summary>
/// The Integration Services catalog (SSISDB) of a SQL Server data source, as the explorer's "Integration Services"
/// node opens it: folders made and deleted, projects deployed from .ispac files, packages run (with an environment,
/// 32-bit, a logging level) and stopped, environments and their variables, references, parameter values, the
/// executions report with each one's messages, and the catalog's properties. Everything goes through the catalog.*
/// stored procedures, shown before they run.
/// </summary>
public sealed partial class SsisCatalogViewModel : SqlServerToolDocument
{
    public const string KindName = "ssis-catalog";

    private List<SsisProject> _projects = [];
    private List<SsisCatalogPackage> _packages = [];
    private bool _loading;

    public SsisCatalogViewModel(AppServices services, DataSource source, string? id = null)
        : base(services, source, KindName, id ?? $"{KindName}:{source.Id:N}", "Ssis.Title")
    {
    }

    public override string? TabIcon => "Package";

    /// <summary>The server has the catalog (SSISDB).</summary>
    [ObservableProperty]
    public partial bool HasCatalog { get; private set; }

    public ObservableCollection<SsisNode> Nodes { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFolder), nameof(IsProject), nameof(IsPackage), nameof(IsEnvironment), nameof(HasParameters), nameof(CanDelete), nameof(FolderName))]
    public partial SsisNode? Selected { get; set; }

    public bool IsFolder => Selected?.Kind == SsisNodeKind.Folder;

    public bool IsProject => Selected?.Kind == SsisNodeKind.Project;

    public bool IsPackage => Selected?.Kind == SsisNodeKind.Package;

    public bool IsEnvironment => Selected?.Kind == SsisNodeKind.Environment;

    public bool HasParameters => IsProject || IsPackage;

    public bool CanDelete => Selected?.Kind is SsisNodeKind.Folder or SsisNodeKind.Project or SsisNodeKind.Environment;

    /// <summary>The folder of the node chosen (where new projects and environments go).</summary>
    public string? FolderName => Selected?.Folder;

    public ObservableCollection<SsisEnvironment> Environments { get; } = [];

    // ---- parameters -------------------------------------------------------------------------------------------------

    public ObservableCollection<SsisParameter> Parameters { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasParameter))]
    public partial SsisParameter? Parameter { get; set; }

    public bool HasParameter => Parameter is not null;

    [ObservableProperty]
    public partial string ParameterValue { get; set; } = string.Empty;

    /// <summary>The variables of the environments the project references, for a parameter to read.</summary>
    public ObservableCollection<string> ReferencedVariables { get; } = [];

    [ObservableProperty]
    public partial string? ParameterVariable { get; set; }

    partial void OnParameterChanged(SsisParameter? value)
    {
        ParameterValue = value is { ValueType: "V" } ? value.Default ?? value.DesignDefault ?? string.Empty : string.Empty;
        ParameterVariable = value is { ValueType: "R" } ? value.Variable : null;
    }

    // ---- references -------------------------------------------------------------------------------------------------

    public ObservableCollection<SsisReference> References { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasReference))]
    public partial SsisReference? Reference { get; set; }

    public bool HasReference => Reference is not null;

    [ObservableProperty]
    public partial SsisEnvironment? ReferenceEnvironment { get; set; }

    // ---- execution --------------------------------------------------------------------------------------------------

    /// <summary>"No environment" first, then the project's references.</summary>
    public ObservableCollection<string> ExecuteReferences { get; } = [];

    [ObservableProperty]
    public partial int ExecuteReference { get; set; }

    [ObservableProperty]
    public partial bool Use32Bit { get; set; }

    public static IReadOnlyList<Choice<int>> LoggingLevels { get; } =
        [.. SsisCatalog.LoggingLevels.Select(l => new Choice<int>(l, Loc.Instance["Ssis.Logging." + l.ToString(CultureInfo.InvariantCulture)]))];

    [ObservableProperty]
    public partial int LoggingLevel { get; set; } = 1;

    /// <summary>Waits for the package to finish (SYNCHRONIZED) instead of returning once it started.</summary>
    [ObservableProperty]
    public partial bool Synchronized { get; set; }

    // ---- environment variables --------------------------------------------------------------------------------------

    public ObservableCollection<SsisVariable> Variables { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasVariable))]
    public partial SsisVariable? Variable { get; set; }

    public bool HasVariable => Variable is not null;

    public static IReadOnlyList<string> Types { get; } = [.. SsisCatalog.Types.Keys];

    [ObservableProperty]
    public partial string VariableName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string VariableType { get; set; } = "String";

    [ObservableProperty]
    public partial string VariableValue { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool VariableSensitive { get; set; }

    [ObservableProperty]
    public partial string VariableDescription { get; set; } = string.Empty;

    // ---- reports and properties -------------------------------------------------------------------------------------

    public ObservableCollection<SsisExecutionRow> Executions { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanStop))]
    public partial SsisExecutionRow? Execution { get; set; }

    public bool CanStop => Execution?.Execution.IsActive == true;

    [ObservableProperty]
    public partial TextTable Messages { get; private set; } = TextTable.Empty;

    [ObservableProperty]
    public partial TextTable Properties { get; private set; } = TextTable.Empty;

    [ObservableProperty]
    public partial string PropertyName { get; set; } = "RETENTION_WINDOW";

    [ObservableProperty]
    public partial string PropertyValue { get; set; } = string.Empty;

    partial void OnSelectedChanged(SsisNode? value)
    {
        if (!_loading)
        {
            _ = TryAsync(LoadSelectedAsync);
        }
    }

    partial void OnExecutionChanged(SsisExecutionRow? value)
    {
        if (!_loading)
        {
            _ = TryAsync(LoadMessagesAsync);
        }
    }

    private async Task LoadMessagesAsync() =>
        Messages = Execution is { } execution ? ReportsViewModel.Localized(await TableAsync(SsisCatalog.MessagesQuery(execution.Id)).ConfigureAwait(true)) : TextTable.Empty;

    protected override async Task LoadAsync()
    {
        HasCatalog = Convert.ToInt32((await QueryAsync(SsisCatalog.PresentQuery).ConfigureAwait(true))[0][0], CultureInfo.InvariantCulture) == 1;
        if (!HasCatalog)
        {
            Nodes.Clear();
            Status = Loc.Instance["Ssis.NoCatalog"];
            return;
        }

        var folders = (await QueryAsync(SsisCatalog.FoldersQuery).ConfigureAwait(true)).Select(SsisCatalog.Folder).ToList();
        _projects = [.. (await QueryAsync(SsisCatalog.ProjectsQuery).ConfigureAwait(true)).Select(SsisCatalog.Project)];
        _packages = [.. (await QueryAsync(SsisCatalog.PackagesQuery).ConfigureAwait(true)).Select(SsisCatalog.Package)];
        var environments = (await QueryAsync(SsisCatalog.EnvironmentsQuery).ConfigureAwait(true)).Select(SsisCatalog.Environment).ToList();
        SqlAgentViewModel.Sync(Environments, environments);
        var selected = Selected is { } node ? (node.Kind, node.Label, node.Folder) : default((SsisNodeKind, string, string)?);
        _loading = true;
        try
        {
            Build(folders, environments);
            Selected = selected is { } wanted ? All().FirstOrDefault(n => (n.Kind, n.Label, n.Folder) == wanted) : null;
        }
        finally
        {
            _loading = false;
        }

        await LoadSelectedAsync().ConfigureAwait(true);
        await LoadReportsAsync().ConfigureAwait(true);
        Status = Loc.Instance.Format("Ssis.Loaded", folders.Count, _projects.Count, _packages.Count);
    }

    private void Build(List<SsisFolder> folders, List<SsisEnvironment> environments)
    {
        Nodes.Clear();
        foreach (var folder in folders)
        {
            var item = new SsisNode(SsisNodeKind.Folder, folder.Name, folder.Name);
            var projects = new SsisNode(SsisNodeKind.Projects, Loc.Instance["Cloud.Projects"], folder.Name);
            foreach (var project in _projects.Where(p => p.Folder == folder.Name))
            {
                var projectNode = new SsisNode(SsisNodeKind.Project, project.Name, folder.Name) { Project = project };
                foreach (var package in _packages.Where(k => k.Folder == folder.Name && k.Project == project.Name))
                {
                    projectNode.Children.Add(new SsisNode(SsisNodeKind.Package, package.Name, folder.Name) { Project = project, Package = package });
                }

                projects.Children.Add(projectNode);
            }

            var envs = new SsisNode(SsisNodeKind.Environments, Loc.Instance["Ssis.Environments"], folder.Name);
            foreach (var environment in environments.Where(e => e.Folder == folder.Name))
            {
                envs.Children.Add(new SsisNode(SsisNodeKind.Environment, environment.Name, folder.Name) { Environment = environment });
            }

            item.Children.Add(projects);
            item.Children.Add(envs);
            Nodes.Add(item);
        }
    }

    /// <summary>Every node of the tree, depth first.</summary>
    public IEnumerable<SsisNode> All()
    {
        IEnumerable<SsisNode> Walk(IEnumerable<SsisNode> nodes) => nodes.SelectMany(n => new[] { n }.Concat(Walk(n.Children)));
        return Walk(Nodes);
    }

    private async Task LoadSelectedAsync()
    {
        Parameters.Clear();
        References.Clear();
        Variables.Clear();
        ReferencedVariables.Clear();
        ExecuteReferences.Clear();
        if (Selected?.Project is { } project)
        {
            foreach (var parameter in (await QueryAsync(SsisCatalog.ParametersQuery(project.Id, Selected.Package?.Name)).ConfigureAwait(true)).Select(SsisCatalog.Parameter))
            {
                Parameters.Add(parameter);
            }

            ExecuteReferences.Add(Loc.Instance["Ssis.NoEnvironment"]);
            foreach (var reference in (await QueryAsync(SsisCatalog.ReferencesQuery(project.Id)).ConfigureAwait(true)).Select(SsisCatalog.Reference))
            {
                References.Add(reference);
                ExecuteReferences.Add(reference.ToString());
                var environment = Environments.FirstOrDefault(e => e.Name == reference.Environment && e.Folder == (reference.Type == "R" ? project.Folder : reference.EnvironmentFolder));
                if (environment is not null)
                {
                    foreach (var variable in (await QueryAsync(SsisCatalog.VariablesQuery(environment.Id)).ConfigureAwait(true)).Select(SsisCatalog.Variable))
                    {
                        if (!ReferencedVariables.Contains(variable.Name))
                        {
                            ReferencedVariables.Add(variable.Name);
                        }
                    }
                }
            }

            ExecuteReference = 0;
        }
        else if (Selected?.Environment is { } environment)
        {
            foreach (var variable in (await QueryAsync(SsisCatalog.VariablesQuery(environment.Id)).ConfigureAwait(true)).Select(SsisCatalog.Variable))
            {
                Variables.Add(variable);
            }
        }
    }

    private async Task LoadReportsAsync()
    {
        var execution = Execution?.Id;
        var rows = (await QueryAsync(SsisCatalog.ExecutionsQuery).ConfigureAwait(true)).Select(r => new SsisExecutionRow(SsisCatalog.Execution(r))).ToList();
        _loading = true;
        try
        {
            Executions.Clear();
            foreach (var row in rows)
            {
                Executions.Add(row);
            }

            Execution = Executions.FirstOrDefault(e => e.Id == execution);
        }
        finally
        {
            _loading = false;
        }

        await LoadMessagesAsync().ConfigureAwait(true);
        Properties = await TableAsync(SsisCatalog.PropertiesQuery).ConfigureAwait(true);
    }

    /// <summary>Runs catalog statements after showing them, then reloads the tree and the reports.</summary>
    private Task<bool> Run(string titleKey, params string[] statements) => RunAsync(statements, titleKey);

    [RelayCommand]
    public async Task CreateFolder()
    {
        if (AskText is not null && await AskText(Loc.Instance["Ssis.CreateFolder"], "Projects").ConfigureAwait(true) is { Length: > 0 } name)
        {
            await Run("Ssis.CreateFolder", SsisCatalog.CreateFolder(name.Trim())).ConfigureAwait(true);
        }
    }

    /// <summary>Changes the description of the chosen folder.</summary>
    [RelayCommand]
    public async Task DescribeFolder()
    {
        if (Selected is { Kind: SsisNodeKind.Folder } folder && AskText is not null
            && await AskText(Loc.Instance["Ssis.Describe"], string.Empty).ConfigureAwait(true) is { } description)
        {
            await Run("Ssis.Describe", SsisCatalog.FolderDescription(folder.Folder, description)).ConfigureAwait(true);
        }
    }

    /// <summary>Deploys .ispac files the user picks into the chosen folder (named after the file unless renamed).</summary>
    [RelayCommand]
    public async Task Deploy()
    {
        if (FolderName is not { } folder || PickFiles is null || await PickFiles(Loc.Instance["Ssis.Deploy"], false).ConfigureAwait(true) is not [var file, ..])
        {
            return;
        }

        if (AskText is null || await AskText(Loc.Instance["Ssis.ProjectName"], Path.GetFileNameWithoutExtension(file)).ConfigureAwait(true) is not { Length: > 0 } name)
        {
            return;
        }

        var bytes = await File.ReadAllBytesAsync(file).ConfigureAwait(true);
        var shown = SsisCatalog.Deploy(folder, name.Trim(), $"<{Path.GetFileName(file)}: {bytes.Length.ToString("N0", CultureInfo.CurrentCulture)} bytes>");
        if (Confirm is { } confirm && !await confirm(Loc.Instance["Ssis.Deploy"], Loc.Instance.Format("Explorer.RunConfirm", shown)).ConfigureAwait(true))
        {
            return;
        }

        if (await TryAsync(() => QueryAsync(SsisCatalog.Deploy(folder, name.Trim(), SsisCatalog.Hex(bytes)))).ConfigureAwait(true))
        {
            await RefreshAsync().ConfigureAwait(true);
            Status = Loc.Instance.Format("Ssis.Deployed", name.Trim(), folder);
        }
    }

    [RelayCommand]
    public async Task CreateEnvironment()
    {
        if (FolderName is { } folder && AskText is not null && await AskText(Loc.Instance["Ssis.CreateEnvironment"], "Production").ConfigureAwait(true) is { Length: > 0 } name)
        {
            await Run("Ssis.CreateEnvironment", SsisCatalog.CreateEnvironment(folder, name.Trim(), string.Empty)).ConfigureAwait(true);
        }
    }

    /// <summary>Deletes the chosen folder, project or environment.</summary>
    [RelayCommand]
    public Task Delete() => Selected switch
    {
        { Kind: SsisNodeKind.Folder } folder => Run("Ssis.Delete", SsisCatalog.DeleteFolder(folder.Folder)),
        { Kind: SsisNodeKind.Project } project => Run("Ssis.Delete", SsisCatalog.DeleteProject(project.Folder, project.Label)),
        { Kind: SsisNodeKind.Environment } environment => Run("Ssis.Delete", SsisCatalog.DeleteEnvironment(environment.Folder, environment.Label)),
        _ => Task.CompletedTask,
    };

    [RelayCommand]
    public Task SetParameter() => Selected?.Project is { } project && Parameter is { } parameter
        ? Run("Ssis.SetParameter", SsisCatalog.SetParameter(project.Folder, project.Name, parameter, ParameterValue, null))
        : Task.CompletedTask;

    /// <summary>Makes the parameter read the environment variable chosen.</summary>
    [RelayCommand]
    public Task UseVariable() => Selected?.Project is { } project && Parameter is { } parameter && ParameterVariable is { Length: > 0 } variable
        ? Run("Ssis.SetParameter", SsisCatalog.SetParameter(project.Folder, project.Name, parameter, null, variable))
        : Task.CompletedTask;

    [RelayCommand]
    public Task ClearParameter() => Selected?.Project is { } project && Parameter is { } parameter
        ? Run("Ssis.ClearParameter", SsisCatalog.ClearParameter(project.Folder, project.Name, parameter))
        : Task.CompletedTask;

    [RelayCommand]
    public Task AddReference() => Selected is { Kind: SsisNodeKind.Project, Project: { } project } && ReferenceEnvironment is { } environment
        ? Run("Ssis.AddReference", SsisCatalog.CreateReference(project.Folder, project.Name, environment))
        : Task.CompletedTask;

    [RelayCommand]
    public Task RemoveReference() => Reference is { } reference ? Run("Ssis.RemoveReference", SsisCatalog.DeleteReference(reference.Id)) : Task.CompletedTask;

    [RelayCommand]
    public Task AddVariable()
    {
        if (Selected?.Environment is not { } environment || VariableName.Trim().Length == 0)
        {
            Status = Loc.Instance["Ms.Incomplete"];
            StatusIsError = true;
            return Task.CompletedTask;
        }

        var variable = new SsisVariable(0, VariableName.Trim(), VariableType, VariableSensitive, VariableValue, VariableDescription.Trim());
        return Run("Ssis.AddVariable", SsisCatalog.CreateVariable(environment.Folder, environment.Name, variable, VariableValue));
    }

    [RelayCommand]
    public Task DeleteVariable() => Selected?.Environment is { } environment && Variable is { } variable
        ? Run("Ssis.DeleteVariable", SsisCatalog.DeleteVariable(environment.Folder, environment.Name, variable.Name))
        : Task.CompletedTask;

    /// <summary>Runs the chosen package with the environment, bitness and logging level chosen.</summary>
    [RelayCommand]
    public async Task Execute()
    {
        if (Selected?.Package is not { } package)
        {
            return;
        }

        long? reference = ExecuteReference > 0 && ExecuteReference <= References.Count ? References[ExecuteReference - 1].Id : null;
        if (await Run("Ssis.Execute", SsisCatalog.Execute(package, reference, Use32Bit, LoggingLevel, Synchronized)).ConfigureAwait(true))
        {
            Status = Loc.Instance.Format("Ssis.Started", package.Name);
        }
    }

    [RelayCommand]
    public Task Stop() => Execution is { } execution ? Run("Agent.Stop", SsisCatalog.Stop(execution.Id)) : Task.CompletedTask;

    [RelayCommand]
    public Task Configure() => PropertyValue.Trim().Length > 0 ? Run("Ssis.Configure", SsisCatalog.Configure(PropertyName.Trim(), PropertyValue.Trim())) : Task.CompletedTask;

    /// <summary>Reloads the executions report (a running package's progress).</summary>
    [RelayCommand]
    public Task RefreshReports() => TryAsync(LoadReportsAsync);
}
