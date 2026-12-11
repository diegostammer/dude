using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dude.App.Localization;
using Dude.App.Services;
using Dude.Core.Connections;
using Dude.Tools.SqlServer;

namespace Dude.App.ViewModels;

/// <summary>
/// The tSQLt test runner of a SQL Server data source: tSQLt installed into a database (downloaded from tsqlt.org or from
/// a release zip), its test classes and tests listed, written in a console, run (all, a class, a test) and their
/// results shown, failures first when asked.
/// </summary>
public sealed partial class TSqltViewModel : SqlServerToolDocument
{
    public const string KindName = "tsqlt";

    private static readonly HttpClient Http = new();
    private List<TSqltResult> _results = [];
    private bool _loading;

    public TSqltViewModel(AppServices services, DataSource source, string? id = null)
        : base(services, source, KindName, id ?? $"{KindName}:{source.Id:N}", "TSqlt.Title")
    {
    }

    /// <summary>Downloads the tSQLt release zip.</summary>
    public Func<Task<byte[]>> Download { get; set; } = () => Http.GetByteArrayAsync(TSqlt.DownloadUri);

    public ObservableCollection<string> Databases { get; } = [];

    [ObservableProperty]
    public partial string? Database { get; set; }

    /// <summary>The tSQLt version in the database; null when it has none.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsInstalled), nameof(CanInstall), nameof(VersionText))]
    public partial string? Version { get; private set; }

    public bool IsInstalled => Version is not null;

    public bool CanInstall => Database is not null && Version is null;

    public string VersionText => Version is { } version ? Loc.Instance.Format("TSqlt.Version", version) : Loc.Instance["TSqlt.NotInstalled"];

    public ObservableCollection<string> Classes { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasClass))]
    public partial string? SelectedClass { get; set; }

    public bool HasClass => SelectedClass is not null;

    public ObservableCollection<TSqltTest> Tests { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTest))]
    public partial TSqltTest? SelectedTest { get; set; }

    public bool HasTest => SelectedTest is not null;

    [ObservableProperty]
    public partial TextTable Results { get; private set; } = TextTable.Empty;

    /// <summary>Shows only the tests that did not pass.</summary>
    [ObservableProperty]
    public partial bool FailuresOnly { get; set; }

    partial void OnDatabaseChanged(string? value)
    {
        OnPropertyChanged(nameof(CanInstall));
        if (!_loading)
        {
            _ = TryAsync(async () =>
            {
                await LoadDatabaseAsync().ConfigureAwait(true);
                Status = Loc.Instance.Format("TSqlt.Loaded", Tests.Count);
                StatusIsError = false;
            });
        }
    }

    partial void OnFailuresOnlyChanged(bool value) => ShowResults();

    protected override async Task LoadAsync()
    {
        _loading = true;
        try
        {
            SqlAgentViewModel.Sync(Databases, (await QueryAsync("SELECT name FROM sys.databases WHERE database_id > 4 AND state = 0 ORDER BY name").ConfigureAwait(true))
                .Select(r => TSql.Text(r[0])!));
            Database ??= Databases.FirstOrDefault(d => d == Source.Database) ?? Databases.FirstOrDefault();
        }
        finally
        {
            _loading = false;
        }

        await LoadDatabaseAsync().ConfigureAwait(true);
        Status = Loc.Instance.Format("TSqlt.Loaded", Tests.Count);
    }

    private string In(string sql) => $"USE {TSql.Name(Database!)};\n{sql}";

    private async Task LoadDatabaseAsync()
    {
        Version = Database is null ? null : TSql.Text((await QueryAsync(In(TSqlt.VersionQuery)).ConfigureAwait(true))[0][0]);
        var classes = IsInstalled ? (await QueryAsync(In(TSqlt.ClassesQuery)).ConfigureAwait(true)).Select(r => TSql.Text(r[0])!).ToList() : [];
        var tests = IsInstalled ? (await QueryAsync(In(TSqlt.TestsQuery)).ConfigureAwait(true)).Select(TSqlt.Test).ToList() : [];
        var selectedClass = SelectedClass;
        var selectedTest = SelectedTest;
        SqlAgentViewModel.Sync(Classes, classes);
        SqlAgentViewModel.Sync(Tests, tests);
        SelectedClass = Classes.FirstOrDefault(c => c == selectedClass);
        SelectedTest = Tests.FirstOrDefault(t => t == selectedTest);
    }

    // Installing.

    /// <summary>Downloads tSQLt from tsqlt.org and installs it into the database.</summary>
    [RelayCommand]
    public async Task Install()
    {
        if (await ConfirmInstallAsync().ConfigureAwait(true) is { } database)
        {
            await TryAsync(async () => await InstallAsync(new MemoryStream(await Download().ConfigureAwait(true))).ConfigureAwait(true),
                Loc.Instance.Format("TSqlt.Installed", database)).ConfigureAwait(true);
        }
    }

    /// <summary>Installs tSQLt from a release zip on this computer.</summary>
    [RelayCommand]
    public async Task InstallFromFile()
    {
        if (PickFiles is { } pick && (await pick(Loc.Instance["TSqlt.InstallFromFile"], false).ConfigureAwait(true)).FirstOrDefault() is { } file
            && await ConfirmInstallAsync().ConfigureAwait(true) is { } database)
        {
            await TryAsync(async () =>
            {
                await using var zip = File.OpenRead(file);
                await InstallAsync(zip).ConfigureAwait(true);
            }, Loc.Instance.Format("TSqlt.Installed", database)).ConfigureAwait(true);
        }
    }

    /// <summary>The database to install into, once the user agrees (installing enables CLR on the server).</summary>
    private async Task<string?> ConfirmInstallAsync() => Database is { } database
        && (Confirm is not { } confirm || await confirm(Loc.Instance["TSqlt.Install"], Loc.Instance.Format("TSqlt.InstallConfirm", database)).ConfigureAwait(true))
        ? database : null;

    private async Task InstallAsync(Stream zip)
    {
        foreach (var batch in TSqlt.Install(TSqltPackage.Read(zip), Database!))
        {
            await QueryAsync(batch).ConfigureAwait(true);
        }

        await LoadDatabaseAsync().ConfigureAwait(true);
    }

    [RelayCommand]
    public async Task Uninstall()
    {
        if (IsInstalled && Database is { } database
            && (Confirm is not { } confirm || await confirm(Loc.Instance["TSqlt.Uninstall"], Loc.Instance.Format("TSqlt.UninstallConfirm", database)).ConfigureAwait(true)))
        {
            await TryAsync(async () =>
            {
                await QueryAsync(In(TSqlt.Uninstall)).ConfigureAwait(true);
                _results = [];
                ShowResults();
                await LoadDatabaseAsync().ConfigureAwait(true);
            }, Loc.Instance.Format("TSqlt.Uninstalled", database)).ConfigureAwait(true);
        }
    }

    // Writing tests.

    [RelayCommand]
    public async Task NewTestClass()
    {
        if (IsInstalled && AskText is { } ask && await ask(Loc.Instance["TSqlt.NewClassPrompt"], "tests").ConfigureAwait(true) is { Length: > 0 } name)
        {
            await TryAsync(async () =>
            {
                await QueryAsync(In(TSqlt.NewTestClass(name))).ConfigureAwait(true);
                await LoadDatabaseAsync().ConfigureAwait(true);
                SelectedClass = name;
            }, Loc.Instance.Format("TSqlt.ClassCreated", name)).ConfigureAwait(true);
        }
    }

    /// <summary>Opens a console with a new test of the selected class to write.</summary>
    [RelayCommand]
    public async Task NewTest()
    {
        if (SelectedClass is { } testClass && AskText is { } ask && await ask(Loc.Instance["TSqlt.NewTestPrompt"], "test ").ConfigureAwait(true) is { Length: > 0 } name)
        {
            OpenConsole?.Invoke(InConsole(TSqlt.NewTest(testClass, name)));
        }
    }

    /// <summary>Opens a console with the selected test's code, to change it.</summary>
    [RelayCommand]
    public Task EditTest() => SelectedTest is not { } test ? Task.CompletedTask
        : TryAsync(async () =>
        {
            var code = TSql.Text((await QueryAsync(In(TSqlt.DefinitionQuery(test))).ConfigureAwait(true))[0][0]) ?? string.Empty;
            OpenConsole?.Invoke(InConsole(CreateProcedure().Replace(code, "CREATE OR ALTER PROCEDURE", 1)));
        });

    private string InConsole(string sql) => $"USE {TSql.Name(Database!)};\nGO\n{sql}";

    [GeneratedRegex(@"\bCREATE\s+PROC(EDURE)?\b", RegexOptions.IgnoreCase)]
    private static partial Regex CreateProcedure();

    // Running tests.

    [RelayCommand]
    public Task RunAll() => IsInstalled ? RunAsync(null, null) : Task.CompletedTask;

    [RelayCommand]
    public Task RunClass() => SelectedClass is { } testClass ? RunAsync(testClass, null) : Task.CompletedTask;

    [RelayCommand]
    public Task RunTest() => SelectedTest is { } test ? RunAsync(test.Class, test.Name) : Task.CompletedTask;

    private Task RunAsync(string? testClass, string? test) => TryAsync(async () =>
    {
        await QueryAsync(In(TSqlt.Run(testClass, test))).ConfigureAwait(true);
        _results = [.. (await QueryAsync(In(TSqlt.ResultsQuery)).ConfigureAwait(true)).Select(TSqlt.Result)];
        ShowResults();
        var passed = _results.Count(r => r.Passed);
        var failed = _results.Count(r => r.Result == "Failure");
        Status = Loc.Instance.Format("TSqlt.Summary", _results.Count, passed, failed, _results.Count - passed - failed);
        StatusIsError = passed < _results.Count;
    });

    private void ShowResults() => Results = _results.Count == 0 ? TextTable.Empty : new TextTable(
        [Loc.Instance["TSqlt.Class"], Loc.Instance["TSqlt.Test"], Loc.Instance["TSqlt.Result"], Loc.Instance["TSqlt.Message"], Loc.Instance["TSqlt.Duration"]],
        [.. _results.Where(r => !FailuresOnly || !r.Passed).OrderBy(r => r.Passed)
            .Select(r => (string[])[r.Class, r.Test, r.Result, r.Message, r.DurationMs?.ToString("#,0", CultureInfo.CurrentCulture) ?? string.Empty])]);
}
